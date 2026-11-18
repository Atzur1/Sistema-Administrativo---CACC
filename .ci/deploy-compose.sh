#!/bin/sh
# Deploys this project with Docker Compose on the institute's shared runner ("Estudiantes").
# Secrets come from protected GitLab CI/CD variables; they are validated without being printed.
# Only this Compose project is touched: never run global Docker cleanup on the shared host.
set -eu

fail() { printf 'Deploy rechazado: %s\n' "$1" >&2; exit 1; }
require() {
  eval "value=\${$1:-}"
  [ -n "$value" ] || fail "falta la variable $1"
}
min_length() {
  eval "value=\${$1:-}"
  [ "${#value}" -ge "$2" ] || fail "$1 debe tener al menos $2 caracteres"
}
absolute_http_url() {
  eval "value=\${$1:-}"
  case "$value" in
    http://?*|https://?*) ;;
    *) fail "$1 debe ser una URL http(s) absoluta" ;;
  esac
  case "$value" in *[[:space:]]*) fail "$1 no puede contener espacios" ;; esac
}

for name in CI_PROJECT_PATH_SLUG SQL_CONNECTION_STRING JWT_KEY INTEGRACION_CLAVE_DEPORTIVO \
            PUBLIC_URL DEPORTIVO_URL FRONTEND_PORT; do
  require "$name"
done

case "$CI_PROJECT_PATH_SLUG" in
  *[!a-z0-9-]*) fail "CI_PROJECT_PATH_SLUG tiene caracteres no permitidos" ;;
esac
case "$FRONTEND_PORT" in
  ''|*[!0-9]*) fail "FRONTEND_PORT debe ser numerico (puerto coordinado con DevOps)" ;;
esac
[ "$FRONTEND_PORT" -ge 1024 ] && [ "$FRONTEND_PORT" -le 65535 ] || fail "FRONTEND_PORT fuera de 1024..65535"

FRONTEND_BIND=${FRONTEND_BIND:-127.0.0.1}
printf '%s\n' "$FRONTEND_BIND" | grep -Eq '^([0-9]{1,3}\.){3}[0-9]{1,3}$' || fail "FRONTEND_BIND debe ser una IPv4"

PUBLIC_SCHEME=${PUBLIC_SCHEME:-https}
case "$PUBLIC_SCHEME" in http|https) ;; *) fail "PUBLIC_SCHEME debe ser http o https" ;; esac

min_length JWT_KEY 32
min_length INTEGRACION_CLAVE_DEPORTIVO 32
absolute_http_url PUBLIC_URL
absolute_http_url DEPORTIVO_URL

# Namespaced, stable tags: avoid collisions with other teams on the shared host.
BACKEND_IMAGE="$CI_PROJECT_PATH_SLUG-backend:desarrollo"
FRONTEND_IMAGE="$CI_PROJECT_PATH_SLUG-frontend:desarrollo"
export FRONTEND_BIND PUBLIC_SCHEME BACKEND_IMAGE FRONTEND_IMAGE
printf 'Proyecto Compose: %s\n' "$CI_PROJECT_PATH_SLUG"
printf 'BACKEND_IMAGE=%s\nFRONTEND_IMAGE=%s\n' "$BACKEND_IMAGE" "$FRONTEND_IMAGE"
printf 'Frontend publicado en %s:%s\n' "$FRONTEND_BIND" "$FRONTEND_PORT"

# config --quiet validates interpolation without printing the resolved secrets.
docker compose -p "$CI_PROJECT_PATH_SLUG" config --quiet
docker compose -p "$CI_PROJECT_PATH_SLUG" up -d --build --remove-orphans
docker compose -p "$CI_PROJECT_PATH_SLUG" ps
