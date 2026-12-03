namespace ApiGestion.Tests;

using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ApiGestion.Controllers;
using ApiGestion.Models;
using ApiGestion.Services;
using DaoLibrary;
using EntityLibrary;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

// Ingreso al club (contrato v1): esta API decide con la deuda y registra la asistencia. El SQL se prueba aparte.
public class IntegracionIngresosControllerTests
{
    private sealed class FakeAsistenciasDao : IAsistenciasDao
    {
        public Dictionary<string, TipoPersonaIngreso> Personas { get; } = new();
        public Dictionary<Guid, string> Credenciales { get; } = new();
        public List<(string Dni, string Estado, string? Obs)> Registros { get; } = new();
        public bool YaRegistrada { get; set; }

        public string? DniDeCredencialActiva(Guid idCredencial) => Credenciales.GetValueOrDefault(idCredencial);
        public TipoPersonaIngreso Identificar(string dni) => Personas.GetValueOrDefault(dni, TipoPersonaIngreso.NoEncontrada);
        public ResultadoRegistroAsistencia Registrar(string dni, string estadoAcceso, string? observaciones)
        {
            if (!YaRegistrada) Registros.Add((dni, estadoAcceso, observaciones));
            return new ResultadoRegistroAsistencia(true, YaRegistrada);
        }
    }

    private sealed class FakeEstadoDeudaDao : IEstadoDeudaDao
    {
        public List<EstadoDeudaJugador> Jugadores { get; } = new();
        public int Llamadas { get; private set; }
        public IReadOnlyCollection<int>? UltimasCategorias { get; private set; }

        public IReadOnlyList<EstadoDeudaJugador> ObtenerPorDni(IReadOnlyCollection<string> dnis, IReadOnlyCollection<int>? categoriasPermitidas)
        {
            Llamadas++;
            UltimasCategorias = categoriasPermitidas;
            if (categoriasPermitidas is { Count: 0 }) return new List<EstadoDeudaJugador>();
            return Jugadores.Where(j => dnis.Contains(j.Dni)).ToList();
        }
    }

    private sealed class FakeCredencial : ICredencialQr
    {
        public Dictionary<string, Guid> Validas { get; } = new();
        public Guid? Validar(string token) => Validas.TryGetValue(token, out var id) ? id : null;
    }

    private static (IntegracionIngresosController C, FakeAsistenciasDao A, FakeEstadoDeudaDao E, FakeCredencial Q) Crear(string rol = "Don QR", params int[] categorias)
    {
        var a = new FakeAsistenciasDao();
        var e = new FakeEstadoDeudaDao();
        var q = new FakeCredencial();
        var c = new IntegracionIngresosController(a, e, q, NullLogger<IntegracionIngresosController>.Instance);
        var claims = new List<Claim> { new(ClaimTypes.Role, rol) };
        claims.AddRange(categorias.Select(x => new Claim("id_categoria", x.ToString())));
        c.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer")) } };
        return (c, a, e, q);
    }

    private static IngresoResponseDTO Resultado(IActionResult r) => Assert.IsType<IngresoResponseDTO>(Assert.IsType<OkObjectResult>(r).Value);
    private static int Codigo(IActionResult r) => Assert.IsAssignableFrom<ObjectResult>(r).StatusCode ?? 0;

    [Fact]
    public void UnJugadorAlDia_Entra_YSeRegistraLaAsistencia()
    {
        var (c, a, e, _) = Crear();
        a.Personas["41000001"] = TipoPersonaIngreso.Jugador;
        e.Jugadores.Add(new EstadoDeudaJugador(1, "41000001", 0, 0m, null));

        var r = Resultado(c.Registrar(new IngresoRequestDTO { Dni = "41.000.001", MetodoRegistro = "DNI_MANUAL" }));

        Assert.True(r.AccesoPermitido);
        Assert.Equal("REGISTRADA", r.EstadoRegistro);
        Assert.Equal("habilitado", r.Estado);
        Assert.Single(a.Registros);
    }

    [Fact]
    public void ConUnaCuotaVencida_Entra_ConAviso()
    {
        var (c, a, e, _) = Crear();
        a.Personas["41000001"] = TipoPersonaIngreso.Jugador;
        e.Jugadores.Add(new EstadoDeudaJugador(1, "41000001", 1, 85_000m, null));

        var r = Resultado(c.Registrar(new IngresoRequestDTO { Dni = "41000001" }));

        Assert.True(r.AccesoPermitido);
        Assert.Equal("solo_entrenamientos", r.Estado);
        Assert.Contains("deuda", r.Mensaje);
        Assert.Contains("1 mes de deuda", a.Registros[0].Obs);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(6)]
    public void ConDosOMasCuotasVencidas_SeDeniega_YNoSeRegistra(int vencidas)
    {
        var (c, a, e, _) = Crear();
        a.Personas["41000001"] = TipoPersonaIngreso.Jugador;
        e.Jugadores.Add(new EstadoDeudaJugador(1, "41000001", vencidas, 255_000m, null));

        var r = Resultado(c.Registrar(new IngresoRequestDTO { Dni = "41000001" }));

        Assert.False(r.AccesoPermitido);
        Assert.Equal("DENEGADO", r.EstadoAcceso);
        Assert.Equal("NO_REGISTRADA", r.EstadoRegistro);
        Assert.Empty(a.Registros);
    }

    [Fact]
    public void UnJugadorDadoDeBaja_NoEntra()
    {
        var (c, a, e, _) = Crear();
        a.Personas["41000001"] = TipoPersonaIngreso.Jugador;
        e.Jugadores.Add(new EstadoDeudaJugador(1, "41000001", 0, 0m, new DateTime(2026, 10, 1)));

        var r = Resultado(c.Registrar(new IngresoRequestDTO { Dni = "41000001" }));

        Assert.False(r.AccesoPermitido);
        Assert.Equal("baja", r.Estado);
        Assert.Contains("baja", r.Mensaje);
        Assert.Empty(a.Registros);
    }

    [Fact]
    public void ElPersonal_Entra_SinConsultarLaDeuda()
    {
        var (c, a, e, _) = Crear();
        a.Personas["30000004"] = TipoPersonaIngreso.Staff;

        var r = Resultado(c.Registrar(new IngresoRequestDTO { Dni = "30000004" }));

        Assert.True(r.AccesoPermitido);
        Assert.Null(r.Estado);
        Assert.Equal(0, e.Llamadas);
        Assert.Single(a.Registros);
    }

    [Fact]
    public void UnSegundoIngresoDelMismoDia_NoDuplica()
    {
        var (c, a, e, _) = Crear();
        a.Personas["41000001"] = TipoPersonaIngreso.Jugador;
        a.YaRegistrada = true;
        e.Jugadores.Add(new EstadoDeudaJugador(1, "41000001", 0, 0m, null));

        var r = Resultado(c.Registrar(new IngresoRequestDTO { Dni = "41000001" }));

        Assert.True(r.YaRegistrada);
        Assert.Equal("YA_REGISTRADA", r.EstadoRegistro);
        Assert.Empty(a.Registros);
    }

    [Fact]
    public void ConCredencialQr_SeResuelveElDniVigente()
    {
        var (c, a, e, q) = Crear();
        var id = Guid.NewGuid();
        q.Validas["token-firmado"] = id;
        a.Credenciales[id] = "41000001";
        a.Personas["41000001"] = TipoPersonaIngreso.Jugador;
        e.Jugadores.Add(new EstadoDeudaJugador(1, "41000001", 0, 0m, null));

        var r = Resultado(c.Registrar(new IngresoRequestDTO { Dni = "token-firmado", MetodoRegistro = "QR" }));

        Assert.True(r.AccesoPermitido);
        Assert.Contains("credencial QR", a.Registros[0].Obs);
    }

    [Fact]
    public void UnQrConFirmaInvalida_Es400()
    {
        var (c, _, _, _) = Crear();
        Assert.Equal(400, Codigo(c.Registrar(new IngresoRequestDTO { Dni = "cualquier-cosa", MetodoRegistro = "QR" })));
    }

    [Fact]
    public void UnQrRevocado_Es404()
    {
        var (c, _, _, q) = Crear();
        q.Validas["token"] = Guid.NewGuid();
        Assert.Equal(404, Codigo(c.Registrar(new IngresoRequestDTO { Dni = "token", MetodoRegistro = "QR" })));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    public void UnDniInvalido_Es400(string? dni) =>
        Assert.Equal(400, Codigo(Crear().C.Registrar(new IngresoRequestDTO { Dni = dni })));

    [Fact]
    public void UnMetodoDesconocido_Es400() =>
        Assert.Equal(400, Codigo(Crear().C.Registrar(new IngresoRequestDTO { Dni = "41000001", MetodoRegistro = "HUELLA" })));

    [Fact]
    public void UnDniQueNoEsDeNadie_Es422() =>
        Assert.Equal(422, Codigo(Crear().C.Registrar(new IngresoRequestDTO { Dni = "41999999" })));

    [Fact]
    public void UnDniQueEsDeDosPersonas_Es422()
    {
        var (c, a, _, _) = Crear();
        a.Personas["41000001"] = TipoPersonaIngreso.Ambigua;
        Assert.Equal(422, Codigo(c.Registrar(new IngresoRequestDTO { Dni = "41000001" })));
    }

    [Fact]
    public void ElDirectorTecnico_SoloVeLasCategoriasDeSuToken()
    {
        var (c, a, e, _) = Crear("Director Técnico", 3);
        a.Personas["41000001"] = TipoPersonaIngreso.Jugador;
        e.Jugadores.Add(new EstadoDeudaJugador(1, "41000001", 0, 0m, null));

        Resultado(c.Registrar(new IngresoRequestDTO { Dni = "41000001" }));

        Assert.Equal(new[] { 3 }, e.UltimasCategorias);
    }

    [Fact]
    public void ElDirectorTecnicoSinCategorias_NoVeANadie()
    {
        var (c, a, e, _) = Crear("Director Técnico");
        a.Personas["41000001"] = TipoPersonaIngreso.Jugador;
        e.Jugadores.Add(new EstadoDeudaJugador(1, "41000001", 0, 0m, null));

        Assert.Equal(422, Codigo(c.Registrar(new IngresoRequestDTO { Dni = "41000001" })));
        Assert.Empty(a.Registros);
    }

    // Contrato v1: la respuesta trae el estado, nunca montos ni cantidad de cuotas.
    [Fact]
    public void LaRespuestaNoTieneNingunDatoFinanciero()
    {
        var propiedades = typeof(IngresoResponseDTO).GetProperties().Select(p => p.Name).OrderBy(n => n).ToArray();

        Assert.Equal(new[] { "AccesoPermitido", "AsistenciaRegistrada", "Estado", "EstadoAcceso", "EstadoRegistro", "Mensaje", "YaRegistrada" }, propiedades);
    }

    [Fact]
    public void SoloLosRolesDeIngresoPuedenUsarElEndpoint()
    {
        var atributo = typeof(IntegracionIngresosController).GetCustomAttribute<AuthorizeAttribute>();

        Assert.NotNull(atributo);
        var roles = atributo!.Roles!.Split(',');
        Assert.Contains("Don QR", roles);
        Assert.Contains("Director Técnico", roles);
        Assert.DoesNotContain("Médico", roles);
        Assert.DoesNotContain("Coordinador", roles);
        Assert.DoesNotContain("2", roles); // el Administrador del portal no trabaja en el Deportivo
    }
}

public class CredencialQrTests
{
    private static readonly string ClaveJwt = new string('k', 40);

    private static CredencialQr Crear(string? hmacBase64 = null)
    {
        var valores = new Dictionary<string, string?> { ["Jwt:Key"] = ClaveJwt };
        if (hmacBase64 is not null) valores["CredentialQr:HmacKey"] = hmacBase64;
        return new CredencialQr(new ConfigurationBuilder().AddInMemoryCollection(valores).Build());
    }

    // Misma construccion que el Deportivo: base64url({"Version":1,"CredentialId":"..."}) + "." + base64url(HMAC-SHA256).
    private static string Firmar(byte[] clave, Guid id, int version = 1)
    {
        static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        string datos = B64(JsonSerializer.SerializeToUtf8Bytes(new { Version = version, CredentialId = id }));
        return $"{datos}.{B64(HMACSHA256.HashData(clave, Encoding.ASCII.GetBytes(datos)))}";
    }

    [Fact]
    public void UnaCredencialFirmadaPorElDeportivo_SeValida()
    {
        var id = Guid.NewGuid();
        Assert.Equal(id, Crear().Validar(Firmar(Encoding.UTF8.GetBytes(ClaveJwt), id)));
    }

    [Fact]
    public void ConClaveHmacPropia_SeUsaEsaClave()
    {
        var clave = RandomNumberGenerator.GetBytes(32);
        var id = Guid.NewGuid();
        var servicio = Crear(Convert.ToBase64String(clave));

        Assert.Equal(id, servicio.Validar(Firmar(clave, id)));
        Assert.Null(servicio.Validar(Firmar(Encoding.UTF8.GetBytes(ClaveJwt), id)));
    }

    [Fact]
    public void UnaFirmaAjena_NoSeValida() =>
        Assert.Null(Crear().Validar(Firmar(RandomNumberGenerator.GetBytes(32), Guid.NewGuid())));

    [Fact]
    public void UnaVersionDesconocida_NoSeValida() =>
        Assert.Null(Crear().Validar(Firmar(Encoding.UTF8.GetBytes(ClaveJwt), Guid.NewGuid(), version: 2)));

    [Theory]
    [InlineData("")]
    [InlineData("sin-punto")]
    [InlineData("a.b.c")]
    [InlineData("%%%.%%%")]
    public void BasuraNoSeValida_NiRompe(string texto) => Assert.Null(Crear().Validar(texto));

    [Fact]
    public void ConUnaClaveCorta_NoArranca() =>
        Assert.Throws<InvalidOperationException>(() =>
            new CredencialQr(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Jwt:Key"] = "corta" }).Build()));
}
