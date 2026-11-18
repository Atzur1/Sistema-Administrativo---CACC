# Manual Técnico

Sistema Administrativo CACC · Instalación y configuración

Versión documental 1.1 · 6 de noviembre de 2026 · Destinatarios: desarrollo, DevOps y administración técnica.

## Alcance y versión de referencia

Este manual describe el Portal Administrativo: interfaz Angular, API ASP.NET Core y base SQL Server unificada compartida con el Portal Deportivo. Explica una instalación nueva de pruebas y la preparación de producción. El Portal Deportivo se configura como una integración externa; su instalación no forma parte de este repositorio.

La referencia de instalación es GitLab, rama `dockerizacion`, commit de integración `53aaae4f479ef3ce812908ead1bd08b66592b4fe`. Esta revisión incorpora la aplicación de GitHub/FramD `7a6a8276eca09dc6bd9368bb38fbca76d4bca83b` y conserva el CI/CD previamente integrado en `962bd747c3ce26af7ac1ea97798573272378acc7`. Los comandos fijan el commit integrado para reproducir el mismo código funcional y de entrega. Las actualizaciones posteriores deben registrar su revisión y validaciones.

La creación del esquema y los catálogos está incluida. El aprovisionamiento del primer SuperAdmin de producción figura pendiente de definir en el código fuente; por eso se documenta un alta exclusiva de pruebas y el requisito operativo para producción. No se incluyen contraseñas, claves, correos personales ni direcciones de servidores reales.

## Manual de instalación

### Requisitos del sistema

El dimensionamiento siguiente es una estimación inicial para una estación de instalación con Docker y SQL Server de pruebas. No proviene de pruebas de carga; el tamaño de la base, la generación de PDF y la concurrencia determinan la capacidad final.


| Recurso | Mínimo práctico propuesto | Recomendado inicial |
| --- | --- | --- |
| Procesador | x86-64, 4 procesadores lógicos | x86-64, 8 procesadores lógicos |
| Memoria de la estación | 8 GB RAM | 16 GB RAM o más |
| Disco libre | 30 GB en SSD | 60 GB en SSD más espacio para datos y copias |
| Red | Acceso a repositorio, NuGet, npm y SQL Server | Red estable; SQL privado y salida SMTP |
| Servidor de producción | Dimensionar API y SQL por separado | Como punto de partida: API 2 vCPU/4 GB; SQL 4 vCPU/8 GB; validar con carga real |

Sistemas operativos: Windows 11 de 64 bits con WSL 2 y Docker Desktop para la ruta local; Ubuntu 22.04 LTS de 64 bits como entorno Linux de referencia. En un servidor Linux se puede usar Docker Engine con Compose. La base puede estar en otra máquina. La combinación concreta de sistema operativo, versión de Docker y edición de SQL debe estar soportada por sus proveedores. No se certificaron macOS, ARM ni SQL Server bajo emulación para esta entrega.

En Windows, habilitar virtualización y verificar `wsl --version` y `wsl -l -v`. Docker exige WSL 2.1.5 o superior y recomienda mantenerlo actualizado. Activar la integración de Docker Desktop con la distribución Ubuntu y seleccionar contenedores Linux. No es necesario instalar un segundo motor Docker dentro de Ubuntu.


| Componente | Versión o requisito del proyecto | Uso |
| --- | --- | --- |
| Git | Cliente Git con acceso al repositorio | Descarga y fijación de revisión |
| .NET SDK | 10.0.100 o posterior compatible con `global.json` y `latestFeature` | Restaurar, desarrollar y publicar |
| ASP.NET Core Runtime | 9.0, con sus parches vigentes | Ejecutar la API `net9.0`; SDK 10 no sustituye este runtime |
| Node.js / npm | Node 24 LTS actualizado; npm 11.17.0 declarado | Interfaz y dependencias del frontend |
| Angular / TypeScript / RxJS | Angular 22.1.x; TypeScript ~6.0.2; RxJS ~7.8.0 | Instalados por `npm ci` y el archivo de bloqueo |
| SQL Server | SQL Server 2017 o superior por uso de STRING_AGG; referencia recomendada: SQL Server 2022 | Persistencia; no usar SQLite, MySQL o PostgreSQL como reemplazo |
| Docker / Compose | Contenedores Linux y complemento `docker compose` | Ruta contenedorizada; SDK, Node, nginx y fuentes quedan en las imágenes |
| Herramientas SQL | SSMS o `sqlcmd`; acceso de DBA al crear/migrar | Ejecutar el esquema y verificar la base |

La aplicación usa acceso SQL mediante SqlClient/ADO.NET, BCrypt, MailKit y QuestPDF. Las referencias exactas se resuelven desde los `.csproj` y `frontend-cacc/package-lock.json`; no instalar sus librerías individualmente. En Linux nativo, los PDF requieren fuentes y fontconfig; el Dockerfile de la API instala `fontconfig` y `fonts-dejavu-core`.

El archivo de bloqueo de Angular exige Node `^22.22.3 || ^24.15.0 || >=26.0.0`. Se propone Node 24 actualizado para coincidir con la familia usada por el Dockerfile. La tabla oficial de Angular consultada publica la compatibilidad de 22.0.x; para la versión 22.1.x declarada en el proyecto, el lockfile conserva el requisito concreto de sus paquetes. .NET 9 finaliza su soporte el 10/11/2026: planificar la migración de la API a una versión soportada antes de mantenerla en producción después de esa fecha; cambiar solo el SDK no cambia el framework objetivo.

### Descarga y comprobación de herramientas

Instalar Git, .NET SDK 10, ASP.NET Core Runtime 9, Node 24 y las herramientas de SQL desde sus sitios oficiales. En la ruta Docker, instalar Docker y Compose; el host no necesita SDK ni Node para ejecutar imágenes ya preparadas. SQL Server se instala o provisiona aparte: el archivo Compose del proyecto no crea el motor de base de datos.

```
git clone --branch dockerizacion https://git.icgb.com.ar/fdiaz/cacc-unificacion.git cacc
cd cacc
git checkout --detach 53aaae4f479ef3ce812908ead1bd08b66592b4fe
git rev-parse HEAD
```

El último comando debe devolver el commit integrado indicado. Para desarrollar cambios propios, crear una rama a partir de esa revisión. La instalación desde GitLab ya incorpora la aplicación documentada y los archivos de CI/CD; la preparación de runners y el despliegue siguen siendo pasos operativos separados.

```
dotnet --version
dotnet --list-runtimes
node --version
npm --version
docker version
docker compose version
```

Ejecutar solo los controles de la ruta elegida. El SDK resuelto desde la raíz debe ser 10.0.x; para ejecución nativa debe figurar `Microsoft.AspNetCore.App 9.0.x`. Verificar también acceso a SQL con una consulta de prueba en SSMS o sqlcmd. Instalar las dependencias desde la terminal del mismo entorno donde se ejecutará la aplicación; evitar mezclar `node_modules` de Windows y WSL.

### Creación de una base nueva

Provisionar SQL Server, habilitar TCP y fijar un puerto conocido —normalmente 1433—. En una estación nueva puede instalarse SQL Server 2022 Developer para desarrollo/pruebas mediante el instalador oficial; en Linux, seguir el procedimiento oficial de instalación o de contenedor con volumen persistente. Configurar autenticación, contraseña administrativa y almacenamiento según el proveedor. Developer no está habilitado para uso productivo. Reservar la conexión de DBA para crear y migrar; la API debe usar una cuenta operativa separada.

Usar exclusivamente `database/esquema/ClubCamioneros_unificada_crear_base.sql`. El script crea `ClubCamionerosUnificadaV2`, con intercalación `Modern_Spanish_CI_AS`, tablas, secuencias, restricciones, índices, auditoría y catálogos. No tomar `ClubCamioneros_crear_base.sql` ni el instructivo antiguo de producción como base de esta revisión: describen el modelo anterior.

```
sqlcmd -S localhost,1433 -E -b -i database/esquema/ClubCamioneros_unificada_crear_base.sql
```

Ejemplo para Windows con autenticación integrada y certificado SQL confiable. Para autenticación SQL, reemplazar `-E` por `-U <usuario_dba>` y proporcionar la contraseña por el mecanismo seguro de sqlcmd; no escribirla en el manual ni en Git. En laboratorios con certificado autofirmado, sqlcmd admite `-C`; esa excepción omite su validación y debe limitarse al laboratorio. En WSL, la autenticación integrada de Windows no se presupone disponible: usar la conexión que haya preparado el DBA.

El nombre de base está escrito dentro del script mediante `CREATE DATABASE` y `USE`. El parámetro `-d` no lo renombra. Para otro nombre, preparar y revisar una copia del script y actualizar de forma coherente ambas sentencias. No ejecutar una creación nueva sobre una base histórica esperando convertirla: si ya detecta tablas, el script se detiene sin migrarlas. Para datos existentes, seguir el procedimiento de `database/unificacion/` sobre copias y validar el resultado.

```
USE [ClubCamionerosUnificadaV2];
SELECT DB_NAME() AS BaseActual;
SELECT name FROM sys.tables WHERE name IN
  ('PERSONAS','USUARIOS','ROLES','CATEGORIAS','TIPOS_DESCUENTO','__CaccMigraciones');
SELECT Nombre, AplicadaEnUtc FROM dbo.__CaccMigraciones ORDER BY Nombre;
```

### Instalación nativa de desarrollo

Desde la raíz, restaurar las dependencias de la API. Desde `frontend-cacc`, instalar npm 11.17.0 si la estación todavía usa otra versión y luego restaurar el árbol exacto de dependencias. Estos comandos son instrucciones para el operador; no se ejecutaron compilaciones durante la elaboración de este manual.

```
dotnet restore ApiGestion/ApiGestion.csproj
cd frontend-cacc
npm install --global npm@11.17.0
npm ci
cd ..
```

Configurar los secretos por variables de entorno, user-secrets o un archivo local excluido de Git. El siguiente ejemplo usa PowerShell. Reemplazar todos los valores entre `<...>`; las claves deben generarse de forma aleatoria. No copiar valores de credenciales que pudieran existir en una configuración de trabajo.

```
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:ConnectionStrings__ConexionSQL = 'Server=localhost,1433;Database=ClubCamionerosUnificadaV2;User Id=<cuenta_api>;Password=<secreto>;Encrypt=True;TrustServerCertificate=False;'
$env:Jwt__Key = '<clave_aleatoria_de_al_menos_32_bytes>'
$env:Jwt__Issuer = 'CACC'
$env:Jwt__Audience = 'CACC-Portales'
$env:Integracion__ClienteDeportivo__Clave = '<otra_clave_aleatoria_de_al_menos_32_caracteres>'
$env:Email__PublicBaseUrl = 'http://localhost:4200'
```

Para generar secretos en WSL puede usarse `openssl rand -base64 48`; ejecutarlo una vez por cada clave y guardar resultados distintos en el gestor de secretos. No pegar los resultados en capturas, correos ni documentación.

En Bash/WSL, la forma equivalente es `export Nombre__Seccion='valor'`. Si SQL está en Windows o en otro host, cambiar el servidor por una dirección alcanzable desde WSL; no asumir que `localhost` resuelve todos los casos. El usuario de operación normal no necesita crear bases. Para el primer ciclo de migración, usar la conexión de migraciones indicada a continuación.

### Aplicación y verificación de migraciones

El esquema inicial registra las migraciones ya incorporadas, pero necesita las posteriores. La API incluye un ejecutor propio en `ApiGestion/Database/`; no usa migraciones Entity Framework. En Development se aplican por defecto al iniciar. Para una ejecución controlada de una sola vez, suministrar una conexión de migraciones con permisos DDL y el modo `SoloMigrar`.

```
$env:ConnectionStrings__ConexionMigraciones = '<conexion_a_la_misma_base_con_permisos_DDL>'
dotnet run --project ApiGestion/ApiGestion.csproj --no-launch-profile -- --DatabaseMigrations:SoloMigrar=true
Remove-Item Env:ConnectionStrings__ConexionMigraciones
$env:DatabaseMigrations__Enabled = 'false'
```

Ejecutar desde la raíz con las variables anteriores; comprobar finalización correcta y revisar `dbo.__CaccMigraciones`. Si el proceso falla, resolver la primera migración o el permiso señalado antes de iniciar tráfico. No editar scripts ya registrados: se valida su hash. No ejecutar automáticamente todos los SQL de la raíz de `database/`, ni copiar scripts históricos con `USE`/`GO` al ejecutor.

La migración `V20261021_01__inscripcion_anual.sql` cambia el índice de inscripción pendiente a uno por jugador y período. Verificar que figure aplicada junto con las demás pendientes. En producción, migrar antes del arranque usando una cuenta temporal de migraciones y mantener `DatabaseMigrations__Enabled=false` y `DatabaseMigrations__SoloMigrar=false` en la instancia normal.

### Cuenta técnica de la API y permisos

Con la base creada y migrada, el DBA debe preparar los cuatro scripts de `database/produccion/` en este orden. Revisarlos contra el esquema unificado; no seguir la referencia al esquema antiguo del README de esa carpeta. El primer script conserva `ClubCamionerosCACC` como ejemplo: cambiar su variable `@Base` por `ClubCamionerosUnificadaV2` y sustituir la contraseña por una aleatoria de al menos 20 caracteres en una copia temporal protegida.

- `01_crear_login_api.sql`: ejecutar en `master` con la cuenta administrativa, tras adaptar base y secreto.

- `02_crear_usuario_en_base.sql`: ejecutar conectado a la base unificada para asociar el usuario al login `cacc_api`.

- `03_permisos_usuario_api.sql`: ejecutar en esa misma base; concede operaciones de datos y uso de secuencias, y restringe auditoría, anulaciones e historial.

- `04_verificar_permisos.sql`: comprobar que todos los controles indiquen `OK`. Corregir cualquier resultado `REVISAR` antes de usar la cuenta.

Guardar la contraseña únicamente en el gestor de secretos y la conexión de ejecución. `cacc_api` no debe ser sysadmin, db_owner ni cuenta de migraciones. Actualizar `ConnectionStrings__ConexionSQL` con esta cuenta y retirar la conexión DDL del proceso normal. En un laboratorio puede usarse otra cuenta preparada por el DBA con permisos equivalentes.

### Inicio local y verificación posterior

Una vez migrada la base, iniciar la API en una terminal y la interfaz en otra. `launchSettings.json` define el perfil HTTP de Development en 5118. El frontend usa `/api` y el proxy de desarrollo lo dirige a esa API; el puerto de la interfaz será 4200.

```
dotnet run --project ApiGestion/ApiGestion.csproj --launch-profile http
```

```
cd frontend-cacc
npm start -- --host 127.0.0.1 --port 4200
```

- Abrir `http://localhost:4200` y comprobar que carga la pantalla de acceso sin errores de red.

- Abrir `http://localhost:5118/swagger` solo en Development y revisar los contratos del Portal y de integración.

- Consultar `/api/Categorias` sin sesión: esperar 401. Es una comprobación del enrutamiento y la autenticación, no una prueba de conexión SQL ni de capacidad.

- Tras configurar el primer usuario, ingresar con su DNI y contraseña; consultar un catálogo y generar un PDF de prueba para comprobar base, permisos y fuentes.

- Solicitar recuperación de contraseña en una cuenta de pruebas, verificar correo o enlace local de Development y completar el cambio. Confirmar que el enlace apunta a la interfaz correcta.

### Despliegue con Docker Compose

Esta ruta empaqueta API e interfaz y deja SQL Server fuera del stack. Copiar el ejemplo de configuración y completarlo antes de construir o iniciar. Mantener `.env.docker` fuera de Git y con permisos restringidos.

```
Copy-Item .env.docker.example .env.docker
```

En WSL puede usarse `cp .env.docker.example .env.docker`. Configurar `SQL_CONNECTION_STRING` con la base unificada, `JWT_KEY`, `INTEGRACION_CLAVE_DEPORTIVO`, `PUBLIC_URL`, `DEPORTIVO_URL` y SMTP. Dentro de un contenedor, `localhost` identifica ese contenedor. Con Docker Desktop, SQL en el host suele alcanzarse como `host.docker.internal,1433`; en Linux definir DNS/IP y conectividad explícitos.

En `.env.docker`, envolver en comillas simples los valores que contengan `$`, especialmente las cadenas con contraseña, para evitar interpolación de Compose. `config --quiet` comprueba el modelo sin imprimir la configuración resuelta con secretos.

Para un laboratorio local limitado al equipo: `PUBLIC_URL=http://localhost:8080`, `PUBLIC_SCHEME=http`, `FRONTEND_BIND=127.0.0.1` y `PERMITIR_HTTP_SIN_TLS=true`. Esta excepción es necesaria porque Compose ejecuta la API en Production y el código actual rechaza HTTP. Usar datos de prueba; no trasladar esa excepción al servidor público.

```
docker compose --env-file .env.docker config --quiet
docker compose --env-file .env.docker build
docker compose --env-file .env.docker up -d
docker compose --env-file .env.docker ps
docker compose --env-file .env.docker logs --tail 100 backend frontend
```

Los comandos de construcción se muestran para la instalación; no fueron ejecutados al redactar este documento. La base y las migraciones deben estar preparadas antes de `up`. Compose no instala ni migra SQL. El backend escucha 8080 dentro de la red privada; solo nginx publica el puerto configurado del frontend.

Para producción, colocar un proxy inverso con certificado TLS delante de nginx, usar `PUBLIC_URL=https://<dominio-administrativo>`, `PUBLIC_SCHEME=https`, `PERMITIR_HTTP_SIN_TLS=false` y conservar el enlace local `127.0.0.1:<puerto>:80` si el proxy vive en el host. Si el proxy está en otra máquina, diseñar la red privada y el firewall correspondientes. No habilitar HTTP externo para solucionar un error de proxy.

El build del frontend recibe `DEPORTIVO_URL`; esa dirección se compila en el JavaScript. Cambiarla exige preparar una nueva imagen del frontend. No pasar secretos por argumentos de build. Tras iniciar, consultar `http://localhost:8080/healthz` desde el host: debe devolver 200 de nginx. Verificar además una petición real autenticada y una consulta SQL; `/healthz` no comprueba la API ni la base.

### Configuración inicial de usuarios y datos base

La base nueva contiene roles del Deportivo, categorías y tipos de descuento. No contiene personas, cuentas habilitadas, jugadores, pagos, becas, aranceles ni fecha de inicio de cobranza. El sistema no trae un DNI ni una contraseña de acceso predeterminados.

#### Primer SuperAdmin en una base de pruebas

El final del script unificado incluye un ejemplo comentado exclusivo para pruebas. En una base nueva y vacía, reemplazar nombre, apellido, DNI y correo por datos de laboratorio y una casilla controlada; ejecutar el bloque en una misma sesión SQL. La contraseña queda NULL y se establece mediante recuperación. No aplicar este ejemplo a producción ni a una base que ya contiene esa persona.

```
USE [ClubCamionerosUnificadaV2];
SET XACT_ABORT ON;
BEGIN TRY
  BEGIN TRANSACTION;
  INSERT dbo.PERSONAS (nombre, apellido, dni)
  VALUES (N'<nombre_prueba>', N'<apellido_prueba>', '<dni_solo_digitos>');
  DECLARE @IdPersona int = CONVERT(int, SCOPE_IDENTITY());
  INSERT dbo.USUARIOS
    (FK_id_persona, FK_id_rol, email, contrasenia, activo, acceso_portal, rol_portal)
  VALUES (@IdPersona, 1, '<correo_controlado>', NULL, 1, 1, 1);
  COMMIT;
END TRY
BEGIN CATCH
  IF @@TRANCOUNT > 0 ROLLBACK;
  THROW;
END CATCH;
```

El bloque revierte su transacción si ocurre un error; corregirlo antes de repetir, sin completar manualmente filas parciales. Configurar SMTP antes de pedir el restablecimiento. Solo en Development se puede usar `Email__LogResetLink=true` para obtener el enlace desde logs locales protegidos. Desde la interfaz, elegir recuperación de contraseña y completar el enlace de la cuenta de pruebas.

#### Primer SuperAdmin en producción

El repositorio declara pendiente el procedimiento controlado de aprovisionamiento. Antes de habilitar el acceso productivo, el responsable técnico debe definir y registrar la identidad autorizada, el método de alta sobre PERSONAS/USUARIOS, el envío seguro de activación y la revocación de permisos temporales de DBA. El bloque de pruebas anterior no constituye un procedimiento productivo aprobado. La clave `Security:SuperAdminEmail` de una plantilla no crea ni habilita cuentas.

#### Usuarios posteriores

Con un SuperAdmin existente, abrir Usuarios y Permisos. La pantalla habilita candidatos activos ya creados por el Portal Deportivo con roles Deportivo 1 o 2; no funciona como registro público de personas. Verificar DNI/correo, elegir el rol administrativo y habilitar. `POST /api/usuarios/{id}/habilitar` deja la activación pendiente y envía un enlace para establecer la contraseña. La administración de usuarios requiere rol portal 1.

Los enlaces de activación y recuperación vencen a los 30 minutos y son de un uso. Completar la operación en la URL de la interfaz configurada. Si no llega el correo, revisar los logs internos y SMTP: la respuesta pública de recuperación es deliberadamente genérica y no demuestra que el correo haya sido entregado.

#### Parámetros funcionales de apertura

- Revisar categorías y tipos de descuento precargados; conservar los identificadores de roles del Deportivo.

- Acordar con administración los aranceles mensuales y de inscripción y sus vigencias. Cargarlos desde las funciones autorizadas; evitar altas de jugadores hasta que exista el arancel aplicable.

- Definir la fecha de inicio de cobranza del club en `CONFIGURACION_CLUB`, clave `inicio_cobranza`, según las funciones y reglas del sistema. No inventar una fecha retroactiva durante la instalación.

- Revisar el generador automático antes del primer arranque: `GeneracionCuotas__Habilitada` es true por defecto y puede escribir cuotas e inscripciones al iniciar y cada seis horas. En una instancia auxiliar de validación, configurarlo en false; no apuntarla a producción.

#### Licencias y activaciones

No se identificó un mecanismo de activación de licencia propio de CACC ni una licencia general del repositorio en los archivos revisados. Confirmar con los titulares el permiso de distribución. QuestPDF se configura como Community en código y no requiere una clave de activación, pero la elegibilidad del club debe verificarse con la guía del proveedor. La condición de asociación sin fines de lucro, por sí sola, no acredita elegibilidad.

Verificar también la edición y licencia de SQL Server utilizada: Developer se limita a desarrollo, pruebas y demostración. Docker Desktop tiene condiciones de suscripción según el tipo y tamaño de organización. Registrar estas decisiones antes de una instalación productiva; ninguna licencia comercial se activó como parte de este manual.

## Manual de configuración

### Archivos, formato y precedencia


| Archivo o mecanismo | Formato y función | Tratamiento |
| --- | --- | --- |
| ApiGestion/appsettings.json | JSON: configuración base, logging y AllowedHosts | No es una configuración productiva completa |
| ApiGestion/appsettings.<Entorno>.json | JSON por Development, Testing o Production | Revisar valores de trabajo; no transportar secretos |
| User Secrets / variables de entorno | Secretos de desarrollo y configuración externa | User Secrets solo se carga por defecto en Development |
| ApiGestion/Properties/launchSettings.json | JSON: perfiles locales HTTP/HTTPS y entorno | Solo herramientas de desarrollo; no configura el servidor publicado |
| .env.docker + docker-compose.yml | Pares clave=valor y YAML del stack completo | Compose requiere --env-file; no es lectura automática de la API |
| frontend-cacc/src/environments/environment*.ts | TypeScript: URLs públicas por compilación | No guardar secretos; revisar placeholders de producción |
| frontend-cacc/proxy.conf.json | JSON: /api hacia API local | Solo ng serve de Development |
| frontend-cacc/nginx/default.conf.template | nginx: SPA, /api y /healthz | PUBLIC_SCHEME se sustituye al iniciar el contenedor |
| database/migrations/ | SQL embebido en la API al publicar | Control por nombre/hash; no modificar archivos ya aplicados |

La API usa los proveedores estándar de ASP.NET Core. De mayor a menor prioridad: argumentos de inicio, variables de entorno, User Secrets de Development, `appsettings.<Entorno>.json` y `appsettings.json`. Un valor externo puede sobrescribir el JSON. En variables se representa `:` con `__`: por ejemplo, `Jwt:Issuer` se convierte en `Jwt__Issuer`.

`ASPNETCORE_ENVIRONMENT` selecciona el entorno. `Development` y `Testing` tienen comportamientos específicos; `Staging` no equivale automáticamente a Testing. Los perfiles de launchSettings pueden fijar Development; para una ejecución explícita usar `--no-launch-profile` y declarar el entorno. No copiar el archivo Development local de otra máquina: puede apuntar a LocalDB y depender de Windows.

### Parámetros clave de la API


| Variable de entorno | Valor o regla | Efecto |
| --- | --- | --- |
| ConnectionStrings__ConexionSQL | Servidor/puerto/base y cuenta operativa | Conexión SQL usada por los DAO |
| ConnectionStrings__ConexionMigraciones | Misma base, cuenta DDL temporal | Si falta, el migrador usa ConexionSQL |
| Jwt__Key | Secreto aleatorio ≥32 bytes, sin marcadores | Firma HS256 de las sesiones |
| Jwt__Issuer / Jwt__Audience | Valores coherentes con ambos portales | Validación del emisor y destinatario |
| DatabaseMigrations__Enabled | true por defecto solo en Development | Migraciones al iniciar |
| DatabaseMigrations__SoloMigrar | false en el proceso normal | true migra y termina; tiene prioridad sobre Enabled |
| Cors__AllowedOrigins__0, __1… | Orígenes exactos: esquema, host y puerto | Lista de sitios permitidos por CORS |
| ForwardedHeaders__Enabled | true solo detrás del proxy diseñado | Procesa cabeceras de un salto confiable |
| ForwardedHeaders__KnownProxies__0 | IP del proxy inmediato | Restringe quién puede informar esquema/IP |
| ForwardedHeaders__KnownNetworks__0 | Red CIDR de confianza, si corresponde | Alternativa o complemento de KnownProxies |
| Seguridad__PermitirHttpSinTls | false en producción | true solo para laboratorio HTTP local |
| GeneracionCuotas__Habilitada | true por defecto | Trabajo periódico con escrituras financieras |
| Pruebas__FechaNegocio | yyyy-MM-dd, solo Development/Testing | Reloj de pruebas del alta; no es un reloj global |
| Logging__LogLevel__Default | Nivel de logging requerido | Evitar registrar datos personales o tokens |
| AllowedHosts | Hosts del despliegue cuando corresponda | Complementa la validación del proxy; no configura CORS |

Ejemplo de conexión para el operador: `Server=<sql>,1433;Database=ClubCamionerosUnificadaV2;User Id=cacc_api;Password=<secreto>;Encrypt=True;TrustServerCertificate=False;`. El puerto real puede ser distinto. En producción instalar la cadena de confianza y usar un nombre SQL incluido en el certificado. `TrustServerCertificate=True` omite esa validación y debe reservarse a una excepción documentada de laboratorio.

KnownProxies y KnownNetworks aceptan arrays y texto separado por comas; usar una forma coherente. Sin listas explícitas, la implementación confía en loopback y redes privadas. Definir el proxy inmediato y limitar la conectividad del backend: una red privada amplia no reemplaza una lista de confianza diseñada.

### Configuración por entorno


| Aspecto | Desarrollo / Testing | Producción |
| --- | --- | --- |
| Datos | Bases independientes, cuentas y datos de prueba | Base operativa, copias y acceso restringido |
| HTTP / TLS | HTTP local permitido; HTTPS de desarrollo opcional | HTTPS externo obligatorio y proxy confiable |
| Migraciones | Automáticas en Development o SoloMigrar controlado | Solo fase controlada con cuenta DDL; ejecución normal false |
| Correo | SMTP de pruebas o LogResetLink solo en Development | SMTP STARTTLS real y PublicBaseUrl HTTPS |
| Swagger | Disponible solo en Development | Sin exposición de Swagger por el código actual |
| CORS | Defaults locales 4200/4300; ajustar si cambia el origen | Lista explícita si hay orígenes separados |
| Cuotas automáticas | Desactivar en instancias auxiliares según el caso | Habilitar según decisión funcional y una topología controlada |
| Fecha de pruebas | Pruebas__FechaNegocio solo en Development/Testing | Debe estar ausente; su presencia impide arrancar |

Testing es un nombre de entorno reconocido por ciertas validaciones, pero no existe un perfil productivo de pruebas listo para usar. Preparar su conexión, secretos y servicios. Las pruebas que usan `CACC_TEST_DB` necesitan una base con todas las migraciones; otras exigen `CACC_TEST_DB_DESCARTABLE` y una base cuyo nombre contenga `Descartable`. No utilizar esas variables con producción. El detalle exacto está en los atributos de las pruebas del repositorio.

### Correo, activación y recuperación

Configurar `Email__SmtpHost`, `Email__SmtpPort`, `Email__EnableSsl`, `Email__From`, `Email__Username`, `Email__Password` y `Email__PublicBaseUrl`. El puerto por defecto es 587. En esta implementación, `EnableSsl=true` significa STARTTLS explícito; no corresponde al TLS implícito habitual del puerto 465. Con false se usa una conexión sin TLS. La autenticación se realiza si Username tiene contenido.

`PublicBaseUrl` es la URL pública del frontend, sin rutas de API. Debe ser HTTPS, salvo direcciones loopback admitidas para pruebas. La aplicación puede iniciar con SMTP incompleto y fallar al enviar; comprobar una entrega real y la apertura del enlace. `Email__LogResetLink=true` solo reemplaza el envío por un registro de enlace en Development; los logs de ese entorno contienen un secreto de acceso mientras el enlace siga vigente.

```
Email__SmtpHost=<servidor_smtp>
Email__SmtpPort=587
Email__EnableSsl=true
Email__From=<remitente_autorizado>
Email__Username=<usuario_smtp>
Email__Password=<secreto_smtp>
Email__PublicBaseUrl=https://<dominio_administrativo>
Email__LogResetLink=false
```

El bloque anterior representa variables para un servicio o gestor de configuración. En `.env.docker` se usan los alias `SMTP_HOST`, `SMTP_PORT`, `SMTP_ENABLE_SSL`, `SMTP_FROM`, `SMTP_USERNAME`, `SMTP_PASSWORD` y `PUBLIC_URL` que Compose convierte a claves de la API. Agregar una clave al archivo `.env.docker` no la inyecta automáticamente si no está mapeada en Compose.

### Integración con el Portal Deportivo

Ambos portales comparten la base unificada y el contrato de identidad. El Administrativo publica `/api/integracion/v1/...` para consultar habilitación de jugadores y ejecutar operaciones de integración autorizadas. El contrato se encuentra en `docs/integracion/openapi-v1.json` y su README. Las consultas de estado entregan habilitación; no exponen montos ni detalle financiero.

Cada petición de integración debe incluir la credencial de sistema `X-Integration-Key` y el JWT de la persona en `Authorization: Bearer ...`. Configurar `Integracion__ClienteDeportivo__Clave` en la API y la clave correspondiente en el backend Deportivo. Esa clave debe tener al menos 32 bytes, ser aleatoria y permanecer fuera del navegador, repositorio y argumentos de compilación. La configuración se valida aunque el Deportivo todavía no se use.

Para rotación coordinada, el Administrativo admite `Integracion__ClienteDeportivo__ClaveAnterior` temporalmente. Preparar la nueva clave en ambos servicios, verificar la transición y retirar la anterior. JWT, issuer y audience deben ser compatibles entre portales. La redirección de sesión de la interfaz usa el fragmento `#sso`; este mecanismo propio no implementa OAuth u OpenID Connect. No se encontró integración LDAP.

El SuperAdmin administrativo puede acceder a la integración; el Administrador administrativo de rol portal 2 no hereda permisos del Deportivo. En el Deportivo se aplican sus roles y, para técnicos/preparadores, categorías autorizadas. Validar los casos de 401 por credencial/token y 403 por permisos antes de habilitar el intercambio. No usar una cuenta con privilegios amplios para evitar configurar alcances.

`Integracion__ConsultasSimultaneas` tiene valor por defecto 8 y `Integracion__ConsultasEnCola`, 32. Ajustarlos solo con medición de carga y capacidad SQL. Para cambiar el enlace al otro portal en local, revisar `environment.ts`; en Docker, `DEPORTIVO_URL` fija el valor público compilado. En una publicación Angular directa, reemplazar los valores ficticios de `environment.prod.ts` antes de generar los archivos de distribución.

### Roles y permisos


| Identidad | Acceso previsto | Restricciones relevantes |
| --- | --- | --- |
| SuperAdmin administrativo · rol_portal 1 | Administración de usuarios y funciones reservadas, además de operación | Cuenta nominativa y controlada; revisar autorizaciones por endpoint |
| Administrador administrativo · rol_portal 2 | Cobranzas, inscripciones, consultas y beneficios/reportes autorizados | Sin gestión de usuarios, auditoría, aranceles, anulaciones, bajas/reactivaciones ni integración Deportivo |
| Roles del Portal Deportivo · FK_id_rol | Permisos deportivos y alcance por categoría según contrato | Son independientes de rol_portal; no renumerar sus IDs |
| Cuenta SQL cacc_api | Lectura/escritura funcional y uso de secuencias | Sin DDL ni privilegios administrativos; restricciones sobre auditoría e historial |
| Cuenta de migraciones | Cambios de estructura e historial de migración | Uso temporal; retirar del proceso normal tras la intervención |

La interfaz no constituye una frontera de autorización: la API valida los roles en sus endpoints. Los usuarios se autentican por DNI y contraseña. Los JWT usan HS256, duran una hora y se contrastan con SQL para verificar actividad, rol y `token_version`. Cerrar sesión invalida las sesiones de esa cuenta; los clientes de ambos portales deben renovar su autenticación.

### Cifrado, certificados y red

Contraseñas: las nuevas se guardan con BCrypt costo 12. La política exige 10 a 128 caracteres, letras y números, y rechaza patrones comunes o datos personales. Existe compatibilidad de verificación de hashes PBKDF2 heredados con actualización al iniciar sesión. Los tokens de activación/recuperación usan 48 bytes aleatorios; en SQL se almacena su hash SHA-256. No crear hashes de contraseña con SHA-256 ni guardar contraseñas en texto plano.

Tráfico web: terminar TLS en un proxy con certificado válido para el dominio y renovación programada. Configurar el salto confiable y `PUBLIC_SCHEME=https` para que la API reconozca el esquema original. Fuera de Development/Testing, una petición HTTP se rechaza con 403 si no se habilitó la excepción. Verificar desde el dominio público sin ignorar errores de certificado.

Conexión SQL: mantener `Encrypt=True` y validación del certificado. El cifrado de transporte no equivale a cifrado de los archivos de base o de sus copias. No se encontró una configuración automática de TDE ni cifrado de backups en este repositorio; el DBA debe definirlos cuando correspondan, proteger las copias y probar su restauración.


| Servicio | Política de red recomendada | Observación |
| --- | --- | --- |
| HTTPS público · 443/TCP | Entrada al proxy desde los usuarios autorizados | Puerto 80 solo si se usa para redirección o emisión de certificados |
| Frontend · 8080 propuesto | Loopback del host o red privada del proxy | No exponer el HTTP interno como servicio público |
| Backend · 8080 interno / 18080 en stack CI | Red privada o loopback; solo su proxy | El stack completo y el stack CI usan topologías distintas |
| SQL Server · puerto configurado, normalmente 1433/TCP | Solo desde API y puestos administrativos autorizados | No abrir SQL a Internet |
| SMTP · 587/TCP propuesto | Salida al proveedor configurado | STARTTLS; usar el puerto realmente ofrecido |
| Administración · SSH/RDP/VPN | Solo redes y operadores autorizados | No conceder acceso por una regla abierta general |

Estas reglas son una propuesta de despliegue: el repositorio no configura automáticamente el firewall, DNS, certificados ni copias. CORS regula llamadas desde navegadores; no sustituye autenticación o firewall. Para mismo origen vía nginx, mantener API relativa `/api`; si hay frontend y API en dominios distintos, declarar los orígenes exactos y revisar el proxy.

Mantener secretos fuera de Git y de la documentación, usar cuentas separadas por entorno y restringir el acceso a archivos de configuración. En GitLab, almacenar credenciales como variables protegidas y ocultas/enmascaradas cuando el formato lo permita, con alcance de entorno. No registrar JWT, enlaces de restablecimiento, claves de integración ni cadenas SQL completas. Revisar periódicamente usuarios habilitados y los eventos de auditoría.

### Comprobación y resolución de problemas


| Síntoma | Verificación inicial | Acción |
| --- | --- | --- |
| La API no inicia por configuración | Jwt, issuer/audience y clave de integración | Completar secretos reales; no usar marcadores ni claves cortas |
| SDK o runtime no encontrado | global.json, dotnet --version y --list-runtimes | Instalar SDK 10 y runtime ASP.NET Core 9 para esta revisión |
| SQL inaccesible desde Docker/WSL | DNS, puerto TCP, credenciales y certificado | Corregir conectividad del entorno; localhost no es el host del contenedor |
| Migración o tabla/índice ausente | Nombre de base, historial y primer error de migración | Usar esquema unificado y SoloMigrar con cuenta DDL |
| 403 antes de iniciar sesión en producción | TLS y esquema informado por proxy | Corregir PUBLIC_SCHEME y confianza del proxy; conservar la exigencia TLS |
| 401 / 403 en una operación | Sesión, token_version, acceso_portal y rol | Volver a autenticar o asignar el permiso correcto |
| Correo no recibido | SMTP, STARTTLS, remitente y PublicBaseUrl | Probar envío real; la respuesta pública genérica no confirma entrega |
| Pantalla carga pero /api devuelve HTML o 502 | Rutas nginx, backend:8080 y contenedores | Conservar /api en proxy_pass y revisar logs de ambos servicios |
| PDF vacío o error de fuentes | Fuentes/fontconfig e imagen de ejecución | Usar las dependencias Linux previstas y repetir un reporte pequeño |

### Criterios para dar por terminada una instalación

- Revisión de código registrada y herramientas compatibles; base correcta con todas las migraciones aplicadas.

- Cuenta SQL operativa con controles de permisos OK y credenciales DDL retiradas del servicio normal.

- Primer acceso autorizado, activación/recuperación por correo y roles comprobados con cuentas de prueba.

- Consultas, escritura de prueba, generación de PDF e integración Deportivo verificadas en un entorno sin datos reales.

- Para producción: TLS, DNS, proxy, firewall, copias restaurables, monitoreo y responsables de operación definidos; procedimiento del primer SuperAdmin aprobado.

- Plan de actualización del runtime por el fin de soporte de .NET 9; configuración y secretos específicos de cada entorno.

## Estado de CI/CD y límites de esta entrega

DevOps (EncodeLabs) habilitó un ambiente de desarrollo compartido con Docker, Docker Compose y un runner de GitLab con tag `Estudiantes`. La canalización de `dockerizacion` se adaptó a ese ambiente: pruebas dentro de Docker en cada push/MR y despliegue manual con `docker compose -p "$CI_PROJECT_PATH_SLUG" up -d --build` en la rama predeterminada. Su guía es `docs/CI-CD-ApiGestion.md`. El despliegue queda deshabilitado (`CACC_DEPLOY_ENABLED=false`) hasta que DevOps asigne el puerto del proyecto y se carguen las variables protegidas.

El flujo anterior (Container Registry, runners dedicados y despliegue por SSH) se retiró porque no corresponde a la infraestructura provista; puede recuperarse del historial de Git (commit `962bd74`). No se presenta CI/CD como ruta productiva: el ambiente es de desarrollo.

La integración funcional de FramD en GitLab está completada. Quedan pendientes la asignación de puerto, las variables protegidas, la base SQL alcanzable desde el ambiente compartido, la primera ejecución real del pipeline y el procedimiento inicial de SuperAdmin productivo. Los manuales describen cómo preparar esas dependencias; no afirman que la infraestructura haya sido desplegada. La redacción se verificó contra fuentes y configuración; no se ejecutó una instalación limpia, compilación, migración SQL ni despliegue para producir este documento.

## Fuentes y mantenimiento del manual

Las rutas de código corresponden al commit funcional indicado. Ante una diferencia con un README histórico, prevalecen el código de esa revisión, el esquema unificado y las validaciones descritas. Al cambiar una versión, registrar el nuevo commit y volver a comprobar comandos, migraciones, parámetros e integraciones.

- [Código funcional de referencia](https://git.icgb.com.ar/fdiaz/cacc-unificacion/-/tree/53aaae4f479ef3ce812908ead1bd08b66592b4fe)
- [SDK: global.json](https://git.icgb.com.ar/fdiaz/cacc-unificacion/-/blob/53aaae4f479ef3ce812908ead1bd08b66592b4fe/global.json)
- [Dependencias y comandos frontend](https://git.icgb.com.ar/fdiaz/cacc-unificacion/-/blob/53aaae4f479ef3ce812908ead1bd08b66592b4fe/frontend-cacc/package.json)
- [Requisitos Node resueltos: package-lock.json](https://git.icgb.com.ar/fdiaz/cacc-unificacion/-/blob/53aaae4f479ef3ce812908ead1bd08b66592b4fe/frontend-cacc/package-lock.json)
- [Esquema unificado y ejemplo inicial de pruebas](https://git.icgb.com.ar/fdiaz/cacc-unificacion/-/blob/53aaae4f479ef3ce812908ead1bd08b66592b4fe/database/esquema/ClubCamioneros_unificada_crear_base.sql)
- [Estructura y migraciones de base](https://git.icgb.com.ar/fdiaz/cacc-unificacion/-/blob/53aaae4f479ef3ce812908ead1bd08b66592b4fe/database/README.md)
- [Permisos SQL de la API](https://git.icgb.com.ar/fdiaz/cacc-unificacion/-/blob/53aaae4f479ef3ce812908ead1bd08b66592b4fe/database/produccion/03_permisos_usuario_api.sql)
- [Arranque, entornos y validaciones de API](https://git.icgb.com.ar/fdiaz/cacc-unificacion/-/blob/53aaae4f479ef3ce812908ead1bd08b66592b4fe/ApiGestion/Program.cs)
- [SMTP y enlaces de cuenta](https://git.icgb.com.ar/fdiaz/cacc-unificacion/-/blob/53aaae4f479ef3ce812908ead1bd08b66592b4fe/ApiGestion/Services/EmailLinkSender.cs)
- [Contrato de integración Deportivo](https://git.icgb.com.ar/fdiaz/cacc-unificacion/-/blob/53aaae4f479ef3ce812908ead1bd08b66592b4fe/docs/integracion/README.md)
- [Docker Compose del sistema completo](https://git.icgb.com.ar/fdiaz/cacc-unificacion/-/blob/53aaae4f479ef3ce812908ead1bd08b66592b4fe/docker-compose.yml)
- [Guía CI/CD de GitLab](https://git.icgb.com.ar/fdiaz/cacc-unificacion/-/blob/dockerizacion/docs/CI-CD-ApiGestion.md)
- [Microsoft: descarga de .NET 10](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
- [Microsoft: configuración ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/configuration/?view=aspnetcore-9.0)
- [Microsoft: fin de soporte .NET 8/9, 10/11/2026](https://devblogs.microsoft.com/dotnet/dotnet-8-9-end-of-support/)
- [Angular: compatibilidad de versiones](https://angular.dev/reference/versions)
- [Node.js: descargas oficiales](https://nodejs.org/en/download)
- [Docker: requisitos e integración WSL](https://docs.docker.com/desktop/features/wsl/)
- [Microsoft: instalación SQL Server en Linux](https://learn.microsoft.com/sql/linux/install-upgrade/setup)
- [Microsoft: licencias SQL Server](https://www.microsoft.com/licensing/guidance/SQL)
- [QuestPDF: selección de licencia](https://www.questpdf.com/license/guide.html)
- [QuestPDF: configuración de licencia](https://www.questpdf.com/license/configuration.html)
- [Docker Desktop: licencia](https://docs.docker.com/subscription-billing/desktop-license/)
