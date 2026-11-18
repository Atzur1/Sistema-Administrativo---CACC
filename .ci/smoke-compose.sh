#!/bin/sh
# Post-deploy smoke from inside the frontend container: nginx answers /healthz and proxies /api/
# to a live API that demands a Bearer token (401). Proves routing + API start, not SQL health.
set -eu

: "${CI_PROJECT_PATH_SLUG:?falta CI_PROJECT_PATH_SLUG}"
attempts=${CACC_SMOKE_ATTEMPTS:-12}
interval=${CACC_SMOKE_INTERVAL_SECONDS:-5}
case "$attempts$interval" in *[!0-9]*) echo 'Parametros de smoke invalidos.' >&2; exit 1 ;; esac

probe() {
  docker compose -p "$CI_PROJECT_PATH_SLUG" exec -T frontend wget -S -O /dev/null -T 10 "http://127.0.0.1$1" 2>&1 || true
}

i=1
while [ "$i" -le "$attempts" ]; do
  health=$(probe /healthz)
  api=$(probe /api/Categorias)
  if printf '%s\n' "$health" | grep -q 'HTTP/1\.[01] 200' \
     && printf '%s\n' "$api" | grep -q 'HTTP/1\.[01] 401' \
     && printf '%s\n' "$api" | grep -qi 'WWW-Authenticate: *Bearer'; then
    echo "Smoke OK: /healthz 200 y /api/Categorias 401 Bearer (intento $i)."
    exit 0
  fi
  last_status=$(printf '%s\n' "$api" | grep -o 'HTTP/1\.[01] [0-9]*' | tail -n 1 || true)
  echo "Intento $i/$attempts: API respondio '${last_status:-sin respuesta}'."
  i=$((i + 1))
  [ "$i" -le "$attempts" ] && sleep "$interval"
done
echo 'Smoke fallido: revisar logs con docker compose -p <proyecto> logs backend.' >&2
exit 1
