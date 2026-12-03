using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using System.Threading.RateLimiting;
using System.Security.Claims;
using QuestPDF.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// HU-021: licencia Community de QuestPDF (gratuita para orgs de este tamaño).
QuestPDF.Settings.License = LicenseType.Community;

// Una sola lectura de la cadena de conexión para todos los DAO.
var conexionSql = builder.Configuration.GetConnectionString("ConexionSQL") ?? "";

// Detrás de un proxy (Railway, un balanceador, IIS con ARR) la IP que ve la API es la del proxy: sin esto
// el límite de intentos de login por IP se compartía entre TODOS los usuarios, y la redirección a HTTPS
// no sabía que el pedido original ya era HTTPS. Opt-in (ForwardedHeaders:Enabled=true) porque confiar en
// X-Forwarded-For sin un proxy delante permitiría falsear la IP y saltear el límite.
// Solo se aceptan esos headers de un proxy confiable (ProxyConfiable): la lista del despliegue o, sin ella, loopback y redes
// privadas. Se valida al arrancar: una IP o red mal escrita no deja arrancar la API.
var usarCabecerasDeProxy = builder.Configuration.GetValue<bool>("ForwardedHeaders:Enabled");
bool proxyPorDefecto = false;
if (usarCabecerasDeProxy)
{
    var opcionesProxy = new Microsoft.AspNetCore.Builder.ForwardedHeadersOptions();
    proxyPorDefecto = ApiGestion.Services.ProxyConfiable.Configurar(opcionesProxy, builder.Configuration);
    builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(options =>
        ApiGestion.Services.ProxyConfiable.Configurar(options, builder.Configuration));
}

// HU-090: los textos de binding de rutas y queries, en español.
builder.Services.AddControllers(ApiGestion.Services.ErroresDelPortal.ConfigurarMensajesDeBinding);
// HU-058: en la API de integración un cuerpo ilegible responde con el contrato { errorCode, message, field }.
// HU-090: en el resto del portal, la validación responde 400 con { exito, mensaje } en español (antes, el
// ValidationProblemDetails del framework, en inglés y sin "mensaje").
builder.Services.PostConfigure<Microsoft.AspNetCore.Mvc.ApiBehaviorOptions>(options =>
{
    options.InvalidModelStateResponseFactory = context =>
        ApiGestion.Services.IntegrationErrors.IsIntegrationRequest(context.HttpContext.Request.Path)
            ? ApiGestion.Services.IntegrationErrors.FromInvalidModelState(context,
                context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("ApiGestion.Integracion"))
            : ApiGestion.Services.ErroresDelPortal.RespuestaValidacion(context);
});
builder.Services.AddSingleton<Microsoft.AspNetCore.Mvc.Infrastructure.IClientErrorFactory, ApiGestion.Services.IntegrationClientErrorFactory>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    // HU-058: aislamiento de la integración. Todas las consultas del Portal Deportivo comparten un cupo de pedidos
    // simultáneos (y una cola corta); lo que excede recibe 429. Así un pico o un cliente trabado del Deportivo no
    // acapara los hilos ni las conexiones a la base que usan las pantallas de cobranzas.
    var integracionSimultaneas = builder.Configuration.GetValue("Integracion:ConsultasSimultaneas", 8);
    var integracionEnCola = builder.Configuration.GetValue("Integracion:ConsultasEnCola", 32);
    options.AddPolicy(ApiGestion.Services.IntegrationErrors.RateLimitPolicy, _ => RateLimitPartition.GetConcurrencyLimiter(
        "integracion",
        _ => new ConcurrencyLimiterOptions
        {
            PermitLimit = integracionSimultaneas,
            QueueLimit = integracionEnCola,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst
        }));
    options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    options.AddPolicy("account-email", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 4, Window = TimeSpan.FromMinutes(15), QueueLimit = 0 }));
    // Completar la activación o la recuperación: quien elige una contraseña puede equivocarse varias veces contra
    // la política (que rechaza muchas), así que no comparte el cupo de 4 de los envíos de correo. El token ya es
    // de un solo uso y de 256 bits; el límite solo frena a quien prueba enlaces al azar.
    options.AddPolicy("account-complete", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(15), QueueLimit = 0 }));
});

// 1. AGREGA ESTA POLÍTICA DE CORS (Permite conexiones desde Angular)
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAngular",
        policy =>
        {
            var origins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
                ?? (builder.Environment.IsDevelopment()
                    // 4300: Portal Deportivo en desarrollo (al cerrar sesión allá, invalida el token acá).
                    ? new[] { "http://localhost:4200", "http://127.0.0.1:4200", "http://localhost:4300", "http://127.0.0.1:4300" }
                    : Array.Empty<string>());
            policy.WithOrigins(origins)
                .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS")
                .WithHeaders("Authorization", "Content-Type")
                // HU-021: sin esto el navegador recibe el Content-Disposition
                // en la respuesta pero el JS del frontend no puede leerlo (CORS
                // solo expone unos pocos headers "seguros" por default), y la
                // descarga se queda sin el nombre de archivo que puso el backend.
                .WithExposedHeaders("Content-Disposition");
        });
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(opciones =>
{
    // Contrato de integración con el Portal Deportivo (HU-054): solo las rutas versionadas /api/integracion/v1/...
    opciones.SwaggerDoc("integracion-v1", new Microsoft.OpenApi.Models.OpenApiInfo
    {
        Title = "API de integración con el Portal Deportivo",
        Version = "v1",
        Description = "Estado de habilitación de los jugadores para el QR de ingreso y los listados del Portal Deportivo. " +
            "Autenticación: la credencial de sistema del Portal Deportivo (header X-Integration-Key, solo desde su backend) " +
            "y el token (JWT) del usuario que opera, el mismo en los dos portales. La respuesta nunca incluye montos."
    });
    opciones.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo { Title = "Portal Administrativo", Version = "v1" });
    opciones.DocInclusionPredicate((documento, api) =>
    {
        bool esIntegracion = api.RelativePath?.StartsWith("api/integracion/", StringComparison.OrdinalIgnoreCase) == true;
        return documento == "integracion-v1" ? esIntegracion : !esIntegracion;
    });
    opciones.AddSecurityDefinition("Bearer", new Microsoft.OpenApi.Models.OpenApiSecurityScheme
    {
        Type = Microsoft.OpenApi.Models.SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Description = "Token del usuario (el que entrega el login del Portal Administrativo)."
    });
    opciones.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
    {
        {
            new Microsoft.OpenApi.Models.OpenApiSecurityScheme
            {
                Reference = new Microsoft.OpenApi.Models.OpenApiReference { Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme, Id = "Bearer" }
            },
            Array.Empty<string>()
        }
    });
    // HU-055: solo en el documento de integración (la credencial no sirve en el resto del Portal).
    opciones.AddSecurityDefinition("IntegrationKey", new Microsoft.OpenApi.Models.OpenApiSecurityScheme
    {
        Type = Microsoft.OpenApi.Models.SecuritySchemeType.ApiKey,
        In = Microsoft.OpenApi.Models.ParameterLocation.Header,
        Name = ApiGestion.Services.IntegrationClientCredentials.Header,
        Description = "Credencial de sistema del Portal Deportivo. La envía su backend; nunca el navegador."
    });
    opciones.DocumentFilter<ApiGestion.Services.IntegrationKeySecurityFilter>();
});

builder.Services.AddScoped<DaoLibrary.AuthDao>(provider =>
    new DaoLibrary.AuthDao(conexionSql));
builder.Services.AddScoped<DaoLibrary.IAuditDao>(provider =>
    new DaoLibrary.AuditDao(conexionSql));
builder.Services.AddScoped<DaoLibrary.AccountAccessDao>(provider =>
    new DaoLibrary.AccountAccessDao(conexionSql));
// HU-087: activación y recuperación de contraseña con la política de contraseñas nuevas.
builder.Services.AddScoped<DaoLibrary.ITokensAccesoCuenta>(provider => provider.GetRequiredService<DaoLibrary.AccountAccessDao>());
builder.Services.AddScoped<ServiceLibrary.AccesoCuentaService>();
builder.Services.AddScoped<DaoLibrary.IUsuariosPortalDao>(provider =>
    new DaoLibrary.UsuariosPortalDao(conexionSql));
// Solo lo usa el arranque: avisa si el usuario de la base puede borrar la auditoría.
builder.Services.AddSingleton(new DaoLibrary.DatabasePermissionsDao(conexionSql));
builder.Services.AddSingleton<ApiGestion.Services.EmailLinkSender>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<DaoLibrary.IIntentosLoginStore>(_ => new DaoLibrary.IntentosLoginDao(conexionSql));
builder.Services.AddSingleton<ApiGestion.Services.LoginThrottle>();

// Cuotas y pagos: DAO + transacción de pagos (también DAO) + servicio de negocio
builder.Services.AddScoped<DaoLibrary.IPagosDao>(provider =>
    new DaoLibrary.PagosDao(conexionSql));
builder.Services.AddScoped<DaoLibrary.IPaymentTransactionDao>(provider =>
    new DaoLibrary.PaymentTransactionDao(conexionSql));
builder.Services.AddScoped<ServiceLibrary.IPagosService, ServiceLibrary.PagosService>();

builder.Services.AddScoped<DaoLibrary.IJugadoresDao>(provider =>
    new DaoLibrary.JugadoresDao(conexionSql));

builder.Services.AddScoped<DaoLibrary.IEstadisticasDao>(provider =>
    new DaoLibrary.EstadisticasDao(conexionSql));

// Estado de deuda de los jugadores para el Portal Deportivo (QR de ingreso y listados)
builder.Services.AddScoped<DaoLibrary.IEstadoDeudaDao>(provider =>
    new DaoLibrary.EstadoDeudaDao(conexionSql));

// Ingreso al club por QR o DNI (contrato v1): esta API decide con la deuda y registra la asistencia
builder.Services.AddScoped<DaoLibrary.IAsistenciasDao>(provider =>
    new DaoLibrary.AsistenciasDao(conexionSql));
builder.Services.AddSingleton<ApiGestion.Services.ICredencialQr, ApiGestion.Services.CredencialQr>();

// Categorías: catálogo para el selector de Deudas y Morosidad (HU-020)
builder.Services.AddScoped<DaoLibrary.ICategoriasDao>(provider =>
    new DaoLibrary.CategoriasDao(conexionSql));

builder.Services.AddScoped<DaoLibrary.IReportesDao>(_ => new DaoLibrary.ReportesDao(conexionSql));

// Recaudación mensual por medio de pago (HU-018)
builder.Services.AddScoped<DaoLibrary.IRecaudacionDao>(provider =>
    new DaoLibrary.RecaudacionDao(conexionSql));

// Aranceles: DAO + transacción de aranceles (también DAO) + servicio de negocio
builder.Services.AddScoped<DaoLibrary.IArancelesDao>(provider =>
    new DaoLibrary.ArancelesDao(conexionSql));
builder.Services.AddScoped<DaoLibrary.ITariffTransactionDao>(provider =>
    new DaoLibrary.TariffTransactionDao(conexionSql));
builder.Services.AddScoped<ServiceLibrary.IArancelesService>(provider => new ServiceLibrary.ArancelesService(
    provider.GetRequiredService<DaoLibrary.IArancelesDao>(),
    provider.GetRequiredService<DaoLibrary.ITariffTransactionDao>(),
    provider.GetRequiredService<DaoLibrary.ICategoriasDao>()));

// Aviso de meses que quedaron con cuotas sin generar (Resumen General, solo SuperAdmin).
builder.Services.AddScoped<DaoLibrary.ICuotasFaltantesDao>(provider =>
    new DaoLibrary.CuotasFaltantesDao(conexionSql));
builder.Services.AddScoped<ServiceLibrary.ICuotasFaltantesService>(provider =>
    new ServiceLibrary.CuotasFaltantesService(provider.GetRequiredService<DaoLibrary.ICuotasFaltantesDao>()));

// Cuotas mensuales automáticas: repite el arancel vigente de cada jugador mes a mes.
// Se puede apagar con GeneracionCuotas:Habilitada=false.
if (builder.Configuration.GetValue<bool?>("GeneracionCuotas:Habilitada") ?? true)
    builder.Services.AddHostedService<ApiGestion.Services.GeneradorCuotasMensuales>();

// Inscripción única de la rama masculina (HU-033)
builder.Services.AddScoped<DaoLibrary.EnrollmentFeeDAO>(provider =>
    new DaoLibrary.EnrollmentFeeDAO(conexionSql));
builder.Services.AddScoped<DaoLibrary.PlayerDAO>(provider =>
    new DaoLibrary.PlayerDAO(conexionSql));
builder.Services.AddScoped<DaoLibrary.IIntegracionRechazosDao>(provider =>
    new DaoLibrary.IntegracionRechazosDao(conexionSql));
builder.Services.AddScoped<ServiceLibrary.IRegistroRechazos, ApiGestion.Services.RegistroRechazosIntegracion>();
builder.Services.AddScoped<DaoLibrary.EnrollmentDAO>(provider =>
    new DaoLibrary.EnrollmentDAO(conexionSql));
builder.Services.AddScoped<ServiceLibrary.IInscripcionesService>(provider => new ServiceLibrary.InscripcionesService(
    provider.GetRequiredService<DaoLibrary.EnrollmentDAO>(),
    provider.GetRequiredService<DaoLibrary.EnrollmentFeeDAO>(),
    provider.GetRequiredService<DaoLibrary.IJugadoresDao>()));
// Red de seguridad de las bajas del Portal Deportivo: el generador completa las que quedaron a medias.
builder.Services.AddScoped<DaoLibrary.IBajasPendientesDao>(provider => new DaoLibrary.JugadoresDao(conexionSql));
// Fecha de negocio fija SOLO para pruebas de punta a punta (HU-060): permite probar las dos ramas del calendario de cuotas
// (día 10) sin tocar la hora de la máquina. Afecta únicamente al alta de jugadores; fuera de Development y Testing la API no
// arranca si está configurada, así que nunca llega a Producción.
Func<DateTime>? relojAltas = null;
string? fechaNegocioPruebas = builder.Configuration["Pruebas:FechaNegocio"];
if (!string.IsNullOrWhiteSpace(fechaNegocioPruebas))
{
    if (!builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Testing"))
        throw new InvalidOperationException("Pruebas:FechaNegocio solo se admite en los entornos Development y Testing.");
    DateTime fechaFija = DateTime.ParseExact(fechaNegocioPruebas.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    relojAltas = () => fechaFija;
}
builder.Services.AddScoped<ServiceLibrary.IJugadoresAltaService>(provider => new ServiceLibrary.JugadoresAltaService(
    provider.GetRequiredService<DaoLibrary.PlayerDAO>(),
    provider.GetRequiredService<DaoLibrary.ICategoriasDao>(),
    provider.GetRequiredService<DaoLibrary.EnrollmentFeeDAO>(),
    provider.GetRequiredService<DaoLibrary.IArancelesDao>(),
    relojAltas,
    rechazos: provider.GetRequiredService<ServiceLibrary.IRegistroRechazos>()));
// Baja y reincorporación informadas por el Portal Deportivo (HU-057): las mismas reglas que la baja y la reactivación del portal.
builder.Services.AddScoped<ServiceLibrary.IJugadoresBajaService>(provider => new ServiceLibrary.JugadoresBajaService(
    new DaoLibrary.JugadoresDao(conexionSql),
    provider.GetRequiredService<DaoLibrary.ICategoriasDao>()));

// Becados y descuentos
builder.Services.AddScoped<DaoLibrary.DiscountDao>(provider =>
    new DaoLibrary.DiscountDao(conexionSql));
builder.Services.AddScoped<ServiceLibrary.IBeneficiosService>(provider => new ServiceLibrary.BeneficiosService(
    provider.GetRequiredService<DaoLibrary.DiscountDao>(),
    provider.GetRequiredService<DaoLibrary.IJugadoresDao>()));

// 4. NUEVO: Configuración de autenticación JWT
var jwtKey = builder.Configuration["Jwt:Key"];
var jwtIssuer = builder.Configuration["Jwt:Issuer"];
var jwtAudience = builder.Configuration["Jwt:Audience"];
if (string.IsNullOrWhiteSpace(jwtKey) || jwtKey.StartsWith("REEMPLAZAR", StringComparison.OrdinalIgnoreCase) || Encoding.UTF8.GetByteCount(jwtKey) < 32 ||
    string.IsNullOrWhiteSpace(jwtIssuer) || string.IsNullOrWhiteSpace(jwtAudience))
    throw new InvalidOperationException("La configuración Jwt:Key (mínimo 32 bytes), Jwt:Issuer y Jwt:Audience es obligatoria.");

// HU-055: credencial de sistema del Portal Deportivo para la API de integración. Obligatoria en todo entorno: sin ella
// (o si es débil) la API no arranca. No hay valor por defecto.
builder.Services.AddSingleton(ApiGestion.Services.IntegrationClientCredentials.FromConfiguration(builder.Configuration));

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtIssuer,
            ValidAudience = jwtAudience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey))
        };
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = async context =>
            {
                var idClaim = context.Principal?.FindFirst("idUsuario")?.Value;
                var roleClaim = context.Principal?.FindFirst("rol_portal")?.Value;
                var versionClaim = context.Principal?.FindFirst("tokenVersion")?.Value;
                if (!int.TryParse(idClaim, out var id) || !int.TryParse(roleClaim, out var role) || !int.TryParse(versionClaim, out var tokenVersion))
                {
                    context.Fail("Token inválido.");
                    return;
                }
                var authDao = context.HttpContext.RequestServices.GetRequiredService<DaoLibrary.AuthDao>();
                if (!authDao.UsuarioActivoConRol(id, role, tokenVersion)) context.Fail("Usuario inactivo o permisos revocados.");
                await Task.CompletedTask;
            }
        };
    });

builder.Services.AddAuthorization();

var app = builder.Build();

// Modo "solo migrar" para los despliegues de producción: aplica las migraciones con la cuenta ADMINISTRADORA de
// la base y termina, sin levantar la API. En producción la API trabaja con el usuario cacc_api, que no puede
// cambiar la estructura (ver database/produccion). Uso:
//   dotnet ApiGestion.dll --DatabaseMigrations:SoloMigrar=true --ConnectionStrings:ConexionMigraciones="<cadena con la cuenta administradora>"
if (app.Configuration.GetValue<bool>("DatabaseMigrations:SoloMigrar"))
{
    var conexionMigraciones = app.Configuration.GetConnectionString("ConexionMigraciones")
        ?? app.Configuration.GetConnectionString("ConexionSQL");
    if (string.IsNullOrWhiteSpace(conexionMigraciones))
        throw new InvalidOperationException("Falta ConnectionStrings:ConexionMigraciones (cuenta administradora) para aplicar las migraciones.");
    await ApiGestion.Database.EjecutorMigraciones.EjecutarAsync(conexionMigraciones, app.Logger, CancellationToken.None);
    app.Logger.LogInformation("Migraciones aplicadas. Ejecutá database/produccion/03_permisos_usuario_api.sql y 04_verificar_permisos.sql.");
    return;
}

// En desarrollo se aplican los cambios antes de aceptar peticiones.
// Fuera de Development se requiere habilitación explícita.
if (app.Configuration.GetValue<bool?>("DatabaseMigrations:Enabled") ?? app.Environment.IsDevelopment())
{
    var conexion = app.Configuration.GetConnectionString("ConexionSQL");
    if (string.IsNullOrWhiteSpace(conexion))
        throw new InvalidOperationException("Falta ConnectionStrings:ConexionSQL para ejecutar las migraciones.");
    await ApiGestion.Database.EjecutorMigraciones.EjecutarAsync(
        conexion, app.Logger, app.Lifetime.ApplicationStopping);
}

// Fuera de desarrollo, avisa si la API se conecta con más permisos de los que necesita: con sysadmin o db_owner,
// la auditoría se puede borrar sin dejar rastro (un DENY no los alcanza). No bloquea el arranque.
if (!app.Environment.IsDevelopment())
{
    try
    {
        var databasePermissionsDao = app.Services.GetRequiredService<DaoLibrary.DatabasePermissionsDao>();
        if (databasePermissionsDao.CanDeleteAudit())
            app.Logger.LogWarning(
                "La API está conectada a SQL Server con un usuario que puede borrar la auditoría (sysadmin, db_owner o permiso DELETE). " +
                "Usá el usuario cacc_api: ver database/produccion/README.md.");
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex, "No se pudieron verificar los permisos del usuario de base de datos.");
    }
}

if (usarCabecerasDeProxy)
{
    if (proxyPorDefecto)
        app.Logger.LogWarning("ForwardedHeaders: sin {Proxies} ni {Redes}, se confía solo en loopback y redes privadas. " +
            "Configurá la lista del despliegue si el proxy llega desde otra red.",
            ApiGestion.Services.ProxyConfiable.ConfigProxies, ApiGestion.Services.ProxyConfiable.ConfigRedes);
    app.UseForwardedHeaders();
}

// Fuera de Development y Testing, solo HTTPS (HttpsObligatorioMiddleware): un pedido HTTP se rechaza antes de validar
// credenciales o tokens. Seguridad:PermitirHttpSinTls=true lo desactiva SOLO para probar un contenedor en la propia máquina;
// queda avisado en el log.
if (!app.Environment.IsDevelopment() && !app.Environment.IsEnvironment("Testing"))
{
    if (app.Configuration.GetValue<bool>("Seguridad:PermitirHttpSinTls"))
        app.Logger.LogWarning("Seguridad:PermitirHttpSinTls=true: la API acepta HTTP. Las credenciales viajan en claro; no usar en un despliegue.");
    else
        app.UseMiddleware<ApiGestion.HttpsObligatorioMiddleware>();
}

// Cualquier excepción que un controller no atrape responde un 500 con el mismo formato que el resto de la
// API ({ exito, mensaje }), sin detalles internos; el detalle queda en el log.
app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    var error = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error;
    app.Logger.LogError(error, "Error no controlado en {Metodo} {Ruta}", context.Request.Method, context.Request.Path);
    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
    await context.Response.WriteAsJsonAsync(new { exito = false, mensaje = "Error interno del servidor. Intentá de nuevo en unos minutos." });
}));

// HU-058: la API de integración con el Portal Deportivo tiene su propio manejo de errores (contrato { errorCode, message,
// field }, log sanitizado). Va antes de la autenticación y del rate limiting para dar formato también a sus 401/403/429.
// HU-055: después, la credencial de sistema del Portal Deportivo (X-Integration-Key). Sin ella no se llega ni a validar el
// token del usuario; con ella el pedido sigue igual que siempre. Solo en estas rutas: en el resto del Portal no vale nada.
app.UseWhen(context => ApiGestion.Services.IntegrationErrors.IsIntegrationRequest(context.Request.Path),
    integracion =>
    {
        integracion.UseMiddleware<ApiGestion.IntegrationErrorHandlingMiddleware>();
        integracion.UseMiddleware<ApiGestion.IntegrationClientAuthenticationMiddleware>();
    });

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(opciones =>
    {
        opciones.SwaggerEndpoint("/swagger/integracion-v1/swagger.json", "Integración con el Deportivo v1");
        opciones.SwaggerEndpoint("/swagger/v1/swagger.json", "Portal Administrativo");
    });
}
else
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

// 2. ACTIVA EL CORS AQUÍ (Antes de UseAuthorization y MapControllers)
app.UseCors("AllowAngular");
app.UseRateLimiter();

// 4. NUEVO: tiene que ir ANTES de UseAuthorization
app.UseAuthentication();
app.UseMiddleware<ApiGestion.AuditActorMiddleware>();
app.UseAuthorization();

app.MapControllers();

app.Run();
