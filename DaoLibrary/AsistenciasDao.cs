using System.Data;
using Microsoft.Data.SqlClient;

namespace DaoLibrary;

public enum TipoPersonaIngreso { NoEncontrada, Jugador, Staff, Ambigua }

// Un registro que ya existía el mismo día cuenta como éxito (YaRegistrada): no se duplica.
public sealed record ResultadoRegistroAsistencia(bool PersonaEncontrada, bool YaRegistrada, string? Error = null);

public interface IAsistenciasDao
{
    // El DNI de la persona a la que pertenece una credencial QR vigente (activa y no revocada); null si no existe o está revocada.
    string? DniDeCredencialActiva(Guid idCredencial);

    // Quién es el dueño del DNI entre los jugadores activos y el personal activo.
    TipoPersonaIngreso Identificar(string dni);

    // Una asistencia por persona y por día, en la base compartida con el Portal Deportivo.
    ResultadoRegistroAsistencia Registrar(string dni, string estadoAcceso, string? observaciones);
}

// Escribe en ASISTENCIAS con la conexión auditada de siempre, así el origen y el responsable quedan en la auditoría.
public class AsistenciasDao : IAsistenciasDao
{
    public const string Permitido = "PERMITIDO";

    private readonly string _cadenaConexion;

    public AsistenciasDao(string cadenaConexion) => _cadenaConexion = cadenaConexion;

    public string? DniDeCredencialActiva(Guid idCredencial)
    {
        using SqlConnection conexion = SqlConnectionFactory.Open(_cadenaConexion);
        using var comando = new SqlCommand(
            @"SELECT p.dni FROM CREDENCIALES_QR q JOIN PERSONAS p ON p.PK_id_persona = q.FK_id_persona
              WHERE q.id_credencial = @id AND q.activa = 1 AND q.fecha_revocacion IS NULL", conexion);
        comando.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = idCredencial;
        return comando.ExecuteScalar() as string;
    }

    public TipoPersonaIngreso Identificar(string dni)
    {
        using SqlConnection conexion = SqlConnectionFactory.Open(_cadenaConexion);
        using var comando = new SqlCommand(@"SELECT
              (SELECT COUNT(*) FROM JUGADORES j JOIN PERSONAS p ON p.PK_id_persona = j.FK_id_persona WHERE p.dni = @dni AND j.activo = 1),
              (SELECT COUNT(*) FROM STAFF s JOIN USUARIOS u ON u.PK_id_usuario = s.FK_id_usuario
                  JOIN PERSONAS p ON p.PK_id_persona = u.FK_id_persona WHERE p.dni = @dni AND u.activo = 1)", conexion);
        comando.Parameters.Add("@dni", SqlDbType.VarChar, 20).Value = dni;
        using var lector = comando.ExecuteReader();
        lector.Read();
        int jugadores = lector.GetInt32(0), personal = lector.GetInt32(1);
        if (jugadores + personal > 1) return TipoPersonaIngreso.Ambigua;
        if (jugadores == 1) return TipoPersonaIngreso.Jugador;
        return personal == 1 ? TipoPersonaIngreso.Staff : TipoPersonaIngreso.NoEncontrada;
    }

    public ResultadoRegistroAsistencia Registrar(string dni, string estadoAcceso, string? observaciones)
    {
        using SqlConnection conexion = SqlConnectionFactory.Open(_cadenaConexion);
        using SqlTransaction transaccion = conexion.BeginTransaction(IsolationLevel.Serializable);
        try
        {
            var coincidencias = new List<(int? Jugador, int? Staff)>();
            using (var buscar = new SqlCommand(@"
                SELECT j.PK_id_jugador, CAST(NULL AS int) FROM JUGADORES j WITH (UPDLOCK, HOLDLOCK)
                    JOIN PERSONAS p ON p.PK_id_persona = j.FK_id_persona WHERE p.dni = @dni AND j.activo = 1
                UNION ALL
                SELECT CAST(NULL AS int), s.PK_id_staff FROM STAFF s WITH (UPDLOCK, HOLDLOCK)
                    JOIN USUARIOS u ON u.PK_id_usuario = s.FK_id_usuario JOIN PERSONAS p ON p.PK_id_persona = u.FK_id_persona
                    WHERE p.dni = @dni AND u.activo = 1", conexion, transaccion))
            {
                buscar.Parameters.Add("@dni", SqlDbType.VarChar, 20).Value = dni;
                using var lector = buscar.ExecuteReader();
                while (lector.Read())
                    coincidencias.Add((lector.IsDBNull(0) ? null : lector.GetInt32(0), lector.IsDBNull(1) ? null : lector.GetInt32(1)));
            }
            if (coincidencias.Count != 1)
            {
                transaccion.Rollback();
                return new ResultadoRegistroAsistencia(false, false,
                    coincidencias.Count == 0 ? "El DNI no pertenece a una persona habilitada." : "El DNI está asociado a múltiples personas.");
            }

            var (idJugador, idStaff) = coincidencias[0];
            using (var existe = new SqlCommand(@"SELECT TOP(1) 1 FROM ASISTENCIAS WITH (UPDLOCK, HOLDLOCK)
                    WHERE ((@j IS NOT NULL AND FK_id_jugador = @j) OR (@s IS NOT NULL AND FK_id_staff = @s))
                      AND fecha_hora >= CONVERT(date, GETDATE()) AND fecha_hora < DATEADD(day, 1, CONVERT(date, GETDATE()))", conexion, transaccion))
            {
                existe.Parameters.Add("@j", SqlDbType.Int).Value = (object?)idJugador ?? DBNull.Value;
                existe.Parameters.Add("@s", SqlDbType.Int).Value = (object?)idStaff ?? DBNull.Value;
                if (existe.ExecuteScalar() is not null)
                {
                    transaccion.Commit();
                    return new ResultadoRegistroAsistencia(true, true);
                }
            }

            using (var alta = new SqlCommand(@"INSERT INTO ASISTENCIAS (FK_id_jugador, FK_id_staff, fecha_hora, estado_acceso, observaciones)
                    VALUES (@j, @s, GETDATE(), @estado, @obs)", conexion, transaccion))
            {
                alta.Parameters.Add("@j", SqlDbType.Int).Value = (object?)idJugador ?? DBNull.Value;
                alta.Parameters.Add("@s", SqlDbType.Int).Value = (object?)idStaff ?? DBNull.Value;
                alta.Parameters.Add("@estado", SqlDbType.VarChar, 50).Value = estadoAcceso;
                string? texto = string.IsNullOrWhiteSpace(observaciones) ? null : observaciones.Trim();
                if (texto is { Length: > 500 }) texto = texto[..500];
                alta.Parameters.Add("@obs", SqlDbType.NVarChar, 500).Value = (object?)texto ?? DBNull.Value;
                alta.ExecuteNonQuery();
            }
            transaccion.Commit();
            return new ResultadoRegistroAsistencia(true, false);
        }
        catch
        {
            transaccion.Rollback();
            throw;
        }
    }
}
