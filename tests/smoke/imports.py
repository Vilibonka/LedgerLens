"""Exercise the M3 golden fixtures against an isolated local Compose instance."""

import argparse
import hashlib
from http.cookiejar import CookieJar
import json
from pathlib import Path
import re
import secrets
import subprocess
import sys
import tempfile
from urllib.error import HTTPError
from urllib.parse import urlencode
from urllib.request import HTTPCookieProcessor, Request, build_opener


class Api:
    def __init__(self, origin):
        self.origin = origin
        self.opener = build_opener(HTTPCookieProcessor(CookieJar()))

    def request(self, path, *, method="GET", body=None, media="application/json", protect=False, expected=200,
                headers=None):
        headers = dict(headers or {})
        if body is not None:
            headers["Content-Type"] = media
        if protect:
            headers["X-CSRF-TOKEN"] = self.json("/auth/csrf")["token"]
        request = Request(self.origin + "/api/v1" + path, data=body, headers=headers, method=method)
        try:
            response = self.opener.open(request, timeout=30)
        except HTTPError as error:
            response = error
        with response:
            assert response.status == expected, f"{method} {path} returned {response.status}, expected {expected}"
            return response.read()

    def json(self, path, **options):
        data = self.request(path, **options)
        return json.loads(data) if data else None

    def login(self, credentials):
        password = {key: credentials[key] for key in ("email", "password")}
        challenge = self.json("/auth/login", method="POST", body=json.dumps(password).encode(),
                              protect=True, expected=202)
        if challenge["step"] == "enroll":
            key = self.json("/auth/mfa/status")["key"]
            result = self.json("/auth/mfa/complete", method="POST",
                               body=json.dumps({"code": authenticator_code(key)}).encode(), protect=True)
            credentials["recoveryCodes"] = result["recoveryCodes"]
        else:
            codes = credentials["recoveryCodes"]
            self.request("/auth/mfa/complete", method="POST",
                         body=json.dumps({"code": codes[0], "recovery": True}).encode(), protect=True, expected=204)
            del codes[0]


def authenticator_code(key):
    return subprocess.run(["node", "src/web/tests/authenticator.mjs", "--stdin"],
                          input=key, capture_output=True, text=True, check=True).stdout


def compose(*arguments, **options):
    return subprocess.run(["docker", "compose", *arguments], capture_output=True, text=True, **options)


def provision(is_admin, organization_name="Synthetic import verification", *, password=None):
    tag = secrets.token_hex(5)
    credentials = {"email": f"m3-{tag}@example.test", "password": password or secrets.token_hex(16) + "T9!"}
    arguments = (["bootstrap-admin", "m3-" + tag, organization_name, credentials["email"]]
                 if is_admin else ["create-user", credentials["email"]])
    result = compose("exec", "-T", "app", "dotnet", "LedgerLens.Api.dll", *arguments, input=credentials["password"] + "\n")
    if result.returncode:
        raise RuntimeError("Operator user provisioning failed.")
    identities = dict(re.findall(r"(User ID|Organization ID): ([a-f0-9-]+)", result.stdout))
    return credentials, identities


def verify_golden(analyst, organization, directory, fixture):
    first_batches = {}
    for expected in fixture["inOrder"]:
        name = expected["file"]
        data = (directory / name).read_bytes()
        bank = name.endswith(".csv")
        query = {"format": "bank-csv-v1", "source": fixture["bankSource"]} if bank else {"format": "ubl-tr-xml"}
        preview = analyst.json(organization + "/imports/previews?" + urlencode(query),
                               method="POST", body=data, media="text/csv" if bank else "application/xml", protect=True)
        assert preview["sha256"] == hashlib.sha256(data).hexdigest(), name
        for field in ("accepted", "duplicates", "conflicts", "rejected", "identicalFile"):
            if field in expected:
                assert preview[field] == expected[field], f"{name}: {field}"
        if "minor" in expected:
            assert [row["amountMinor"] for row in preview["rows"]] == expected["minor"], f"{name}: amounts"
        if "inserted" not in expected:
            assert preview["previewId"] is None and not preview["canConfirm"], name
            continue
        assert preview["canConfirm"], name
        receipt = analyst.json(organization + "/imports/previews/" + preview["previewId"] + "/confirm", method="POST", protect=True)
        assert receipt["inserted"] == expected["inserted"], name
        if expected.get("identicalFile"):
            assert first_batches[bank] == receipt["batchId"], name
        else:
            first_batches.setdefault(bank, receipt["batchId"])
            assert analyst.request(organization + "/imports/" + receipt["batchId"] + "/original") == data, name

    assert len(analyst.json(organization + "/invoices")) == 6
    assert len(analyst.json(organization + "/bank-transactions")) == 11
    assert len(analyst.json(organization + "/imports")) == 10


def generate(directory, seed):
    subprocess.run([sys.executable, "tools/generate_import_fixtures.py", "--seed", str(seed), "--output", str(directory)], check=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--browser", action="store_true", help="Also run the Chromium workflow.")
    args = parser.parse_args()
    port = compose("port", "app", "8080", check=True).stdout.strip()
    assert port.startswith("127.0.0.1:"), "Run the smoke check only against loopback Compose."
    origin = "http://" + port
    fixture = json.loads(Path("tests/fixtures/imports/expected.json").read_text(encoding="utf-8"))
    administrator, admin_ids = provision(True)
    credentials, analyst_ids = provision(False)
    organization = "/organizations/" + admin_ids["Organization ID"]
    administrator_api = Api(origin)
    administrator_api.login(administrator)
    administrator_api.request(organization + "/members/" + analyst_ids["User ID"], method="PUT",
        body=b'{"role":"FinanceAnalyst"}', protect=True, expected=204)
    account = {"source": fixture["bankSource"], "externalKey": fixture["bankAccount"], "displayName": "Synthetic TRY account"}
    administrator_api.request(organization + "/bank-accounts", method="POST",
        body=json.dumps(account).encode(), protect=True, expected=201)
    analyst = Api(origin)
    analyst.login(credentials)

    with tempfile.TemporaryDirectory(prefix="ledgerlens-m3-fixtures-") as temp:
        first, second = Path(temp) / "first", Path(temp) / "second"
        generate(first, 42)
        generate(second, 42)
        assert {path.name: path.read_bytes() for path in first.iterdir()} == {path.name: path.read_bytes() for path in second.iterdir()}
        verify_golden(analyst, organization, first, fixture)
        route = organization + "/imports/previews?format=ubl-tr-xml"
        limit = 5 * 1024 * 1024
        padded = (first / "invoice-normal.xml").read_bytes().ljust(limit, b" ")
        within_limit = analyst.json(route, method="POST", body=padded, media="application/xml", protect=True)
        assert within_limit["canConfirm"] and within_limit["duplicates"] == 1
        # The server can reject the declared length before accepting any upload bytes.
        declared_oversize = analyst.json(route, method="POST", body=b"", media="application/xml",
                                        protect=True, expected=413,
                                        headers={"Content-Length": str(limit + 1), "Expect": "100-continue"})
        streamed_oversize = analyst.json(route, method="POST", body=b"x" * (limit + 1),
                                        media="application/xml", protect=True, expected=413,
                                        headers={"Transfer-Encoding": "chunked"})
        assert declared_oversize["title"] == streamed_oversize["title"] == "The 5 MiB file limit was exceeded."
        print(f"Verified all {len(fixture['inOrder'])} golden files against PostgreSQL through the application.", flush=True)
        if args.browser:
            browser_data = Path(temp) / "browser"
            generate(browser_data, 43)
            settings = {"origin": origin, "credentials": credentials, "fixtures": str(browser_data),
                        "source": fixture["bankSource"]}
            subprocess.run(["node", "src/web/tests/imports.browser.mjs"], input=json.dumps(settings), text=True, check=True)


if __name__ == "__main__":
    main()
