/*
  V20261202_01 - Un jugador no se borra desde una conexion que no se identifica

  La baja de un jugador es siempre logica (JUGADORES.activo y fecha_baja) y la registra el Portal Administrativo. El Portal
  Deportivo tiene un borrado fisico heredado que no se usa y que arrastraria el historial de pagos y asistencias. Esta
  proteccion lo impide en la base, aunque alguien llegue a su API sin pasar por la puerta de entrada de la unificacion.

  Las conexiones del Portal Administrativo informan su origen en SESSION_CONTEXT('origen') (incluida la anulacion de un alta
  hecha por error, que es el unico borrado fisico permitido). Una conexion que no informa origen no puede borrar jugadores.

  Idempotente: si el trigger ya existe, no hace nada. Un solo lote, sin transacciones propias.
*/
IF OBJECT_ID(N'dbo.TR_JUGADORES_SIN_BORRADO_ANONIMO', N'TR') IS NULL
    EXEC (N'CREATE TRIGGER dbo.TR_JUGADORES_SIN_BORRADO_ANONIMO ON dbo.JUGADORES AFTER DELETE AS
    BEGIN
        SET NOCOUNT ON;
        IF SESSION_CONTEXT(N''origen'') IS NULL
            THROW 51030, N''Un jugador no se borra: la baja es logica y la registra el Portal Administrativo.'', 1;
    END');
