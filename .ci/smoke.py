#!/usr/bin/env python3
"""Check the public API over verified HTTPS without credentials or redirects."""

import json
import http.client
import os
import ssl
import sys
import time
import urllib.error
import urllib.parse
import urllib.request


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, request, response, code, message, headers, new_url):
        return None


def integer(name, default, minimum, maximum):
    try:
        value = int(os.environ.get(name, str(default)))
    except ValueError:
        raise ValueError(f"{name}: valor entero obligatorio") from None
    if not minimum <= value <= maximum:
        raise ValueError(f"{name}: fuera del rango {minimum}..{maximum}")
    return value


def configuration():
    public_url = os.environ.get("CACC_PUBLIC_URL", "").rstrip("/")
    url = os.environ.get("CACC_SMOKE_URL") or public_url + "/api/Categorias"
    try:
        parsed = urllib.parse.urlsplit(url)
        valid = (parsed.scheme == "https" and parsed.hostname and not parsed.username
                 and not parsed.password and not parsed.query and not parsed.fragment
                 and not any(character.isspace() for character in url))
        parsed.port  # Validate the port without logging the URL.
    except ValueError:
        valid = False
    if not valid:
        raise ValueError("CACC_SMOKE_URL/CACC_PUBLIC_URL: se requiere HTTPS sin credenciales, query ni fragmento")
    expected = integer("CACC_SMOKE_EXPECTED_STATUS", 401, 200, 599)
    if not (200 <= expected < 300 or expected == 401):
        raise ValueError("CACC_SMOKE_EXPECTED_STATUS: solo se admiten 2xx JSON o 401 Bearer")
    return (url, expected, integer("CACC_SMOKE_ATTEMPTS", 12, 1, 60),
            integer("CACC_SMOKE_TIMEOUT_SECONDS", 10, 1, 60),
            integer("CACC_SMOKE_INTERVAL_SECONDS", 5, 0, 60))


def check(opener, url, expected, timeout):
    request = urllib.request.Request(url, headers={"Accept": "application/json", "User-Agent": "CACC-CI-smoke"})
    try:
        response = opener.open(request, timeout=timeout)
    except urllib.error.HTTPError as error:
        response = error
    with response:
        body = response.read(65537)
        if response.status != expected or len(body) > 65536:
            return False
        content_type = response.headers.get("Content-Type", "").lower()
        prefix = body.lstrip()[:128].lower()
        if "html" in content_type or b"<html" in prefix or b"<!doctype html" in prefix:
            return False
        if expected == 401:
            challenge = response.headers.get("WWW-Authenticate", "")
            if challenge.split(" ", 1)[0].lower() != "bearer":
                return False
            if not body:
                return True  # ASP.NET's standard Bearer challenge has no body.
        if "application/json" not in content_type and "+json" not in content_type:
            return False
        try:
            return isinstance(json.loads(body), (dict, list))
        except (ValueError, UnicodeDecodeError):
            return False


def main():
    try:
        url, expected, attempts, timeout, interval = configuration()
        opener = urllib.request.build_opener(NoRedirect(), urllib.request.HTTPSHandler(context=ssl.create_default_context()))
    except (ValueError, OSError) as error:
        print(f"Smoke: configuración inválida ({error}).", file=sys.stderr)
        return 2
    for attempt in range(1, attempts + 1):
        try:
            passed = check(opener, url, expected, timeout)
        except (OSError, urllib.error.URLError, ValueError, http.client.HTTPException):
            passed = False
        if passed:
            print(f"Smoke PASS: HTTPS verificado y respuesta API {expected}; intento {attempt}/{attempts}.")
            return 0
        print(f"Smoke: intento {attempt}/{attempts} no cumple el contrato HTTPS/API.", file=sys.stderr)
        if attempt < attempts:
            time.sleep(interval)
    print("Smoke FAIL: no se verificó el contrato; revisar despliegue/proxy/TLS/autenticación.", file=sys.stderr)
    return 1


if __name__ == "__main__":
    sys.exit(main())
