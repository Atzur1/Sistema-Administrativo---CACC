/* Integridad de datos del Portal Deportivo en la base unificada.

   Origen: scripts 001 y 003 a 009 de BackEnd/scripts/database del repo del Deportivo (version 4b2e9df del 18/11/2026), integrados en una sola
   tanda (el runner de migraciones no separa por GO) y respetando lo que la base unificada ya tiene:
     - PERSONAS.dni, USUARIOS.email y USUARIOS.FK_id_persona ya son unicos (UX_PERSONAS_dni, UX_USUARIOS_email, UX_USUARIOS_persona): no se repiten.
     - JUGADORES_CATEGORIAS ya es unico por jugador y categoria (UQ_JUGADORES_CATEGORIAS): no se repite.
   Agrega:
     1. posiciones de cancha normalizadas (Arquero, Defensor, Mediocampista, Delantero),
     2. un solo registro de staff por usuario,
     3. nombres de categoria normalizados y unicos,
     4. asignaciones staff-categoria completas y sin repetir,
     5. una ficha medica por jugador, un registro de responsable por persona y un responsable por jugador,
     6. partidos unicos por categoria, fecha, rival y condicion; participaciones validas (minutos 0 a 120, sin jugadores repetidos).
   Si hay datos que violan alguna regla, la migracion se detiene con un mensaje y no cambia nada (corra dentro de la transaccion del runner).
   Es idempotente. En una base nueva y vacia no toca ningun dato. */

/* ---------- 1. Posiciones de cancha ---------- */
UPDATE dbo.JUGADORES
SET posicion_cancha = CASE UPPER(LTRIM(RTRIM(posicion_cancha)))
    WHEN 'ARQUERO' THEN 'Arquero'
    WHEN 'DEFENSOR' THEN 'Defensor'
    WHEN 'MEDIOCAMPISTA' THEN 'Mediocampista'
    WHEN 'VOLANTE' THEN 'Mediocampista'
    WHEN 'DELANTERO' THEN 'Delantero'
    WHEN 'DELANTERA' THEN 'Delantero'
    ELSE posicion_cancha
END
WHERE UPPER(LTRIM(RTRIM(posicion_cancha))) IN ('ARQUERO', 'DEFENSOR', 'MEDIOCAMPISTA', 'VOLANTE', 'DELANTERO', 'DELANTERA');

/* ---------- 2. Un registro de staff por usuario ---------- */
IF EXISTS (SELECT FK_id_usuario FROM dbo.STAFF WHERE FK_id_usuario IS NOT NULL GROUP BY FK_id_usuario HAVING COUNT(*) > 1)
    THROW 51022, 'No se puede proteger STAFF.FK_id_usuario: existen usuarios con mas de un registro de staff.', 1;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.STAFF') AND name = N'UX_STAFF_USUARIO')
    CREATE UNIQUE INDEX UX_STAFF_USUARIO ON dbo.STAFF(FK_id_usuario) WHERE FK_id_usuario IS NOT NULL;

/* ---------- 3. Nombres de categoria normalizados y unicos ---------- */
DECLARE @CategoriasNormalizadas TABLE (id int NOT NULL PRIMARY KEY, nombre varchar(100) NULL);

INSERT INTO @CategoriasNormalizadas (id, nombre)
SELECT PK_id_categoria,
       LTRIM(RTRIM(REPLACE(REPLACE(REPLACE(nombre_categoria, CHAR(9), ' '), CHAR(10), ' '), CHAR(13), ' ')))
FROM dbo.CATEGORIAS WITH (UPDLOCK, HOLDLOCK);

WHILE EXISTS (SELECT 1 FROM @CategoriasNormalizadas WHERE nombre LIKE '%  %')
    UPDATE @CategoriasNormalizadas SET nombre = REPLACE(nombre, '  ', ' ') WHERE nombre LIKE '%  %';

IF EXISTS (SELECT 1 FROM @CategoriasNormalizadas WHERE nombre IS NULL OR nombre = '')
    THROW 51050, 'No se puede proteger CATEGORIAS: existen nombres vacios.', 1;

IF EXISTS (
    SELECT nombre COLLATE Modern_Spanish_CI_AS FROM @CategoriasNormalizadas
    GROUP BY nombre COLLATE Modern_Spanish_CI_AS HAVING COUNT(*) > 1
)
    THROW 51051, 'No se puede proteger CATEGORIAS: existen nombres duplicados al normalizar espacios y mayusculas.', 1;

UPDATE c SET nombre_categoria = n.nombre
FROM dbo.CATEGORIAS c
INNER JOIN @CategoriasNormalizadas n ON n.id = c.PK_id_categoria
WHERE c.nombre_categoria <> n.nombre;

IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.CATEGORIAS') AND name = N'nombre_categoria' AND is_nullable = 1)
    ALTER TABLE dbo.CATEGORIAS ALTER COLUMN nombre_categoria varchar(100) COLLATE Modern_Spanish_CI_AS NOT NULL;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID(N'dbo.CATEGORIAS') AND name = N'CK_CATEGORIAS_NOMBRE_NORMALIZADO')
    ALTER TABLE dbo.CATEGORIAS WITH CHECK ADD CONSTRAINT CK_CATEGORIAS_NOMBRE_NORMALIZADO CHECK (
        nombre_categoria = LTRIM(RTRIM(nombre_categoria))
        AND nombre_categoria NOT LIKE '%  %'
        AND CHARINDEX(CHAR(9), nombre_categoria) = 0
        AND CHARINDEX(CHAR(10), nombre_categoria) = 0
        AND CHARINDEX(CHAR(13), nombre_categoria) = 0
    );

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.CATEGORIAS') AND name = N'UX_CATEGORIAS_NOMBRE')
    CREATE UNIQUE INDEX UX_CATEGORIAS_NOMBRE ON dbo.CATEGORIAS(nombre_categoria);

/* ---------- 4. Asignaciones staff-categoria completas y sin repetir ---------- */
DELETE FROM dbo.STAFF_CATEGORIAS WHERE FK_id_staff IS NULL OR FK_id_categoria IS NULL;

IF EXISTS (SELECT 1 FROM dbo.STAFF_CATEGORIAS GROUP BY FK_id_staff, FK_id_categoria HAVING COUNT_BIG(*) > 1)
    THROW 51033, 'Existen asignaciones staff-categoria duplicadas. La migracion no modifico datos.', 1;

IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.STAFF_CATEGORIAS') AND name = N'FK_id_staff' AND is_nullable = 1)
    ALTER TABLE dbo.STAFF_CATEGORIAS ALTER COLUMN FK_id_staff int NOT NULL;

IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.STAFF_CATEGORIAS') AND name = N'FK_id_categoria' AND is_nullable = 1)
    ALTER TABLE dbo.STAFF_CATEGORIAS ALTER COLUMN FK_id_categoria int NOT NULL;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.STAFF_CATEGORIAS') AND name = N'UX_STAFF_CATEGORIAS_STAFF_CATEGORIA')
    CREATE UNIQUE INDEX UX_STAFF_CATEGORIAS_STAFF_CATEGORIA ON dbo.STAFF_CATEGORIAS(FK_id_staff, FK_id_categoria);

/* ---------- 5. Una ficha medica por jugador y un responsable por jugador ---------- */
IF EXISTS (SELECT 1 FROM dbo.FICHAS_MEDICAS WHERE FK_id_jugador IS NULL)
    THROW 51070, 'FICHAS_MEDICAS contiene relaciones sin jugador. Corrija los datos antes de aplicar la migracion.', 1;
IF EXISTS (SELECT FK_id_jugador FROM dbo.FICHAS_MEDICAS GROUP BY FK_id_jugador HAVING COUNT(*) > 1)
    THROW 51071, 'Un jugador posee mas de una ficha medica. Corrija los datos antes de aplicar la migracion.', 1;
IF EXISTS (SELECT 1 FROM dbo.RESPONSABLES WHERE FK_id_persona IS NULL)
    THROW 51072, 'RESPONSABLES contiene relaciones sin persona. Corrija los datos antes de aplicar la migracion.', 1;
IF EXISTS (SELECT FK_id_persona FROM dbo.RESPONSABLES GROUP BY FK_id_persona HAVING COUNT(*) > 1)
    THROW 51073, 'Una persona posee mas de un registro de responsable. Corrija los datos antes de aplicar la migracion.', 1;
IF EXISTS (SELECT 1 FROM dbo.JUGADORES_RESPONSABLES WHERE FK_id_jugador IS NULL OR FK_id_responsable IS NULL)
    THROW 51074, 'JUGADORES_RESPONSABLES contiene relaciones incompletas. Corrija los datos antes de aplicar la migracion.', 1;
IF EXISTS (SELECT FK_id_jugador FROM dbo.JUGADORES_RESPONSABLES GROUP BY FK_id_jugador HAVING COUNT(*) > 1)
    THROW 51075, 'Un jugador posee mas de un responsable. Corrija los datos antes de aplicar la migracion.', 1;

IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.FICHAS_MEDICAS') AND name = N'FK_id_jugador' AND is_nullable = 1)
    ALTER TABLE dbo.FICHAS_MEDICAS ALTER COLUMN FK_id_jugador int NOT NULL;
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.RESPONSABLES') AND name = N'FK_id_persona' AND is_nullable = 1)
    ALTER TABLE dbo.RESPONSABLES ALTER COLUMN FK_id_persona int NOT NULL;
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.JUGADORES_RESPONSABLES') AND name = N'FK_id_jugador' AND is_nullable = 1)
    ALTER TABLE dbo.JUGADORES_RESPONSABLES ALTER COLUMN FK_id_jugador int NOT NULL;
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.JUGADORES_RESPONSABLES') AND name = N'FK_id_responsable' AND is_nullable = 1)
    ALTER TABLE dbo.JUGADORES_RESPONSABLES ALTER COLUMN FK_id_responsable int NOT NULL;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.FICHAS_MEDICAS') AND name = N'UX_FICHAS_MEDICAS_JUGADOR')
    CREATE UNIQUE INDEX UX_FICHAS_MEDICAS_JUGADOR ON dbo.FICHAS_MEDICAS(FK_id_jugador);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.RESPONSABLES') AND name = N'UX_RESPONSABLES_PERSONA')
    CREATE UNIQUE INDEX UX_RESPONSABLES_PERSONA ON dbo.RESPONSABLES(FK_id_persona);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.JUGADORES_RESPONSABLES') AND name = N'UX_JUGADORES_RESPONSABLES_JUGADOR')
    CREATE UNIQUE INDEX UX_JUGADORES_RESPONSABLES_JUGADOR ON dbo.JUGADORES_RESPONSABLES(FK_id_jugador);

/* ---------- 6. Partidos unicos y participaciones validas ---------- */
IF EXISTS (
    SELECT FK_id_categoria, fecha_partido, UPPER(LTRIM(RTRIM(rival))), UPPER(ISNULL(LTRIM(RTRIM(condicion_localia)), ''))
    FROM dbo.HISTORIAL_PARTIDOS
    WHERE FK_id_categoria IS NOT NULL AND fecha_partido IS NOT NULL AND rival IS NOT NULL
    GROUP BY FK_id_categoria, fecha_partido, UPPER(LTRIM(RTRIM(rival))), UPPER(ISNULL(LTRIM(RTRIM(condicion_localia)), ''))
    HAVING COUNT(*) > 1
)
    THROW 51030, 'No se puede proteger HISTORIAL_PARTIDOS: existen partidos duplicados para la misma categoria, fecha, rival y condicion.', 1;

UPDATE dbo.HISTORIAL_PARTIDOS
SET rival = LTRIM(RTRIM(rival)), condicion_localia = NULLIF(LTRIM(RTRIM(condicion_localia)), '');

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.HISTORIAL_PARTIDOS') AND name = N'UX_HISTORIAL_PARTIDOS_IDENTIDAD')
    CREATE UNIQUE INDEX UX_HISTORIAL_PARTIDOS_IDENTIDAD
        ON dbo.HISTORIAL_PARTIDOS(FK_id_categoria, fecha_partido, rival, condicion_localia)
        WHERE FK_id_categoria IS NOT NULL AND fecha_partido IS NOT NULL AND rival IS NOT NULL;

IF EXISTS (
    SELECT 1 FROM dbo.JUGADORES_PARTIDOS
    WHERE FK_id_partido IS NULL OR FK_id_jugador IS NULL OR minutos_jugados IS NULL OR minutos_jugados < 0 OR minutos_jugados > 120
)
    THROW 51040, 'No se puede proteger JUGADORES_PARTIDOS: existen claves nulas o minutos fuera del rango 0-120.', 1;
IF EXISTS (SELECT FK_id_partido, FK_id_jugador FROM dbo.JUGADORES_PARTIDOS GROUP BY FK_id_partido, FK_id_jugador HAVING COUNT(*) > 1)
    THROW 51041, 'No se puede proteger JUGADORES_PARTIDOS: existen jugadores repetidos en un mismo partido.', 1;

IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.JUGADORES_PARTIDOS') AND name = N'FK_id_partido' AND is_nullable = 1)
    ALTER TABLE dbo.JUGADORES_PARTIDOS ALTER COLUMN FK_id_partido int NOT NULL;
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.JUGADORES_PARTIDOS') AND name = N'FK_id_jugador' AND is_nullable = 1)
    ALTER TABLE dbo.JUGADORES_PARTIDOS ALTER COLUMN FK_id_jugador int NOT NULL;
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.JUGADORES_PARTIDOS') AND name = N'minutos_jugados' AND is_nullable = 1)
    ALTER TABLE dbo.JUGADORES_PARTIDOS ALTER COLUMN minutos_jugados int NOT NULL;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.JUGADORES_PARTIDOS') AND name = N'UX_JUGADORES_PARTIDOS_PARTIDO_JUGADOR')
    CREATE UNIQUE INDEX UX_JUGADORES_PARTIDOS_PARTIDO_JUGADOR ON dbo.JUGADORES_PARTIDOS(FK_id_partido, FK_id_jugador);

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID(N'dbo.JUGADORES_PARTIDOS') AND name = N'CK_JUGADORES_PARTIDOS_MINUTOS')
    ALTER TABLE dbo.JUGADORES_PARTIDOS WITH CHECK ADD CONSTRAINT CK_JUGADORES_PARTIDOS_MINUTOS CHECK (minutos_jugados >= 0 AND minutos_jugados <= 120);
