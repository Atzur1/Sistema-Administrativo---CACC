#!/usr/bin/env bash
set +x
set -euo pipefail

fail() { printf 'Deployment configuration rejected.\n' >&2; exit 1; }
safe_path() {
  [[ "$1" =~ ^/[a-zA-Z0-9_./-]+$ && "$1" != / && "$1" != */ && "$1" != *//* && ! "$1" =~ (^|/)\.\.?(/|$) ]]
}
port() { [[ "$1" =~ ^[0-9]{1,5}$ ]] && (( 10#$1 >= $2 && 10#$1 <= 65535 )); }

[[ ${CACC_DEPLOY_ENABLED:-} == true && ${CI_COMMIT_REF_PROTECTED:-} == true ]] || fail
[[ -n ${CI_DEFAULT_BRANCH:-} && ${CI_COMMIT_BRANCH:-} == "$CI_DEFAULT_BRANCH" && -z ${CI_COMMIT_TAG:-} ]] || fail
[[ ${CI_PIPELINE_SOURCE:-} == push || ${CI_PIPELINE_SOURCE:-} == web ]] || fail
environment=${CACC_DEPLOY_ENVIRONMENT:-staging}
ssh_port=${CACC_DEPLOY_SSH_PORT:-22}
backend_port=${CACC_BACKEND_PORT:-18080}
[[ "$environment" =~ ^[a-z][a-z0-9-]{0,30}$ ]] || fail
[[ ${CACC_DEPLOY_HOST:-} =~ ^[a-zA-Z0-9]([a-zA-Z0-9-]*[a-zA-Z0-9])?(\.[a-zA-Z0-9]([a-zA-Z0-9-]*[a-zA-Z0-9])?)*$ ]] || fail
[[ ${CACC_DEPLOY_USER:-} =~ ^[a-z_][a-z0-9_-]{0,31}$ ]] || fail
if ! port "$ssh_port" 1 || ! port "$backend_port" 1024; then fail; fi
if ! safe_path "${CACC_DEPLOY_ROOT:-}" || ! safe_path "${CACC_DEPLOY_ENV_FILE:-}"; then fail; fi
[[ ${CI_COMMIT_SHA:-} =~ ^[a-f0-9]{40}$ ]] || fail
[[ ${CI_REGISTRY:-} =~ ^[a-zA-Z0-9][a-zA-Z0-9.-]*(:[0-9]{1,5})?$ ]] || fail
[[ ${CI_REGISTRY_IMAGE:-} == "$CI_REGISTRY/"* && ${CI_REGISTRY_IMAGE:-} =~ ^[a-zA-Z0-9][a-zA-Z0-9._:/-]*$ ]] || fail
[[ ${CI_REGISTRY_USER:-} =~ ^[a-zA-Z0-9_][a-zA-Z0-9_.@+-]*$ ]] || fail
[[ -n ${CI_JOB_TOKEN:-} && "$CI_JOB_TOKEN" != *$'\n'* && "$CI_JOB_TOKEN" != *$'\r'* ]] || fail
[[ -f ${CACC_DEPLOY_SSH_KEY:-} && -s ${CACC_DEPLOY_SSH_KEY:-} && -f ${CACC_DEPLOY_KNOWN_HOSTS:-} && -s ${CACC_DEPLOY_KNOWN_HOSTS:-} ]] || fail

script_dir=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
[[ -f "$script_dir/compose.backend.yml" && -f "$script_dir/deploy-remote.sh" ]] || fail
umask 077
credentials=$(mktemp -d)
trap 'rm -rf -- "$credentials"' EXIT
cp -- "$CACC_DEPLOY_SSH_KEY" "$credentials/key"
cp -- "$CACC_DEPLOY_KNOWN_HOSTS" "$credentials/known_hosts"
chmod 600 "$credentials/key" "$credentials/known_hosts"
options=(-o BatchMode=yes -o StrictHostKeyChecking=yes -o "UserKnownHostsFile=$credentials/known_hosts" -o IdentitiesOnly=yes -o ConnectTimeout=15 -o ServerAliveInterval=15 -o ServerAliveCountMax=2 -o LogLevel=ERROR -i "$credentials/key")
destination="$CACC_DEPLOY_USER@$CACC_DEPLOY_HOST"
release="$CACC_DEPLOY_ROOT/releases/$CI_COMMIT_SHA"
image="$CI_REGISTRY_IMAGE/backend:$CI_COMMIT_SHA"
ssh "${options[@]}" -p "$ssh_port" "$destination" "umask 077; mkdir -p -- '$release'" < /dev/null
scp "${options[@]}" -P "$ssh_port" -- "$script_dir/compose.backend.yml" "$script_dir/deploy-remote.sh" "$destination:$release/"
printf '%s\n' "$CI_JOB_TOKEN" | ssh "${options[@]}" -p "$ssh_port" "$destination" "bash '$release/deploy-remote.sh' '$release' '$CACC_DEPLOY_ENV_FILE' '$CI_REGISTRY' '$CI_REGISTRY_USER' '$image' '$backend_port' '$environment'"
