#!/bin/sh
# Read-only diagnostic of the shared runner host: which ports are busy, whether a proxy/TLS
# answers on 80/443, and optional TCP reachability of a SQL Server. It never starts, stops or
# removes anything, and prints only port numbers (no names of other teams' containers).
set -u

section() { printf '\n== %s ==\n' "$1"; }

section 'Host'
uname -sr 2>/dev/null || true
docker version --format '{{.Server.Version}}' 2>/dev/null | sed 's/^/docker /' || true
docker compose version --short 2>/dev/null | sed 's/^/compose /' || true

section 'Puertos TCP en escucha (host)'
listening=$(ss -ltnH 2>/dev/null || netstat -ltn 2>/dev/null || true)
printf '%s\n' "$listening" | awk '{for (i = 1; i <= NF; i++) if ($i ~ /:[0-9]+$/) {print $i; break}}' | sort -u

section 'Puertos publicados por contenedores'
published=$(docker ps --format '{{.Ports}}' 2>/dev/null || true)
printf '%s\n' "$published" | tr ',' '\n' | grep -- '->' | sed 's/^ *//' | sort -u

section 'Proxy / TLS local'
for url in http://127.0.0.1/ https://127.0.0.1/; do
  printf '%s\n' "$url"
  curl -sk -m 5 -o /dev/null -D - "$url" 2>/dev/null | grep -i -E '^(HTTP/|server:|location:)' || echo '  sin respuesta'
done
curl -skv -m 5 -o /dev/null https://127.0.0.1/ 2>&1 | grep -i -E '(subject:|issuer:|expire date:)' || true

if [ -n "${CACC_DIAG_SQL_HOST:-}" ]; then
  section 'SQL Server'
  sql_port=${CACC_DIAG_SQL_PORT:-1433}
  if timeout 5 bash -c ": < /dev/tcp/$CACC_DIAG_SQL_HOST/$sql_port" 2>/dev/null; then
    echo "TCP $CACC_DIAG_SQL_HOST:$sql_port alcanzable"
  else
    echo "TCP $CACC_DIAG_SQL_HOST:$sql_port NO alcanzable"
  fi
fi

section 'Puertos candidatos'
from=${CACC_DIAG_PORT_FROM:-18080}
to=${CACC_DIAG_PORT_TO:-18099}
busy=$(printf '%s\n%s\n' "$listening" "$published" | grep -o ':[0-9][0-9]*' | tr -d ':' | sort -un)
free=''
port=$from
while [ "$port" -le "$to" ]; do
  printf '%s\n' "$busy" | grep -qx "$port" || free="$free $port"
  port=$((port + 1))
done
echo "Puertos libres sugeridos:$free"
echo 'La asignacion final la confirma DevOps.'
