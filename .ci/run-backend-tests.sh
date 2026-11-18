#!/bin/sh
# Runs the .NET test suite inside Docker (.ci/tests.Dockerfile), so the shared runner only needs
# the docker CLI. Results are exported even when tests fail; only this job's image is removed.
set -eu

: "${CI_PROJECT_PATH_SLUG:?falta CI_PROJECT_PATH_SLUG}"
: "${CI_PIPELINE_ID:?falta CI_PIPELINE_ID}"
tag="$CI_PROJECT_PATH_SLUG-backend-tests:$CI_PIPELINE_ID"
container=""

cleanup() {
  if [ -n "$container" ]; then docker rm "$container" > /dev/null 2>&1 || true; fi
  docker image rm "$tag" > /dev/null 2>&1 || true
}
trap cleanup EXIT

docker build --file .ci/tests.Dockerfile --target backend-test-results --tag "$tag" .
container=$(docker create "$tag")
rm -rf artifacts/test-results
mkdir -p artifacts/test-results
docker cp "$container:/results" artifacts/test-results

results=artifacts/test-results/results
[ -f "$results/exit-code" ] || { echo 'No se obtuvo el codigo de salida de dotnet test.' >&2; exit 1; }
status=$(cat "$results/exit-code")
[ -f "$results/backend.junit.xml" ] || echo 'Aviso: no se genero el reporte JUnit.' >&2
echo "SQL integration tests are deliberately skipped: CACC_TEST_DB is not provided in CI."
echo "dotnet test exit code: $status"
[ "$status" = 0 ]
