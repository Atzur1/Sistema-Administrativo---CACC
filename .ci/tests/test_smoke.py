import json
import os
from pathlib import Path
import shutil
import ssl
import subprocess
import tempfile
import threading
import unittest
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

ROOT = Path(__file__).resolve().parents[1]
SCRIPT = ROOT / "smoke.py"


class SmokeTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.directory = tempfile.TemporaryDirectory()
        cls.cert = Path(cls.directory.name) / "cert.pem"
        cls.key = Path(cls.directory.name) / "key.pem"
        openssl = shutil.which("openssl") or r"C:\Program Files\Git\usr\bin\openssl.exe"
        subprocess.run([openssl, "req", "-x509", "-newkey", "rsa:2048", "-nodes",
                        "-keyout", str(cls.key), "-out", str(cls.cert), "-days", "1",
                        "-subj", "/CN=localhost", "-addext", "subjectAltName=DNS:localhost"],
                       check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)

    @classmethod
    def tearDownClass(cls):
        cls.directory.cleanup()

    def setUp(self):
        self.responses = []
        self.requests = []
        owner = self

        class Handler(BaseHTTPRequestHandler):
            def do_GET(self):
                owner.requests.append(self.path)
                status, headers, body = owner.responses[min(len(owner.requests) - 1, len(owner.responses) - 1)]
                self.send_response(status)
                for key, value in headers.items():
                    self.send_header(key, value)
                self.end_headers()
                self.wfile.write(body)

            def log_message(self, *args):
                pass

        self.server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        context.load_cert_chain(self.cert, self.key)
        self.server.socket = context.wrap_socket(self.server.socket, server_side=True)
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        self.thread.start()
        self.url = f"https://localhost:{self.server.server_port}/api/Categorias"

    def tearDown(self):
        self.server.shutdown()
        self.server.server_close()
        self.thread.join()

    def run_smoke(self, url=None, trusted=True, attempts="2", expected="401"):
        env = os.environ.copy()
        env.update(CACC_SMOKE_URL=url or self.url, CACC_SMOKE_ATTEMPTS=attempts,
                   CACC_SMOKE_INTERVAL_SECONDS="0", CACC_SMOKE_TIMEOUT_SECONDS="2",
                   CACC_SMOKE_EXPECTED_STATUS=expected, NO_PROXY="localhost,127.0.0.1")
        if trusted:
            env["SSL_CERT_FILE"] = str(self.cert)
        else:
            env.pop("SSL_CERT_FILE", None)
        return subprocess.run([shutil.which("python") or "python", str(SCRIPT)], env=env,
                              capture_output=True, text=True, timeout=15)

    def test_bearer_401_over_verified_https_passes(self):
        self.responses = [(401, {"WWW-Authenticate": "Bearer"}, b"")]
        result = self.run_smoke()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(self.requests, ["/api/Categorias"])

    def test_retries_transient_failure_then_checks_bearer(self):
        self.responses = [(503, {}, b""), (401, {"WWW-Authenticate": "Bearer"}, b"")]
        result = self.run_smoke()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(len(self.requests), 2)

    def test_rejects_redirect_html_200_and_non_bearer_401(self):
        for response in [(302, {"Location": self.url + "/login"}, b""),
                         (401, {"WWW-Authenticate": "Bearer", "Content-Type": "text/html"}, b"<html>login</html>"),
                         (200, {"Content-Type": "application/json"}, b'{}'),
                         (401, {"WWW-Authenticate": "Basic"}, b""),
                         (401, {"WWW-Authenticate": "Bearer"}, b"<!DOCTYPE html>login")]:
            with self.subTest(response=response):
                self.responses = [response]
                self.requests.clear()
                result = self.run_smoke(attempts="1")
                self.assertNotEqual(result.returncode, 0)
                self.assertEqual(len(self.requests), 1)

    def test_untrusted_certificate_fails(self):
        self.responses = [(401, {"WWW-Authenticate": "Bearer"}, b"")]
        self.assertNotEqual(self.run_smoke(trusted=False, attempts="1").returncode, 0)
        self.assertEqual(self.requests, [])

    def test_invalid_inputs_fail_without_network_or_sensitive_logs(self):
        for url, attempts, expected in [(self.url.replace("https:", "http:"), "1", "401"),
                                        (self.url.replace("localhost", "user:secret@localhost"), "1", "401"),
                                        (self.url + "?token=secret", "1", "401"),
                                        (self.url, "0", "401"), (self.url, "2", "302"),
                                        (self.url, "1", "503"), (self.url, "1", "403")]:
            with self.subTest(url=url, attempts=attempts, expected=expected):
                result = self.run_smoke(url, attempts=attempts, expected=expected)
                self.assertNotEqual(result.returncode, 0)
                self.assertNotIn("secret", result.stdout + result.stderr)
        self.assertEqual(self.requests, [])

    def test_configurable_endpoint_exact_json_success(self):
        self.responses = [(200, {"Content-Type": "application/json"}, json.dumps({"status": "ok"}).encode())]
        result = self.run_smoke(self.url.replace("Categorias", "ready"), expected="200")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(self.requests, ["/api/ready"])


if __name__ == "__main__":
    unittest.main()
