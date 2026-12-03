namespace ApiGestion.Models;

public sealed class IngresoRequestDTO
{
    public string? Dni { get; init; }

    // "QR" o "DNI_MANUAL" (si falta, se toma como DNI escrito a mano).
    public string? MetodoRegistro { get; init; }

    public string? Observaciones { get; init; }
}

// Contrato v1: solo el estado, nunca montos ni cantidad de cuotas.
public sealed class IngresoResponseDTO
{
    public const string EstadoRegistrada = "REGISTRADA";
    public const string EstadoYaRegistrada = "YA_REGISTRADA";
    public const string EstadoNoRegistrada = "NO_REGISTRADA";

    public bool AccesoPermitido { get; init; }

    // "PERMITIDO" o "DENEGADO".
    public string EstadoAcceso { get; init; } = "";

    // REGISTRADA | YA_REGISTRADA | NO_REGISTRADA (acceso denegado: no se anota la asistencia).
    public string EstadoRegistro { get; init; } = "";

    public bool AsistenciaRegistrada { get; init; }
    public bool YaRegistrada { get; init; }

    // "habilitado", "solo_entrenamientos", "inhabilitado" o "baja"; null para el personal, que no tiene cuotas.
    public string? Estado { get; init; }

    public string Mensaje { get; init; } = "";
}
