# CI/CD de ApiGestion en GitLab

## Estado comprobado y alcance

### Integración funcional del 6 de noviembre de 2026

El commit `53aaae4f479ef3ce812908ead1bd08b66592b4fe` integra por merge normal la aplicación de GitHub/FramD `7a6a8276eca09dc6bd9368bb38fbca76d4bca83b` sobre GitLab `962bd747c3ce26af7ac1ea97798573272378acc7`, conservando ambos historiales. API, frontend, librerías, pruebas y migraciones corresponden ahora a esa versión funcional. Se conserva sin cambios el pipeline, los scripts de entrega y el target Docker `ci-runtime` de GitLab. El único conflicto fue `.gitignore`: se conservaron ambas listas de exclusión, incluidos secretos locales, evidencias CI y bytecode Python.

La API integrada incluye HTTPS obligatorio, credencial de integración Deportivo y listas explícitas de proxies/redes confiables. Sus claves ya tienen efecto real; revisar los parámetros en el [Manual Técnico](Manual-Tecnico-CACC.md). La actualización del código **no aplica migraciones SQL ni despliega servicios**: esas operaciones siguen separadas.

La publicación se realiza con `git push -o ci.skip`: no ejecuta compilaciones ni activa la canalización. No se modifican variables, runners, credenciales ni destinos en esta integración funcional. El primer pipeline real deberá validar build, pruebas .NET/frontend según su alcance, analyzers y scanners; las verificaciones locales sin build no sustituyen esos controles.

### Configuración e infraestructura verificadas

La inspección inicial del 5 de noviembre encontró el proyecto GitLab 10, rama predeterminada `dockerizacion` y base `cb96c2c7`, sin runners ni variables. Auto DevOps quedó desactivado y se integró el pipeline propio mediante tres commits, hasta `962bd747`; el pipeline #381 quedó omitido. Después de esa inspección se persistieron estas **seis variables reales**, no credenciales:

| Variable | Valor | Environment scope |
|---|---|---|
| `CACC_CI_RUNNER_TAG` | `cacc-ci` | `*` |
| `CACC_IMAGE_RUNNER_TAG` | `cacc-image` | `*` |
| `CACC_DEPLOY_RUNNER_TAG` | `cacc-deploy` | `*` |
| `CACC_DEPLOY_ENVIRONMENT` | `staging` | `*` |
| `CACC_DEPLOY_ENABLED` | `false` | `*` |
| `CACC_BACKEND_PORT` | `18080` | `staging` |

`CACC_DEPLOY_ENABLED` está protegida. Las etiquetas no crean runners y el flag no habilita despliegues.

En la preparación posterior de WSL se verificaron Ubuntu 22.04, Docker Desktop y GitLab Runner 19.5.2. El servicio Runner quedó detenido y sin perfiles registrados. La creación y persistencia de credenciales, el registro de runners y su activación siguen pendientes; no fueron autorizados como parte de esta integración de código. La propuesta DinD rootless requiere ajustar y validar el servicio del pipeline antes de usarla: el YAML actual conserva `docker:29.1.4-dind` y no coincide con la allowlist rootless propuesta.

La interfaz inspeccionada de GitLab 19.5.3-ee no ofrecía Container Registry: su disponibilidad y `CI_REGISTRY*` requieren confirmación del administrador; Package Registry es otro servicio. Algunos enlaces anunciaban `http://gitlab.example.com` pese al acceso por `https://git.icgb.com.ar`: revisar configuración de URLs/DNS/TLS del servidor, sin desactivar su validación. No se ha comprobado la causa del servidor.

No se informaron servidor/usuario SSH ni URL pública reales de despliegue. Siguen pendientes sus secretos y el aprovisionamiento del proxy/destino. El despliegue permanece deshabilitado; no se ejecutaron builds, publicación de imágenes, migraciones SQL ni despliegues.

## Flujo y archivos

`.gitlab-ci.yml` define:

1. **build**: SDK 10 según `global.json`; restaura paquetes, compila API/tests Release una vez y publica con `--no-build`. Conserva binarios, `obj` y `artifacts/publish` por un día.
2. **test**: instala explícitamente runtimes **.NET 9 y ASP.NET Core 9** mediante el [instalador oficial](https://learn.microsoft.com/dotnet/core/tools/dotnet-install-script), porque los proyectos apuntan a `net9.0`; también instala fontconfig/DejaVu para las pruebas PDF, igual que la imagen runtime. Restaura paquetes si falta caché y ejecuta `dotnet test --no-build --no-restore`. Elimina del proceso `CACC_TEST_DB` y `CACC_TEST_DB_DESCARTABLE`: las pruebas SQL se omiten deliberadamente. TRX y JUnit se conservan una semana; `.ci/trx_to_junit.py` falla ante resultados ausentes o inválidos.
3. **test** también ejecuta pruebas funcionales de infraestructura y `code_quality`: `dotnet format analyzers ... --verify-no-changes --no-restore --severity warn`, con log. Este es el reemplazo del control legacy CodeClimate: cubre C# y referencias de la API; **no equivale a analizar el frontend ni produce un reporte GitLab Code Quality**. El baseline real queda pendiente del primer CI; no se garantiza que esté verde.
4. **package**: `.ci/package.sh` crea y publica solamente `$CI_REGISTRY_IMAGE/backend:$CI_COMMIT_SHA`. El target `ci-runtime` de `ApiGestion/Dockerfile` empaqueta el artefacto probado; BuildKit omite el stage de compilación. El último target `runtime` conserva el funcionamiento del Dockerfile/Compose local. `.dockerignore` permite únicamente la carpeta de publicación adicional.
5. **security**: templates oficiales [SAST](https://docs.gitlab.com/user/application_security/sast/), [Secret Detection](https://docs.gitlab.com/user/application_security/secret_detection/pipeline/) y [Container Scanning](https://docs.gitlab.com/user/application_security/container_scanning/). Semgrep y detección de secretos se ejecutan en ramas/MR; el escaneo de contenedor usa la imagen exacta del SHA. Los errores de ejecución son bloqueantes (`allow_failure: false`). **Un hallazgo no implica por sí solo exit distinto de cero en estos analizadores**: aceptación de vulnerabilidades y políticas de aprobación deben acordarse por separado; inspeccionar los reportes antes del despliegue manual.
6. **deploy** manual: requiere flag explícito, rama predeterminada protegida y origen `push` o `web`; excluye tags y MR. No usa `needs`, por lo que espera TODOS los jobs anteriores, incluidos los de seguridad. `.ci/deploy.sh` valida entradas antes de SSH y transfiere Compose/script a una carpeta por SHA. `.ci/deploy-remote.sh` hace login temporal, pull y `up --no-build --no-deps backend`.
7. **smoke**: solamente después de deploy exitoso. `.ci/smoke.py` consulta HTTPS con validación de certificado, sin redirecciones ni credenciales. Por defecto exige `/api/Categorias` **401 con challenge Bearer**, sin HTML; reintentos finitos y timeout. Una respuesta 200, 3xx, 403 o 5xx no sirve como éxito predeterminado. Endpoint alternativo: solo códigos 2xx con JSON o 401 Bearer.

El smoke confirma contrato de transporte/proxy/API/autenticación: **no prueba DB, readiness completa ni SHA desplegado**. `/healthz` existente pertenece a nginx y no demuestra salud de la API. El bloqueo por entorno serializa los jobs deploy; el smoke posterior no mantiene ese bloqueo y puede observar un despliegue más reciente.

Los templates de seguridad analizan los archivos aplicables del repositorio; no se elimina su cobertura del frontend. La verificación GitHub existente instala SDK 9 aunque `global.json` requiere SDK 10: discrepancia identificada, fuera de este cambio de GitLab.

## Runners: contratos que debe crear el administrador

| Tag por defecto | Variable que lo cambia | Requisito |
|---|---|---|
| `cacc-ci` | `CACC_CI_RUNNER_TAG` | Docker executor Linux **sin privilegios**; acceso TLS a GitLab, NuGet, Microsoft y registry de analizadores. |
| `cacc-image` | `CACC_IMAGE_RUNNER_TAG` | Runner **dedicado y aislado** para Docker-in-Docker TLS; Docker executor con privilegios y volumen compartido `/certs/client`. Sin socket Docker del host, secretos de producción ni red de producción. Preferir máquinas efímeras, restringidas al proyecto. |
| `cacc-deploy` | `CACC_DEPLOY_RUNNER_TAG` | Docker executor Linux **sin privilegios**, protegido; salida SSH al servidor y HTTPS al sitio público. Puede compartir infraestructura/tag con el primero si el administrador conserva el aislamiento y alcance protegido. |

Estos tags son propuestas, **no runners ya instalados**. Registrar desde Settings → CI/CD → Runners con los tokens de creación del GitLab instalado, fuera del repositorio. Deshabilitar jobs sin tag cuando corresponda; comprobar alcance de proyecto, protección y capacidad antes de habilitar despliegue.

Para el runner de imágenes, la configuración administrada debe permitir el servicio `docker:29.1.4-dind` y compartir sus certificados cliente con `docker:29.1.4-cli`. El pipeline fija puerto TLS **2376**, `DOCKER_TLS_VERIFY=1` y `/certs/client`; no habilita TCP2375. Referencia: [Docker-in-Docker con TLS](https://docs.gitlab.com/ci/docker/using_docker_build/#use-docker-in-docker-with-tls-enabled-in-the-docker-executor).

DinD requiere privilegios: dedicarlo a tareas de imágenes y aislar cada job, especialmente en MR/código de ramas. BuildKit rootless reduce privilegios del daemon, pero requiere configuración de syscalls/seguridad del runner propio; no se eligió sin conocer ese host. No habilitar privilegios en los runners de test/deploy. Pipelines de forks no tienen garantizado acceso al registry de este proyecto.

## Variables CI/CD

Crear las variables necesarias en GitLab; nunca copiar valores reales a este documento. Los nombres `CI_*` de la tabla son predefinidos, no secretos manuales nuevos.

| Variable | Uso / obligación | Tipo, protección y alcance |
|---|---|---|
| `CACC_CI_RUNNER_TAG`, `CACC_IMAGE_RUNNER_TAG`, `CACC_DEPLOY_RUNNER_TAG` | Opcionales: cambian contratos anteriores. | Variable normal, scope `*`. |
| `CACC_DEPLOY_ENABLED` | `true` habilita la opción manual; default `false`. | Protegida, scope `*`: se evalúa en reglas antes de resolver entorno. |
| `CACC_DEPLOY_ENVIRONMENT` | `staging` por defecto; minúsculas/letras/dígitos/guion, hasta 31 caracteres. | Variable normal, scope `*`; usar `production` en un pipeline expresamente elegido. |
| `CACC_DEPLOY_HOST`, `CACC_DEPLOY_USER` | Obligatorios para deploy; hostname/IPv4 y usuario SSH seguro. | Protegidas; scope del entorno. Sin protocolo ni espacios. |
| `CACC_DEPLOY_SSH_PORT` | Puerto SSH; default `22`. | Protegida; scope del entorno. |
| `CACC_DEPLOY_ROOT` | Directorio absoluto del usuario deploy, ej. `/srv/cacc-api/staging`. | Protegida; scope del entorno. Sin espacios, `..`, symlinks administrados por terceros ni raíz `/`. |
| `CACC_DEPLOY_ENV_FILE` | Archivo **ya existente en servidor**, ej. `/etc/cacc/staging.env`. | Protegida; scope del entorno. Contenido no se transfiere desde CI. |
| `CACC_BACKEND_PORT` | Puerto loopback; default `18080`, rango1024..65535. | Scope del entorno; elegir puertos distintos si staging/production comparten host. |
| `CACC_DEPLOY_SSH_KEY` | Clave privada SSH sin passphrase para cuenta dedicada. | GitLab **File**, protegida, scope del entorno. Masked/hidden si GitLab acepta formato; no forzar aplanando ni imprimiendo la clave. |
| `CACC_DEPLOY_KNOWN_HOSTS` | Host key verificada por un canal confiable; formato OpenSSH. | GitLab **File**, protegida, scope del entorno. Para puerto distinto22 usar entrada `[host]:puerto`. No generarla aceptando ciegamente la red del job. |
| `CACC_PUBLIC_URL` | Origen HTTPS público obligatorio para deploy/smoke. | Protegida; scope del entorno. Sin credenciales, query ni fragmento. |
| `CACC_SMOKE_URL`, `CACC_SMOKE_EXPECTED_STATUS` | Opcionales; default `CACC_PUBLIC_URL/api/Categorias` y `401`. Endpoint alternativo200 debe devolver JSON. | Scope del entorno; sin tokens en URL. |
| `CACC_SMOKE_ATTEMPTS`, `CACC_SMOKE_TIMEOUT_SECONDS`, `CACC_SMOKE_INTERVAL_SECONDS` | Defaults12,10,5; límites60,60,60; attempts/timeout mínimo1. | Variable normal; scope del entorno. |
| `CI_REGISTRY`, `CI_REGISTRY_IMAGE`, `CI_REGISTRY_USER`, `CI_REGISTRY_PASSWORD` | Obligatorios para package/scan; dependen de Container Registry operativo. | Predefinidas por GitLab; contraseña enmascarada por plataforma, nunca publicarla como artifact. |
| `CI_JOB_TOKEN` | Pull en servidor durante deploy; el token del job actual. | Predefinida/enmascarada. Solo via stdin SSH; login en directorio temporal eliminado al terminar. |

No configurar `CACC_TEST_DB*` para este pipeline: no tiene una base de integración descartable aprovisionada. La omisión se informa, no se reemplaza por resultados inventados. No usar variables para desactivar scanners; mantener sus reportes accesibles al responsable del despliegue.

## Preparar servidor y proxy antes de activar

El destino de `.ci/compose.backend.yml` es un **stack backend independiente**, llamado `cacc-api-staging` o `cacc-api-production`. No reemplaza automáticamente el servicio `backend:8080` del `docker-compose.yml` de desarrollo: el nginx de ese frontend seguirá apuntando a su contenedor anterior hasta integrar explícitamente el enrutamiento.

El administrador debe provisionar Linux con Bash, Docker/Compose, `stat`, permisos del usuario deploy para administrar ese stack, carpeta de releases y archivo de entorno regular con modo **600 o400**. Acceso a Docker equivale a control del host: usar una máquina/cuenta dedicada. Proteger firewall: SSH solo desde runner, HTTPS público en proxy, puerto backend exclusivamente **127.0.0.1** y SQL solo desde la red autorizada. Verificar backup y migraciones previamente, por procedimiento separado con cuenta autorizada; la API utiliza la cuenta SQL restringida.

El archivo de servidor contiene variables ASP.NET (`ConnectionStrings__ConexionSQL`, `Jwt__Key`, `Jwt__Issuer`, `Jwt__Audience`, `Cors__AllowedOrigins__0`, `Email__PublicBaseUrl`, SMTP si corresponde). Usar claves fuertes y URLs reales HTTPS. `Integracion__ClienteDeportivo__Clave` y las listas `ForwardedHeaders__KnownProxies/KnownNetworks` pueden provisionarse para compatibilidad futura, pero **la API base cb96c2c7 no las aplica**. Antes de actualizar la aplicación, el puerto loopback y la exclusión de orígenes no confiables son imprescindibles. No incluir modo SoloMigrar ni desvíos de seguridad.

Compose fija producción, escucha8080, `DatabaseMigrations__Enabled=false` y `DatabaseMigrations__SoloMigrar=false` incluso si el env file intentara sobrescribir esos flags. También fija `Seguridad__PermitirHttpSinTls=false` como compatibilidad futura; la API base ignora ese flag y emplea redirección HTTPS. El proxy debe terminar TLS y reemplazar `X-Forwarded-Proto` por `https`; bloquear el acceso directo no confiable al backend. No interpretar la configuración de Compose como validación de transporte dentro de esta versión de la API.

En el proxy TLS **del host** que sirve el dominio público, integrar `/api/` con el nuevo puerto. Ejemplo dentro de un `server` HTTPS con certificado válido, conservando el frontend como corresponda:

```nginx
location /api/ {
    proxy_pass http://127.0.0.1:18080;
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-For $remote_addr;
    proxy_set_header X-Forwarded-Proto $scheme;
}
```

El `proxy_pass` sin barra final conserva `/api`. Este ejemplo requiere proxy en el host; dentro de otro contenedor, `127.0.0.1` apunta a ese contenedor, por lo que se debe diseñar una red/ruta explícita antes de activar. Verificar origen confiable observado en la API, TLS y respuesta401 Bearer desde el dominio público. No exponer8080 para evitar configurar el proxy.

## Activación y operación

1. Administrador confirma URLs anunciadas, habilita Container Registry con TLS y verifica acceso desde runners y servidor. Crea runners/tags anteriores. Protege rama predeterminada y entorno; restringe quién puede ejecutar despliegues.
2. Aprovisiona servidor/proxy/env file y variables protegidas/File con scope correcto. Deja inicialmente `CACC_DEPLOY_ENABLED=false`.
3. Integra estos archivos en la rama GitLab elegida mediante el flujo normal del equipo. En Pipeline Editor/CI Lint validar includes y grafo contra la versión instalada **sin ejecutar ni guardar desde una prueba de revisión**.
4. Ejecuta CI sin despliegue: resolver todos los errores reales de build, tests, calidad y scanners. Revisar reportes, vulnerabilidades y omisionesSQL. Los artefactos vencen: si expiran antes de package, repetir pipeline; no empaquetar otra fuente.
5. Para habilitar el botón, definir flag `true` en contexto protegido y crear un pipeline nuevo `push`/`web` sobre default protegida. Elegir entorno y puerto correctos antes de iniciar. El botón manual es bloqueante, no despliega automáticamente.
6. Responsable revisa resultados y ejecuta `deploy_backend`. SSH verifica host keys, publica solo archivos de release y descarga la imagen SHA mediante credenciales temporales. Ningún token queda como configuración Docker permanente.
7. `smoke_backend` corre después. Si falla, revisar TLS, proxy, challenge Bearer, logs de contenedor y configuración. Un fallo de smoke **no hace rollback automático**; tampoco prueba que SQL esté operativo.

## Rollback manual

Conservar imágenes de SHA conocidas en el registry durante la ventana operativa. Las carpetas `$CACC_DEPLOY_ROOT/releases/<SHA>` conservan Compose/script. `current-image` registra el último `up` exitoso; `previous-image` conserva la imagen distinta anterior. Repetir el mismo SHA no borra esa referencia. Estos archivos no acreditan smoke aprobado.

Un operador autorizado, en el servidor, obtiene la imagen anterior de los registros verificados y usa el Compose de su release. Ejemplo **sin credenciales**, reemplazando el SHA y registry de ejemplo por la referencia conocida:

```bash
export BACKEND_IMAGE=registry.example.org/grupo/cacc/backend:0123456789abcdef0123456789abcdef01234567
export BACKEND_PORT=18080
export CACC_SERVER_ENV_FILE=/etc/cacc/staging.env
release=/srv/cacc-api/staging/releases/0123456789abcdef0123456789abcdef01234567
docker compose --env-file /dev/null --project-name cacc-api-staging --file "$release/compose.backend.yml" config --quiet
docker compose --env-file /dev/null --project-name cacc-api-staging --file "$release/compose.backend.yml" up -d --no-build --no-deps backend
```

Si la imagen ya no está local, un operador necesita autenticación temporal **read_registry** para hacer `pull`, usando `--password-stdin` y `DOCKER_CONFIG` temporal. El token de un job terminado no sirve como credencial persistente. Volver a verificar HTTPS/401 Bearer con `.ci/smoke.py` y registrar imagen/resultado del rollback. El rollback de imagen no revierte datos ni esquema: las migraciones se administran por separado.

## Diagnóstico y validación de esta entrega

| Señal | Interpretación / acción |
|---|---|
| Pending/stuck y no runners en Settings | Falta infraestructura; crear/asignar runner. Cambiar YAML no crea runners. |
| Hay runner pero job pending | Comparar tags, estado online, protección de rama, alcance y capacidad. |
| CI Lint inválido | Revisar YAML, includes y reglas; distinto de falta de runner. |
| `CI_REGISTRY*` faltante o push/pull falla | Confirmar Container Registry habilitado, permisos/token, DNS/URL y TLS. No usar `-k`. |
| Fallo de runtimes9/install/restore | Verificar salida HTTPS a Microsoft/NuGet, certificados y espacio; SDK10 solo no ejecuta net9. |
| Analyzer/code_quality rojo | Revisar log/reporte real; no convertirlo en `allow_failure:true`. |
| SSH host key rechazada | Verificar cambio de host por canal confiable y actualizar File protegido; nunca `StrictHostKeyChecking=no`. |
| Smoke401 sin Bearer, HTML, redirects o403 | Revisar proxy/autenticación/TLS; nginx `/healthz`200 no alcanza. |

Verificación de esta integración funcional: **23 pruebas de scripts PASS**, 8.022 s, y sintaxis Bash de los tres scripts PASS. Se usaron los bytes LF del índice Git en un directorio temporal de pruebas y un alias local `python` hacia `python3`, para reproducir el checkout Linux sin cambiar configuración global. La primera ejecución sobre el checkout Windows falló por CRLF y falta de ese alias; no fue un fallo de aplicación. La API, frontend, librerías y SQL coinciden con `7a6a827` salvo el Dockerfile CI conservado. No se ejecutaron builds ni una suite .NET nueva.

Las comprobaciones siguientes son **evidencia histórica del trabajo de CI/CD**, con su revisión y alcance; no se repitieron ni se atribuyen al nuevo código funcional:

Verificaciones locales **sin build**, con evidencia en `.ci-local-results/` (ignorada por Git):

| Verificación | Resultado |
|---|---|
| `python -m unittest discover -s .ci/tests -p 'test_*.py' -v` (TDD: RED primero, luego implementación) | **PASS:23 tests**,31.682s. Pruebas funcionales de SSH/SCP/Docker simulados, credenciales stdin/cleanup, fallos y rollback; servidor HTTPS loopback con certificado de fixture y rechazo de TLS inválido. |
| Misma suite de scripts en el checkout aislado basado en `cb96c2c7`, `python -B -m unittest discover -s .ci/tests -p 'test_*.py' -v` | **PASS:23 tests**,31.832s, después de aclarar cuatro guardas condicionales señaladas por ShellCheck; sin compilar API ni usar SSH/Docker reales. Confirma portabilidad de los archivos CI copiados a la base GitLab, no la compilación ni la suite .NET de esa base. |
| `shellcheck .ci/package.sh .ci/deploy.sh .ci/deploy-remote.sh`, versión oficial portable0.11.0 con digest verificado | **PASS:exit0**, configuración predeterminada, tres scripts y sin suppressions. Se sustituyeron cuatro expresiones `A && B || fail` por condicionales explícitos equivalentes; evidencia `.ci-local-results/shellcheck-integration-final.txt`. |
| Suite .NET existente de **FramD**, `dotnet vstest ApiGestion.Tests/bin/Debug/net9.0/ApiGestion.Tests.dll --logger:trx;LogFileName=existing-debug.trx` (ruta de resultados `.ci-local-results`) | PASS: **820 passed /0 failed /173 skipped;993 total**. 162 omitidas por `CACC_TEST_DB`,11 por `CACC_TEST_DB_DESCARTABLE`. Binario previo del **4/11/2026 20:27:29** local, de otra revisión de aplicación: **no valida la API base cb96c2c7 ni su suite actual**, y no representa compilación de cambios nuevos. |
| `for script in .ci/package.sh .ci/deploy.sh .ci/deploy-remote.sh; do bash -n "$script"; done` | **PASS**: tres scripts, comprobados individualmente. |
| `docker-compose --env-file .ci-local-results/compose-fixture.env --file .ci/compose.backend.yml config --quiet`, con imagen/puerto/envfile ficticios | **PASS**, Compose5.6.1, sin daemon ni contenedores. Se usó ejecutable oficial directo porque `docker --config` con carpeta vacía no descubrió plugin; lectura de configuraciónDocker usuario advierte acceso denegado, sin leer ni imprimir credenciales. |
| CI Lint en GitLab19.5.3-ee, includes y simulación push default `dockerizacion` | **PASS**: sintaxis correcta y simulación exitosa de8 jobs (build/test/scripts/calidad/package y3 scanners). Deploy/smoke ausentes con flagfalse y también con flagtrue sin contexto protegido. Borrador efímero con flagtrue + proteccióntrue + URL de ejemplo: **10 jobs**, deploy manual y smoke posterior. No acredita que la rama actual esté protegida. Captura `.ci-local-results/gitlab-ci-lint-protected.png`. Sin guardar/commit ni ejecutar pipeline real. |
| Override de `DatabaseMigrations__SoloMigrar=true` en envfile ficticio, validado mediante Compose configJSON | **PASS** tras observar RED inicial: la configuración efectiva fija **false**, igual que Enabled. No se abrió SQL ni se ejecutó API. |
| Build/publish/package reales, baseline analyzers, scanners, pipeline y deploy/smoke remoto | **NO EJECUTADO**. Prohibición de build local y falta de infraestructura/secretos habilitados. |

La prueba inicial del harness, antes de imponer verificación de ejecutables fake, intentó resolver un hostname de ejemplo y falló DNS; no autenticó ni desplegó. Las pruebas finales comprueban rutas de fakes antes de ejecutar y usan un dominio reservado `.invalid`. Ningún resultado local sustituye el primer pipeline real.

## Dictamen

**CÓDIGO FUNCIONAL Y DOCUMENTACIÓN INTEGRADOS.** La aplicación actual y el CI/CD están unidos en el commit `53aaae4`, con historial conservado. El commit de documentación acompaña esa versión y la publicación utiliza `ci.skip`. Para activar la entrega faltan registrar runners, confirmar Container Registry, cargar secretos de despliegue y preparar servidor/proxy. La publicación usa un push normal a `dockerizacion`, sin reescribir su historial; se verifica la revisión remota después del push. El primer pipeline real deberá confirmar compilación, pruebas Linux, baseline de calidad, scanners y despliegue. No se declara un despliegue completado ni un build validado.
