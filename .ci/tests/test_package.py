import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
BASH = shutil.which("bash") if os.name != "nt" else r"C:\Program Files\Git\bin\bash.exe"


class PackageTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.folder = Path(self.temp.name)
        (self.folder / "bin").mkdir()
        (self.folder / "artifacts/publish").mkdir(parents=True)
        (self.folder / "artifacts/publish/ApiGestion.dll").write_bytes(b"fake-published-dll")
        fake = self.folder / "bin/docker"
        fake.write_text('''#!/usr/bin/env bash
set -euo pipefail
printf '%s\\n' "$*" >> "$FAKE_LOG"
printf '%s\\n' "$DOCKER_CONFIG" > "$FAKE_CONFIG_PATH"
case "$1" in
  login) IFS= read -r credential; [[ "$credential" == "$EXPECTED_FAKE_TOKEN" ]] ;;
  push) [[ "${FAKE_FAIL_PUSH:-0}" != 1 ]] ;;
esac
''', encoding="utf-8", newline="\n")
        fake.chmod(0o755)
        self.env = os.environ.copy()
        # Git Bash resolves this path before commands; avoid Windows PATH conversion pitfalls.
        self.env.update(FAKE_BIN=str(self.folder / "bin"), FAKE_LOG=str(self.folder / "docker.log"),
                        FAKE_CONFIG_PATH=str(self.folder / "config-path"), CI_REGISTRY="registry.example.test:5050",
                        CI_REGISTRY_IMAGE="registry.example.test:5050/group/cacc", CI_REGISTRY_USER="gitlab-ci-token",
                        CI_REGISTRY_PASSWORD="fake-secret-token", EXPECTED_FAKE_TOKEN="fake-secret-token",
                        CI_COMMIT_SHA="a" * 40)

    def tearDown(self):
        self.temp.cleanup()

    def run_package(self):
        script = ROOT / ".ci/package.sh"
        command = '''fake_bin=$(cygpath -u "$FAKE_BIN" 2>/dev/null || printf %s "$FAKE_BIN")
export PATH="$fake_bin:$PATH"
[[ "$(command -v docker)" == "$fake_bin/docker" ]] || exit 97
bash "$1"'''
        return subprocess.run([BASH, "-c", command, "package-test", script.as_posix()],
                              cwd=self.folder, env=self.env, capture_output=True, text=True, timeout=15)

    def assert_auth_removed(self):
        auth_path = (self.folder / "config-path").read_text().strip()
        check = subprocess.run([BASH, "-c", 'test ! -d "$1"', "--", auth_path],
                               env=self.env, capture_output=True)
        self.assertEqual(check.returncode, 0)

    def test_registry_and_sha_preflight_prevents_docker_calls(self):
        for key, value in [("CI_REGISTRY", ""), ("CI_REGISTRY_IMAGE", ""),
                           ("CI_REGISTRY_PASSWORD", ""), ("CI_COMMIT_SHA", "latest"),
                           ("CI_REGISTRY_IMAGE", "other.registry/group/cacc")]:
            with self.subTest(key=key, value=value):
                saved = self.env[key]
                self.env[key] = value
                result = self.run_package()
                self.assertNotEqual(result.returncode, 0)
                self.assertFalse((self.folder / "docker.log").exists())
                self.assertNotIn("fake-secret-token", result.stdout + result.stderr)
                self.env[key] = saved

    def test_packages_exact_published_artifact_and_cleans_auth(self):
        result = self.run_package()
        self.assertEqual(result.returncode, 0, result.stderr)
        calls = (self.folder / "docker.log").read_text()
        expected = "registry.example.test:5050/group/cacc/backend:" + "a" * 40
        self.assertIn("login registry.example.test:5050 --username gitlab-ci-token --password-stdin", calls)
        self.assertIn("build --pull --target ci-runtime --file ApiGestion/Dockerfile --tag " + expected + " .", calls)
        self.assertIn("push " + expected, calls)
        self.assertNotIn("fake-secret-token", calls + result.stdout + result.stderr)
        self.assert_auth_removed()

    def test_publish_failure_fails_job_and_cleans_auth(self):
        self.env["FAKE_FAIL_PUSH"] = "1"
        result = self.run_package()
        self.assertNotEqual(result.returncode, 0)
        self.assertTrue((self.folder / "docker.log").exists())
        self.assert_auth_removed()


if __name__ == "__main__":
    unittest.main()
