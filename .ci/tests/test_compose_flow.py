"""Functional tests for the shared "Estudiantes" runner scripts.

A fake `docker` executable records every call, so no daemon, image or network is used.
Scripts are POSIX sh: the runner host or docker CLI image may not provide bash.
"""
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
SH = shutil.which("sh") if os.name != "nt" else r"C:\Program Files\Git\bin\sh.exe"

FAKE_DOCKER = r'''#!/bin/sh
printf '%s\n' "$*" >> "$FAKE_LOG"
case "$*" in
  *" config --quiet"*) exit "${FAKE_CONFIG_EXIT:-0}" ;;
  *" up "*) exit "${FAKE_UP_EXIT:-0}" ;;
  *"wget"*"/healthz"*)
    printf '  HTTP/1.1 %s X\n' "${FAKE_HEALTH_STATUS:-200}" >&2
    [ "${FAKE_HEALTH_STATUS:-200}" = 200 ] ;;
  *"wget"*"/api/"*)
    n=$(cat "$FAKE_COUNTER" 2>/dev/null || echo 0); n=$((n + 1)); echo "$n" > "$FAKE_COUNTER"
    if [ "$n" -le "${FAKE_API_FAILURES:-0}" ]; then echo 'wget: can not connect' >&2; exit 1; fi
    printf '  HTTP/1.1 %s X\n' "${FAKE_API_STATUS:-401}" >&2
    if [ -n "${FAKE_API_CHALLENGE-Bearer}" ]; then printf '  WWW-Authenticate: %s\n' "${FAKE_API_CHALLENGE-Bearer}" >&2; fi
    exit 1 ;;
  build*) exit "${FAKE_BUILD_EXIT:-0}" ;;
  create*) echo fake-container-id ;;
  cp*)
    for last; do :; done
    mkdir -p "$last/results"
    if [ -n "${FAKE_TEST_EXIT-0}" ]; then echo "${FAKE_TEST_EXIT-0}" > "$last/results/exit-code"; fi
    echo '<testsuites/>' > "$last/results/backend.junit.xml" ;;
esac
exit 0
'''


class ScriptHarness(unittest.TestCase):
    script = ""

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.folder = Path(self.temp.name)
        (self.folder / "bin").mkdir()
        fake = self.folder / "bin/docker"
        fake.write_text(FAKE_DOCKER, encoding="utf-8", newline="\n")
        fake.chmod(0o755)
        self.log = self.folder / "docker.log"
        self.env = {k: v for k, v in os.environ.items()
                    if k not in {"SQL_CONNECTION_STRING", "JWT_KEY", "INTEGRACION_CLAVE_DEPORTIVO",
                                 "PUBLIC_URL", "DEPORTIVO_URL", "FRONTEND_PORT", "FRONTEND_BIND",
                                 "PUBLIC_SCHEME", "BACKEND_IMAGE", "FRONTEND_IMAGE"}}
        self.env.update(FAKE_BIN=str(self.folder / "bin"), FAKE_LOG=str(self.log),
                        FAKE_COUNTER=str(self.folder / "counter"),
                        CI_PROJECT_PATH_SLUG="fdiaz-cacc-unificacion", CI_PIPELINE_ID="4242",
                        CI_COMMIT_SHORT_SHA="abc12345")

    def tearDown(self):
        self.temp.cleanup()

    def run_script(self):
        command = '''fake_bin=$(cygpath -u "$FAKE_BIN" 2>/dev/null || printf %s "$FAKE_BIN")
PATH="$fake_bin:$PATH"; export PATH
[ "$(command -v docker)" = "$fake_bin/docker" ] || exit 97
sh "$1"'''
        return subprocess.run([SH, "-c", command, "harness", (ROOT / self.script).as_posix()],
                              cwd=self.folder, env=self.env, capture_output=True, text=True, timeout=30)

    def calls(self):
        return self.log.read_text() if self.log.exists() else ""


class DeployComposeTests(ScriptHarness):
    script = ".ci/deploy-compose.sh"
    secrets = {"SQL_CONNECTION_STRING": "Server=sql.invalid;Password=fake-sql-secret",
               "JWT_KEY": "fake-jwt-secret-0123456789abcdefghijkl",
               "INTEGRACION_CLAVE_DEPORTIVO": "fake-integration-secret-0123456789abcd"}

    def setUp(self):
        super().setUp()
        self.env.update(self.secrets)
        self.env.update(PUBLIC_URL="https://cacc.example.invalid", DEPORTIVO_URL="https://deportivo.example.invalid",
                        FRONTEND_PORT="18080")

    def assert_no_secret(self, result):
        for value in self.secrets.values():
            self.assertNotIn(value, result.stdout + result.stderr + self.calls())

    def test_missing_required_values_fail_before_docker(self):
        for key in ["SQL_CONNECTION_STRING", "JWT_KEY", "INTEGRACION_CLAVE_DEPORTIVO", "PUBLIC_URL",
                    "DEPORTIVO_URL", "FRONTEND_PORT", "CI_PROJECT_PATH_SLUG"]:
            with self.subTest(key=key):
                saved = self.env.pop(key)
                result = self.run_script()
                self.env[key] = saved
                self.assertNotEqual(result.returncode, 0)
                self.assertIn(key, result.stderr)
                self.assertEqual(self.calls(), "")
                self.assert_no_secret(result)

    def test_invalid_values_fail_before_docker(self):
        for key, value in [("FRONTEND_PORT", "abc"), ("FRONTEND_PORT", "80"), ("FRONTEND_PORT", "70000"),
                           ("FRONTEND_BIND", "0.0.0.0; rm"), ("JWT_KEY", "short"),
                           ("INTEGRACION_CLAVE_DEPORTIVO", "short"), ("PUBLIC_URL", "ftp://x"),
                           ("PUBLIC_SCHEME", "gopher"), ("CI_PROJECT_PATH_SLUG", "Bad Slug")]:
            with self.subTest(key=key, value=value):
                saved = self.env.get(key)
                self.env[key] = value
                result = self.run_script()
                if saved is None:
                    del self.env[key]
                else:
                    self.env[key] = saved
                self.assertNotEqual(result.returncode, 0)
                self.assertEqual(self.calls(), "")
                self.assert_no_secret(result)

    def test_deploys_only_this_project_with_namespaced_images(self):
        result = self.run_script()
        self.assertEqual(result.returncode, 0, result.stderr)
        calls = self.calls()
        project = "compose -p fdiaz-cacc-unificacion"
        self.assertIn(project + " config --quiet", calls)
        self.assertIn(project + " up -d --build --remove-orphans", calls)
        self.assertIn(project + " ps", calls)
        self.assertNotIn("prune", calls)
        self.assertNotIn("system", calls)
        self.assertIn("BACKEND_IMAGE=fdiaz-cacc-unificacion-backend:desarrollo", result.stdout)
        self.assertIn("FRONTEND_IMAGE=fdiaz-cacc-unificacion-frontend:desarrollo", result.stdout)
        self.assert_no_secret(result)

    def test_compose_failures_fail_the_job(self):
        for key in ["FAKE_CONFIG_EXIT", "FAKE_UP_EXIT"]:
            with self.subTest(key=key):
                self.env[key] = "1"
                result = self.run_script()
                del self.env[key]
                self.assertNotEqual(result.returncode, 0)
                self.assert_no_secret(result)


class BackendTestsScriptTests(ScriptHarness):
    script = ".ci/run-backend-tests.sh"

    def test_passing_tests_export_results_and_clean_own_image(self):
        result = self.run_script()
        self.assertEqual(result.returncode, 0, result.stderr)
        calls = self.calls()
        tag = "fdiaz-cacc-unificacion-backend-tests:4242"
        self.assertIn("build --file .ci/tests.Dockerfile --target backend-test-results --tag " + tag + " .", calls)
        self.assertIn("create " + tag, calls)
        self.assertIn("rm fake-container-id", calls)
        self.assertIn("image rm " + tag, calls)
        self.assertNotIn("prune", calls)
        self.assertTrue((self.folder / "artifacts/test-results/results/backend.junit.xml").exists())

    def test_failing_tests_keep_results_and_fail_job(self):
        self.env["FAKE_TEST_EXIT"] = "1"
        result = self.run_script()
        self.assertNotEqual(result.returncode, 0)
        self.assertTrue((self.folder / "artifacts/test-results/results/backend.junit.xml").exists())
        self.assertIn("image rm", self.calls())

    def test_missing_exit_code_fails_job(self):
        self.env["FAKE_TEST_EXIT"] = ""
        result = self.run_script()
        self.assertNotEqual(result.returncode, 0)

    def test_build_failure_fails_without_creating_container(self):
        self.env["FAKE_BUILD_EXIT"] = "1"
        result = self.run_script()
        self.assertNotEqual(result.returncode, 0)
        self.assertNotIn("create", self.calls())


class SmokeComposeTests(ScriptHarness):
    script = ".ci/smoke-compose.sh"

    def setUp(self):
        super().setUp()
        self.env.update(CACC_SMOKE_ATTEMPTS="3", CACC_SMOKE_INTERVAL_SECONDS="0")

    def test_accepts_frontend_health_and_api_bearer_challenge(self):
        result = self.run_script()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("compose -p fdiaz-cacc-unificacion exec -T frontend wget", self.calls())

    def test_retries_until_api_answers(self):
        self.env["FAKE_API_FAILURES"] = "2"
        result = self.run_script()
        self.assertEqual(result.returncode, 0, result.stderr)

    def test_gives_up_after_attempts(self):
        self.env["FAKE_API_FAILURES"] = "5"
        result = self.run_script()
        self.assertNotEqual(result.returncode, 0)

    def test_rejects_wrong_answers(self):
        for key, value in [("FAKE_API_STATUS", "200"), ("FAKE_API_STATUS", "403"), ("FAKE_API_STATUS", "502"),
                           ("FAKE_API_CHALLENGE", ""), ("FAKE_HEALTH_STATUS", "502")]:
            with self.subTest(key=key, value=value):
                self.env[key] = value
                (self.folder / "counter").unlink(missing_ok=True)
                result = self.run_script()
                del self.env[key]
                self.assertNotEqual(result.returncode, 0)


if __name__ == "__main__":
    unittest.main()
