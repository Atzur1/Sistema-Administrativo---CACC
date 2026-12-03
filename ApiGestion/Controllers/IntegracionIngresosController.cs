using ApiGestion.Models;
using ApiGestion.Services;
using DaoLibrary;
using EntityLibrary;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ApiGestion.Controllers
{
    // Contrato de integración v1 con el Portal Deportivo: ingreso al club (QR o DNI). Esta API es la que decide: lee la deuda con
    // las mismas reglas de Deudas y Morosidad y, solo si el jugador puede entrar, registra la asistencia. El Deportivo se limita a
    // mostrar el resultado. Nunca devuelve montos ni cantidad de cuotas, solo el estado.
    //
    // POST api/integracion/v1/ingresos  Body: { "dni": "...", "metodoRegistro": "QR" | "DNI_MANUAL", "observaciones": "..." }
    // -> 200 con el resultado (también si se deniega por deuda o baja) | 400 pedido inválido o QR no válido | 404 credencial
    // inexistente o revocada | 422 el DNI no es de una persona habilitada (o es ambiguo) | 401 / 403 sin sesión o sin permiso.
    [ApiController]
    [Route("api/integracion/v1/ingresos")]
    [Produces("application/json")]
    [Authorize(Roles = RolesDelDeportivo.QuienRegistraIngresos)]
    [EnableRateLimiting(IntegrationErrors.RateLimitPolicy)]
    public class IntegracionIngresosController : ControllerBase
    {
        public const string Permitido = AsistenciasDao.Permitido;

        private readonly IAsistenciasDao _asistencias;
        private readonly IEstadoDeudaDao _estadoDeuda;
        private readonly ICredencialQr _credencial;
        private readonly ILogger<IntegracionIngresosController> _logger;

        public IntegracionIngresosController(IAsistenciasDao asistencias, IEstadoDeudaDao estadoDeuda, ICredencialQr credencial,
            ILogger<IntegracionIngresosController> logger)
        {
            _asistencias = asistencias;
            _estadoDeuda = estadoDeuda;
            _credencial = credencial;
            _logger = logger;
        }

        [HttpPost]
        [ProducesResponseType(typeof(IngresoResponseDTO), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(IntegrationErrorResponseDTO), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(IntegrationErrorResponseDTO), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(IntegrationErrorResponseDTO), StatusCodes.Status422UnprocessableEntity)]
        public IActionResult Registrar([FromBody] IngresoRequestDTO? request)
        {
            if (request is null || string.IsNullOrWhiteSpace(request.Dni))
                return IntegrationErrors.Respond(this, _logger, StatusCodes.Status400BadRequest, IntegrationErrorCodes.InvalidInput, "El DNI es obligatorio.", "dni");

            string metodo = string.IsNullOrWhiteSpace(request.MetodoRegistro) ? "DNI_MANUAL" : request.MetodoRegistro.Trim().ToUpperInvariant();
            if (metodo is not ("DNI_MANUAL" or "QR"))
                return IntegrationErrors.Respond(this, _logger, StatusCodes.Status400BadRequest, IntegrationErrorCodes.InvalidInput,
                    "El método de registro debe ser DNI_MANUAL o QR.", "metodoRegistro");

            try
            {
                string dni = request.Dni.Trim();
                if (metodo == "QR")
                {
                    Guid? credencial = _credencial.Validar(dni);
                    if (credencial is null)
                        return IntegrationErrors.Respond(this, _logger, StatusCodes.Status400BadRequest, IntegrationErrorCodes.InvalidInput, "La credencial QR no es válida.", "dni");
                    string? dniActivo = _asistencias.DniDeCredencialActiva(credencial.Value);
                    if (dniActivo is null)
                        return IntegrationErrors.Respond(this, _logger, StatusCodes.Status404NotFound, IntegrationErrorCodes.NotFound, "La credencial no existe, fue revocada o está inactiva.");
                    dni = dniActivo;
                }
                else
                {
                    string? normalizado = IdentificadorCuenta.NormalizarDni(dni);
                    if (normalizado is null)
                        return IntegrationErrors.Respond(this, _logger, StatusCodes.Status400BadRequest, IntegrationErrorCodes.InvalidInput,
                            "Indicá un DNI válido (solo números, de 6 a 9 dígitos).", "dni");
                    dni = normalizado;
                }

                string descripcion = metodo == "QR" ? "Lectura de credencial QR" : "Registro manual por DNI";
                var tipo = _asistencias.Identificar(dni);
                if (tipo == TipoPersonaIngreso.Ambigua)
                    return IntegrationErrors.Respond(this, _logger, StatusCodes.Status422UnprocessableEntity, IntegrationErrorCodes.Unprocessable, "El DNI está asociado a múltiples personas.");
                if (tipo == TipoPersonaIngreso.NoEncontrada)
                    return IntegrationErrors.Respond(this, _logger, StatusCodes.Status422UnprocessableEntity, IntegrationErrorCodes.Unprocessable, "El DNI no pertenece a una persona habilitada.");

                // El personal no tiene cuotas: entra sin consultar deuda.
                if (tipo == TipoPersonaIngreso.Staff)
                    return Registrar(dni, null, Permitido, Observacion(descripcion, request.Observaciones), "Asistencia registrada. Acceso permitido.");

                var encontrados = _estadoDeuda.ObtenerPorDni(new[] { dni }, CategoriasPermitidas());
                if (encontrados.Count == 0)
                    return IntegrationErrors.Respond(this, _logger, StatusCodes.Status422UnprocessableEntity, IntegrationErrorCodes.Unprocessable, "El DNI no pertenece a un jugador de tu alcance.");
                if (encontrados.Count > 1)
                    return IntegrationErrors.Respond(this, _logger, StatusCodes.Status422UnprocessableEntity, IntegrationErrorCodes.Unprocessable, "El DNI está asociado a múltiples jugadores.");

                var estado = encontrados[0];
                string texto = EstadoDeportivoTexto.De(estado.Estado);
                if (!estado.AccesoPermitido)
                {
                    return Ok(new IngresoResponseDTO
                    {
                        AccesoPermitido = false,
                        EstadoAcceso = "DENEGADO",
                        EstadoRegistro = IngresoResponseDTO.EstadoNoRegistrada,
                        Estado = texto,
                        Mensaje = estado.Estado == EstadoDeportivo.Baja
                            ? "Acceso denegado. El jugador está dado de baja y la asistencia no fue registrada."
                            : "Acceso denegado. El jugador está inhabilitado por deuda y la asistencia no fue registrada."
                    });
                }

                string obs = estado.Estado == EstadoDeportivo.SoloEntrenamientos ? $"Posee 1 mes de deuda - {descripcion}" : descripcion;
                return Registrar(dni, texto, Permitido, Observacion(obs, request.Observaciones),
                    texto == "solo_entrenamientos" ? "Asistencia registrada. El jugador posee un mes de deuda." : "Asistencia registrada. Acceso permitido.");
            }
            catch (Exception ex)
            {
                return IntegrationErrors.FromException(this, _logger, ex);
            }
        }

        private IActionResult Registrar(string dni, string? estado, string estadoAcceso, string observaciones, string mensajeNuevo)
        {
            var registro = _asistencias.Registrar(dni, estadoAcceso, observaciones);
            if (!registro.PersonaEncontrada)
                return IntegrationErrors.Respond(this, _logger, StatusCodes.Status422UnprocessableEntity, IntegrationErrorCodes.Unprocessable,
                    registro.Error ?? "No se pudo identificar una persona habilitada.");
            return Ok(new IngresoResponseDTO
            {
                AccesoPermitido = true,
                EstadoAcceso = estadoAcceso,
                EstadoRegistro = registro.YaRegistrada ? IngresoResponseDTO.EstadoYaRegistrada : IngresoResponseDTO.EstadoRegistrada,
                AsistenciaRegistrada = true,
                YaRegistrada = registro.YaRegistrada,
                Estado = estado,
                Mensaje = registro.YaRegistrada ? "Asistencia ya tomada." : mensajeNuevo
            });
        }

        private static string Observacion(string texto, string? extra) => string.IsNullOrWhiteSpace(extra) ? texto : $"{texto}. {extra.Trim()}";

        // null = ve a cualquier jugador. El Director Técnico ve solo las categorías de su token (claims "id_categoria").
        private IReadOnlyCollection<int>? CategoriasPermitidas()
        {
            if (RolesDelDeportivo.VenATodos.Any(User.IsInRole)) return null;
            return User.FindAll("id_categoria")
                .Select(c => int.TryParse(c.Value, out int id) ? id : 0)
                .Where(id => id > 0)
                .Distinct()
                .ToList();
        }
    }
}
