using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ApiGestion.Services;

public interface ICredencialQr
{
    // El id de la credencial si el texto escaneado tiene una firma válida; null si no.
    Guid? Validar(string token);
}

// Valida la credencial QR del Portal Deportivo ("{datos}.{firma}", HMAC-SHA256). Usa la misma clave con la que el Deportivo la
// firma: CredentialQr:HmacKey (Base64) o, si no está, la clave del JWT compartido. Solo valida; no emite credenciales.
public sealed class CredencialQr : ICredencialQr
{
    private readonly byte[] _clave;

    public CredencialQr(IConfiguration configuracion)
    {
        string? base64 = configuracion["CredentialQr:HmacKey"];
        _clave = string.IsNullOrWhiteSpace(base64)
            ? Encoding.UTF8.GetBytes(configuracion["Jwt:Key"] ?? throw new InvalidOperationException("Falta la clave para validar las credenciales QR."))
            : Convert.FromBase64String(base64);
        if (_clave.Length < 32) throw new InvalidOperationException("La clave de las credenciales QR debe tener al menos 256 bits.");
    }

    public Guid? Validar(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        string[] partes = token.Split('.');
        if (partes.Length != 2) return null;
        try
        {
            byte[] enviada = Decodificar(partes[1]);
            byte[] esperada = HMACSHA256.HashData(_clave, Encoding.ASCII.GetBytes(partes[0]));
            if (enviada.Length != esperada.Length || !CryptographicOperations.FixedTimeEquals(enviada, esperada)) return null;
            using var documento = JsonDocument.Parse(Decodificar(partes[0]));
            var raiz = documento.RootElement;
            if (!raiz.TryGetProperty("Version", out var version) || version.GetInt32() != 1) return null;
            if (!raiz.TryGetProperty("CredentialId", out var id) || !Guid.TryParse(id.GetString(), out var guid) || guid == Guid.Empty) return null;
            return guid;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException) { return null; }
    }

    private static byte[] Decodificar(string valor)
    {
        string p = valor.Replace('-', '+').Replace('_', '/');
        p += (p.Length % 4) switch { 2 => "==", 3 => "=", 0 => "", _ => throw new FormatException() };
        return Convert.FromBase64String(p);
    }
}
