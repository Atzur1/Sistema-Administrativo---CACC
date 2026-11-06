#!/usr/bin/env bash
# CI only: package the already tested publish artifact. Never compiles application code.
set +x
set -euo pipefail

fail() { printf 'Package: %s\n' "$1" >&2; exit 1; }
for name in CI_REGISTRY CI_REGISTRY_IMAGE CI_REGISTRY_USER CI_REGISTRY_PASSWORD CI_COMMIT_SHA; do
  [[ -n "${!name:-}" ]] || fail "$name obligatorio; verificá que Container Registry esté habilitado y disponible por TLS."
done
[[ "$CI_REGISTRY" =~ ^[A-Za-z0-9][A-Za-z0-9.-]*(:[0-9]{1,5})?$ ]] || fail 'CI_REGISTRY inválido.'
[[ "$CI_REGISTRY_IMAGE" =~ ^[A-Za-z0-9._:/-]+$ && "$CI_REGISTRY_IMAGE" == "$CI_REGISTRY/"* ]] || fail 'CI_REGISTRY_IMAGE no corresponde al registry.'
[[ "$CI_COMMIT_SHA" =~ ^[0-9a-f]{40}$ ]] || fail 'Se requiere el SHA completo del commit.'
[[ -s artifacts/publish/ApiGestion.dll ]] || fail 'Falta artifacts/publish/ApiGestion.dll del job build.'

temp_root=${TMPDIR:-/tmp}
[[ "$temp_root" == /* && "$temp_root" != *'/../'* ]] || fail 'Directorio temporal inválido.'
auth_dir=$(mktemp -d "$temp_root/cacc-registry.XXXXXXXX")
cleanup() {
  if [[ "$auth_dir" == "$temp_root"/cacc-registry.* && -d "$auth_dir" ]]; then
    rm -rf -- "$auth_dir"
  fi
}
trap cleanup EXIT
chmod 700 "$auth_dir"
export DOCKER_CONFIG=$auth_dir
export DOCKER_BUILDKIT=1
image="$CI_REGISTRY_IMAGE/backend:$CI_COMMIT_SHA"
printf '%s\n' "$CI_REGISTRY_PASSWORD" | docker login "$CI_REGISTRY" --username "$CI_REGISTRY_USER" --password-stdin >/dev/null
docker build --pull --target ci-runtime --file ApiGestion/Dockerfile --tag "$image" .
docker push "$image"
printf 'Package: imagen del SHA publicada.\n'
