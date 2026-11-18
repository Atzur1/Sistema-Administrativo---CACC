# CI/CD del Sistema CACC en GitLab

## Contexto y alcance

- **Repositorio**: `https://git.icgb.com.ar/fdiaz/cacc-unificacion`. Rama predeterminada: `dockerizacion`.
- **Infraestructura** (correo de DevOps, EncodeLabs): ambiente de desarrollo compartido con Docker, Docker Compose y un runner de GitLab con tag **`Estudiantes`** (respetar mayúsculas). DevOps coordina los puertos de cada proyecto antes de publicar.
- **Reglas del ambiente**: no subir contraseñas ni credenciales al repositorio y no ejecutar limpieza global de Docker (`docker system prune`, `docker image prune`, etc.) en el host compartido.
- **Referencia de DevOps**: un job `deploy` con `tags: [Estudiantes]`, `resource_group: deploy`, `docker compose -p "$CI_PROJECT_PATH_SLUG" up -d --build` y `ps`, solo en la rama predeterminada. El pipeline de este repositorio parte de esa referencia y le agrega pruebas, validación de variables y smoke.

El flujo anterior (Container Registry, tres runners dedicados, DinD y despliegue por SSH a un servidor propio) se retiró porque no corresponde a la infraestructura provista. Puede recuperarse del historial de Git (commit `962bd74`) si en el futuro se cuenta con un servidor dedicado.

## Flujo del pipeline

| Stage | Job | Cuándo | Qué hace |
|---|---|---|---|
| `test` | `test_backend` | Cada push y MR | `.ci/run-backend-tests.sh` construye `.ci/tests.Dockerfile` (SDK 10 + runtimes 9), compila y ejecuta `dotnet test`, exporta TRX y JUnit a `artifacts/test-results/results/`. Falla si alguna prueba falla, pero publica el reporte igual. |
| `test` | `test_ci_scripts` | Cada push y MR | Construye el stage `ci-scripts`: `sh -n` de todos los scripts y `unittest` de `.ci/tests` con un `docker` falso (no toca el daemon ni la red). |
| `deploy` | `deploy_app` | **Manual**, solo en `dockerizacion` y con `CACC_DEPLOY_ENABLED=true` | `.ci/deploy-compose.sh`: valida variables sin imprimirlas, `docker compose -p "$CI_PROJECT_PATH_SLUG" config --quiet`, `up -d --build --remove-orphans` y `ps`. Espera a todos los jobs de `test`. `resource_group: deploy` impide dos despliegues simultáneos. |
| `verify` | `smoke_app` | Después de `deploy_app` | `.ci/smoke-compose.sh`: desde el contenedor `frontend`, exige `/healthz` 200 y `/api/Categorias` **401 con `WWW-Authenticate: Bearer`**, con reintentos finitos. |

Decisiones de diseño:

- **Todo corre dentro de Docker.** El runner solo garantiza Docker y Compose, así que el SDK de .NET y Python viven en imágenes (`.ci/tests.Dockerfile`). Los jobs no declaran `image:` y solo usan el CLI de `docker`: funcionan igual si el runner es *shell* o *docker* con socket. Los scripts son POSIX `sh` (no requieren bash).
- **Nada global en el host compartido.** Las imágenes de prueba llevan el tag `<slug>-backend-tests:<pipeline>` y el job las borra al terminar. Las imágenes desplegadas se nombran `<slug>-backend:desarrollo` y `<slug>-frontend:desarrollo` para no chocar con otros equipos. Ningún script ejecuta `prune` (lo verifican los tests).
- **Sin pipelines duplicados**: si una rama tiene un MR abierto, solo corre el pipeline del MR.
- **Pruebas SQL omitidas**: `CACC_TEST_DB` nunca se define en CI, así que las 173 pruebas de integración con base se saltean solas. Es un hueco conocido y se informa en el log, no se oculta.

## Variables CI/CD (Settings → CI/CD → Variables)

Nunca escribir valores reales en el repositorio ni en esta guía. Las variables con secretos deben ser **Protected** y **Masked** (o *Masked and hidden*). La rama `dockerizacion` debe estar **protegida**; si no, las variables protegidas no llegan al job.

| Variable | Obligatoria | Uso |
|---|---|---|
| `CACC_DEPLOY_ENABLED` | Sí, para desplegar | `true` habilita el botón de deploy. Por defecto `false`. |
| `FRONTEND_PORT` | Sí | Puerto **asignado por DevOps**. El script no usa un valor por defecto para no ocupar un puerto de otro equipo. Rango 1024..65535. |
| `FRONTEND_BIND` | No | IPv4 donde se publica el frontend. Por defecto `127.0.0.1` (solo local). DevOps indica si corresponde `0.0.0.0`. |
| `SQL_CONNECTION_STRING` | Sí (secreto) | Cadena de la cuenta SQL **restringida** de la API, hacia un SQL Server alcanzable desde el host compartido. |
| `JWT_KEY` | Sí (secreto) | Mínimo 32 caracteres aleatorios. |
| `INTEGRACION_CLAVE_DEPORTIVO` | Sí (secreto) | Mínimo 32 caracteres aleatorios. |
| `PUBLIC_URL` | Sí | URL pública del frontend (enlaces de correo). |
| `DEPORTIVO_URL` | Sí | URL pública del portal Deportivo (se compila en el bundle). |
| `PUBLIC_SCHEME` | No | `https` por defecto: nginx informa ese esquema a la API. La API rechaza HTTP (403), así que el smoke falla si el ambiente no tiene TLS delante. |
| `JWT_ISSUER`, `JWT_AUDIENCE`, `SMTP_*` | No | Mismos nombres que `docker-compose.yml`. |
| `CACC_SMOKE_ATTEMPTS`, `CACC_SMOKE_INTERVAL_SECONDS` | No | Reintentos del smoke (por defecto 12 y 5). |

Las variables del flujo anterior (`CACC_DEPLOY_HOST`, `CACC_DEPLOY_USER`, `CACC_DEPLOY_SSH_KEY`, `CACC_DEPLOY_KNOWN_HOSTS`, `CACC_DEPLOY_ROOT`, `CACC_DEPLOY_ENV_FILE`, `CACC_PUBLIC_URL`, `CACC_*_RUNNER_TAG`, etc.) ya no se usan y pueden eliminarse.

## Diagnóstico del host compartido

El job manual `diagnose_host` (`.ci/diagnose-host.sh`, solo lectura, imprime únicamente números de puerto) se puede ejecutar en cualquier rama. Opcionalmente, al darle Play se puede definir `CACC_DIAG_SQL_HOST` (y `CACC_DIAG_SQL_PORT`) para probar si un SQL Server es alcanzable por TCP desde el host.

Resultado del 18/11/2026 (job 838, `vm-estudiantes-dev-01`, Linux 6.8, Docker 29.9.3, Compose 5.7.0):

- En escucha hacia afuera **solo SSH (22)**; nada en 80/443, **sin proxy ni TLS**. Desde Internet, `176.52.134.40` tampoco responde por 80/443.
- **Ningún contenedor publica puertos** todavía; el rango 18080..18099 está libre.
- **Sin SQL Server** en el host (nada en 1433).

Consecuencias: el puerto puede proponerse (por ejemplo `18080`), pero exponerlo hacia afuera depende del firewall que administra DevOps; sin TLS delante la API rechaza las peticiones (403), así que el ambiente necesita un proxy HTTPS de DevOps o una decisión explícita de aceptar HTTP solo para desarrollo; y la base debe estar en otro servidor alcanzable desde la VM.

## Activación paso a paso

1. Integrar estos cambios en `dockerizacion` mediante MR. El primer pipeline corre solo `test_backend` y `test_ci_scripts` (deploy deshabilitado).
2. Revisar en **Build → Pipelines** que ambos jobs tomen el runner `Estudiantes` y terminen en verde. Revisar la pestaña **Tests** (reporte JUnit).
3. Pedir a DevOps el puerto asignado y si el frontend se publica en `127.0.0.1` o `0.0.0.0`, y detrás de qué proxy/TLS.
4. Confirmar un SQL Server alcanzable desde el host compartido, con esquema y migraciones aplicados por el procedimiento de `database/` (la API arranca con `DatabaseMigrations__Enabled=false`).
5. Cargar las variables de la tabla y poner `CACC_DEPLOY_ENABLED=true`.
6. En un pipeline nuevo de `dockerizacion`, ejecutar **`deploy_app`** con el botón manual. `smoke_app` corre a continuación.
7. Si el smoke falla: `docker compose -p <slug> logs backend` (desde un job o con acceso que provea DevOps). Un smoke fallido **no** hace rollback automático.

## Rollback

`docker compose up --build` reconstruye desde el commit del pipeline. Para volver a una versión anterior: **re-ejecutar `deploy_app` en el pipeline del último commit bueno** (Build → Pipelines → ese pipeline), o revertir el commit en `dockerizacion` con un MR y desplegar el pipeline resultante. Re-ejecutar un deploy viejo requiere que en Settings → CI/CD → General pipelines esté habilitado *Allow job retries for rollback deployments*, porque *Prevent outdated deployment jobs* lo bloquea; si no se puede cambiar, usar el revert. El rollback no revierte datos ni esquema de SQL.

## Verificaciones de esta entrega

| Verificación | Resultado |
|---|---|
| `python -m unittest discover -s .ci/tests -p 'test_*.py'` | **PASS: 16 tests** (12 de los scripts nuevos con TDD, RED → GREEN; 4 de `trx_to_junit.py`). |
| `sh -n` de `.ci/*.sh` | **PASS**. |
| Pipeline real **#392** (rama `ci/runner-estudiantes`, commit `8b8aa27`, 18/11/2026) | **PASS**. Runner `Estudiantes` = executor **shell (bash)** en `vm-estudiantes-dev-01`, gitlab-runner 19.5.3, BuildKit disponible. `test_backend`: **993 tests, 820 passed, 0 failed, 173 skipped** (SQL), reporte JUnit publicado; 9 min en frío (descarga de imágenes base y un timeout de NuGet recuperado por reintento). `test_ci_scripts`: **16 tests OK**. |
| Deploy y smoke en el ambiente compartido | **NO EJECUTADO**: requiere puerto asignado por DevOps, variables protegidas y SQL alcanzable. |

## Relación con la Gestión de la Configuración del Software

El pipeline es la forma concreta en que el proyecto aplica la Gestión de la Configuración (SCM) en un contexto ágil: el control deja de depender de un comité que revisa cada cambio a mano y pasa a estar **automatizado, integrado al sprint y bajo responsabilidad de todo el equipo**, sin perder trazabilidad ni integridad.

### Conceptos generales aplicados

| Concepto SCM | Cómo se materializa |
|---|---|
| **Ítem de configuración** | Código C# (`ApiGestion`, `DaoLibrary`, `EntityLibrary`, `ServiceLibrary`), frontend (`frontend-cacc`), pruebas (`ApiGestion.Tests`, `.ci/tests`), migraciones `database/migrations/V<fecha>_<nn>`, Dockerfiles, `docker-compose.yml`, `.gitlab-ci.yml`, scripts `.ci/*`, `.gitattributes` y esta documentación. Todos versionados en Git. |
| **Versión** | El SHA del commit identifica unívocamente el estado de todos los ítems; cada pipeline y cada despliegue quedan asociados a ese SHA. |
| **Variante** | Mismo producto, distintas configuraciones que **coexisten**: ejecución local (`.env.docker`, `127.0.0.1`) y ambiente compartido (variables de GitLab, puerto asignado). Se diferencian solo por configuración, no por código. |
| **Configuración** | SHA + variables del entorno `desarrollo` en GitLab: la "foto" de lo que corre en un momento dado. |
| **Repositorio** | Git distribuido: GitHub (desarrollo del equipo) y GitLab del instituto (integración y despliegue). |
| **Rama / Merge** | Ramas por historia (`feat/HU-xxx`, `fix/HU-xxx`) e integración por MR con pipeline obligatorio. `dockerizacion` es la rama estable y la única que puede desplegar. |
| **Release** | El despliegue registrado en **Operate → Environments → desarrollo**: qué SHA está corriendo y desde cuándo. |

### Línea base

- **De especificación**: ERS e historias de usuario aprobadas (HU-xxx), y los contratos de esta guía.
- **Operacional**: un commit de `dockerizacion` cuyo pipeline pasó las pruebas, se desplegó con `deploy_app` y superó `smoke_app`. Es el punto de referencia estable para seguir desarrollando.
- **Rollback**: volver a desplegar el pipeline de la línea base anterior (ver *Rollback*). No revierte el esquema SQL.

### Actividades de SCM

| Actividad | Implementación |
|---|---|
| **Identificación de ítems** | Convenciones: ramas `feat|fix/HU-xxx-descripcion`, migraciones `V<AAAAMMDD>_<nn>` con versión única (el commit `cca4abf` corrigió una versión duplicada), proyecto Compose `<slug>` e imágenes `<slug>-backend:desarrollo`. `.gitattributes` fija LF en scripts para que el ítem sea idéntico en Windows y en el runner Linux. |
| **Control de cambios** | Todo cambio entra por MR con pipeline; `dockerizacion` protegida; deploy **manual** y serializado por `resource_group`. En ágil, la revisión del MR y la decisión de desplegar cumplen el rol de *orden de cambio* y aprobación del comité. |
| **Auditoría física** | Automatizada: `sh -n` de scripts, validación de nombres y formatos de variables antes de tocar Docker, `docker compose config --quiet`. Verifica que los ítems estén donde y como el plan define. |
| **Auditoría funcional** | Pruebas automatizadas con reporte JUnit; 44 archivos de prueba referencian historias `HU-xxx`, lo que permite seguir requerimiento → prueba → commit. El smoke verifica el contrato público (nginx + API con autenticación Bearer). |
| **Trazabilidad** | HU → rama/MR → commit SHA → pipeline (reporte de tests) → despliegue en el entorno `desarrollo`. Se recorre en ambos sentidos. |
| **Informe de estado** | Build → Pipelines (estado por SHA), pestaña Tests, Operate → Environments (qué versión corre) y `docker compose ps` en el log del deploy. Responde qué versión implementa un cambio aprobado y qué difiere entre versiones (`git diff <sha1> <sha2>`). |

### Integración continua, entrega continua y estrategias de despliegue

- **Integración continua (CI)**: cada push y MR compila y prueba automáticamente en el runner compartido; los errores se detectan antes de integrar a la rama estable. Los scripts del pipeline se desarrollaron con TDD.
- **Entrega continua (Continuous Delivery)**, no despliegue continuo: cada commit de `dockerizacion` queda **listo para desplegar**, pero el paso al ambiente lo decide una persona (Product Owner o responsable designado) con el botón `deploy_app`. Es el "componente humano en la toma de decisión" de la entrega continua; la CI es su prerrequisito porque el deploy espera a todas las pruebas. Pasar a despliegue continuo es quitar `when: manual`, como en la referencia de DevOps; se mantuvo manual por tratarse de un ambiente compartido.
- **Canary deployment**: **no implementado**. Hay una sola instancia por proyecto y no existe enrutamiento por porcentaje de usuarios.
- **Blue-Green deployment**: **no implementado**. `up -d --build` reemplaza los contenedores con una breve interrupción. Alternativa para un servidor propio: dos proyectos Compose (`<slug>-blue`, `<slug>-green`) en puertos distintos, smoke contra el inactivo y cambio del proxy. *Ventaja*: corte casi nulo y rollback instantáneo. *Costo*: el doble de puertos y recursos (escasos en un host compartido), control del proxy que hoy administra DevOps y migraciones compatibles con ambas versiones.

### Beneficios y limitaciones observadas

- **Beneficios**: menor retrabajo (errores detectados por MR), visibilidad del estado de cada versión, protección contra cambios no revisados en la rama estable, despliegue reproducible desde el SHA y secretos fuera del repositorio.
- **Limitaciones**: las pruebas SQL no corren en CI; el ambiente es de desarrollo, no productivo; el rollback no cubre la base de datos; no hay análisis de seguridad automatizado (los templates SAST/Secret Detection de GitLab requieren un runner *docker executor* confirmado y se retiraron). El primer pipeline real definirá la primera línea base operacional.
