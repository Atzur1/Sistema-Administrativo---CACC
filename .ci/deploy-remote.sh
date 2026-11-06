#!/usr/bin/env bash
set +x
set -euo pipefail

fail() { printf 'Remote deployment rejected or failed.\n' >&2; exit 1; }
safe_path() {
  [[ "$1" =~ ^/[a-zA-Z0-9_./-]+$ && "$1" != / && "$1" != */ && "$1" != *//* && ! "$1" =~ (^|/)\.\.?(/|$) ]]
}
[[ $# == 7 ]] || fail
release=$1
server_env=$2
registry=$3
registry_user=$4
image=$5
backend_port=$6
environment=$7
if ! safe_path "$release" || ! safe_path "$server_env"; then fail; fi
[[ "$release" =~ /releases/([a-f0-9]{40})$ ]] || fail
sha=${BASH_REMATCH[1]}
[[ "$registry" =~ ^[a-zA-Z0-9][a-zA-Z0-9.-]*(:[0-9]{1,5})?$ ]] || fail
[[ "$registry_user" =~ ^[a-zA-Z0-9_][a-zA-Z0-9_.@+-]*$ ]] || fail
[[ "$image" == "$registry/"* && "$image" == */backend:"$sha" && "$image" =~ ^[a-zA-Z0-9][a-zA-Z0-9._:/-]*$ ]] || fail
if ! [[ "$backend_port" =~ ^[0-9]{1,5}$ ]] || ! ((10#$backend_port >= 1024 && 10#$backend_port <= 65535)); then fail; fi
[[ "$environment" =~ ^[a-z][a-z0-9-]{0,30}$ ]] || fail
[[ -f "$server_env" && ! -L "$server_env" && -f "$release/compose.backend.yml" ]] || fail
mode=$(stat -c '%a' -- "$server_env")
[[ "$mode" == 400 || "$mode" == 600 ]] || fail
IFS= read -r token || fail
[[ -n "$token" ]] || fail
umask 077
docker_config=$(mktemp -d)
trap 'rm -rf -- "$docker_config"' EXIT
chmod 700 "$docker_config"
export DOCKER_CONFIG="$docker_config"
printf '%s\n' "$token" | docker login "$registry" --username "$registry_user" --password-stdin > /dev/null 2>&1 || fail
unset token
export BACKEND_IMAGE="$image" BACKEND_PORT="$backend_port" CACC_SERVER_ENV_FILE="$server_env"
compose=(docker compose --env-file /dev/null --project-name "cacc-api-$environment" --file "$release/compose.backend.yml")
"${compose[@]}" config --quiet
"${compose[@]}" pull backend
"${compose[@]}" up -d --no-build --no-deps backend
deployment_root=${release%/releases/*}
if [[ -f "$deployment_root/current-image" ]]; then
  IFS= read -r current_image < "$deployment_root/current-image" || fail
  if [[ "$current_image" != "$image" ]]; then
    cp -- "$deployment_root/current-image" "$deployment_root/previous-image"
  fi
fi
printf '%s\n' "$image" > "$deployment_root/current-image"
