"""The host diagnostic must be read-only and reveal only ports, never other teams' container names."""
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
SH = shutil.which("sh") if os.name != "nt" else r"C:\Program Files\Git\bin\sh.exe"

FAKES = {
    "docker": r'''#!/bin/sh
printf 'docker %s\n' "$*" >> "$FAKE_LOG"
case "$*" in
  "ps --format {{.Ports}}") printf '0.0.0.0:8081->80/tcp\n127.0.0.1:18080->80/tcp\n' ;;
  version*) echo 29.1.4 ;;
  "compose version"*) echo v5.0.0 ;;
esac
''',
    "ss": r'''#!/bin/sh
printf 'ss %s\n' "$*" >> "$FAKE_LOG"
printf 'LISTEN 0 4096 0.0.0.0:22 0.0.0.0:*\nLISTEN 0 4096 0.0.0.0:443 0.0.0.0:*\nLISTEN 0 4096 0.0.0.0:8081 0.0.0.0:*\nLISTEN 0 4096 127.0.0.1:18080 0.0.0.0:*\n'
''',
    "curl": r'''#!/bin/sh
printf 'curl %s\n' "$*" >> "$FAKE_LOG"
echo 'server: nginx'
''',
}


class DiagnoseHostTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.folder = Path(self.temp.name)
        (self.folder / "bin").mkdir()
        for name, body in FAKES.items():
            fake = self.folder / "bin" / name
            fake.write_text(body, encoding="utf-8", newline="\n")
            fake.chmod(0o755)
        self.log = self.folder / "calls.log"
        self.env = dict(os.environ, FAKE_BIN=str(self.folder / "bin"), FAKE_LOG=str(self.log),
                        CACC_DIAG_PORT_FROM="18080", CACC_DIAG_PORT_TO="18083")

    def tearDown(self):
        self.temp.cleanup()

    def run_script(self):
        command = '''fake_bin=$(cygpath -u "$FAKE_BIN" 2>/dev/null || printf %s "$FAKE_BIN")
PATH="$fake_bin:$PATH"; export PATH
[ "$(command -v docker)" = "$fake_bin/docker" ] || exit 97
sh "$1"'''
        return subprocess.run([SH, "-c", command, "harness", (ROOT / ".ci/diagnose-host.sh").as_posix()],
                              cwd=self.folder, env=self.env, capture_output=True, text=True, timeout=30)

    def test_reports_ports_proxy_and_free_candidates(self):
        result = self.run_script()
        self.assertEqual(result.returncode, 0, result.stderr)
        out = result.stdout
        self.assertIn("443", out)
        self.assertIn("8081", out)
        self.assertIn("server: nginx", out)
        # 18080 is taken; the next ones in range are suggested as free.
        self.assertIn("Puertos libres sugeridos: 18081 18082 18083", out)

    def test_is_read_only(self):
        self.run_script()
        calls = self.log.read_text()
        for verb in ["prune", " rm", "stop", "kill", " run", "up ", "down", "restart", "--names", ".Names"]:
            self.assertNotIn(verb, calls)


if __name__ == "__main__":
    unittest.main()
