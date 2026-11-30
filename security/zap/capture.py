"""Record a fixed set of normal journeys on the disposable local LedgerLens stack."""

import csv
from datetime import datetime, timezone
from decimal import Decimal
from http.client import HTTPConnection
from http.cookies import SimpleCookie
import json
import os
from pathlib import Path
import re
import sys
from time import monotonic, sleep
from urllib.parse import urlencode
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
sys.dont_write_bytecode = True
sys.path[:0] = [str(ROOT), str(ROOT / "tests" / "smoke")]
from imports import authenticator_code, compose, provision
from tools.generate_import_fixtures import generate_investigation, generate_marketplace

MAX_MESSAGES = 152
MAX_BODY_BYTES = 1024 * 1024
SENSITIVE_HEADERS = {"cookie", "x-csrf-token", "authorization"}
UUID = re.compile(r"[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}")
ASSET = re.compile(rb'(?:src|href)="(/assets/[\w.-]+\.(?:js|css))"')


def headers_for_archive(headers):
    result = []
    for key, value in headers:
        if key.lower() in SENSITIVE_HEADERS:
            value = "[omitted]"
        elif key.lower() == "set-cookie":
            name_and_value, separator, attributes = value.partition(";")
            value = name_and_value.partition("=")[0] + "=[omitted]" + separator + attributes
        result.append({"name": key, "value": value})
    return result


class Journey:
    def __init__(self, port, archive, evidence, role):
        self.port = port
        self.archive = archive
        self.evidence = evidence
        self.role = role
        self.cookies = {}

    def request(self, path, expected=200, *, method="GET", body=None, media="application/json",
                protected=False, query=None, attachment=None):
        if (not re.fullmatch(r"/[a-zA-Z0-9/._-]*", path) or "//" in path
                or any(segment in {".", ".."} for segment in path.split("/"))):
            raise ValueError("The request exceeds the fixed LedgerLens capture scope.")
        if len(self.archive) + int(protected) >= MAX_MESSAGES:
            raise ValueError("The capture reached its request limit.")
        target = path + ("?" + urlencode(query) if query else "")
        encoded = body if isinstance(body, bytes) else json.dumps(body).encode() if body is not None else None
        if len(encoded or b"") > MAX_BODY_BYTES:
            raise ValueError("The fixture exceeds the capture body limit.")
        csrf = self.csrf() if protected else None

        sleep(0.25)
        headers = {"Host": f"127.0.0.1:{self.port}", "User-Agent": "LedgerLens security verification"}
        if self.cookies:
            headers["Cookie"] = "; ".join(f"{name}={value}" for name, value in self.cookies.items())
        if encoded is not None:
            headers["Content-Type"] = media
        if csrf is not None:
            headers["X-CSRF-TOKEN"] = csrf
        started = datetime.now(timezone.utc).isoformat()
        clock = monotonic()
        connection = HTTPConnection("127.0.0.1", self.port, timeout=6)
        try:
            connection.request(method, target, body=encoded, headers=headers)
            with connection.getresponse() as response:
                payload = response.read(MAX_BODY_BYTES + 1)
                code, reason = response.status, response.reason
                received = response.getheaders()
                content_type = response.getheader("Content-Type") or ""
                cache_directives = {
                    directive.strip().lower() for directive in response.getheader("Cache-Control", "").split(",")
                }
                disposition = response.getheader("Content-Disposition", "")
                if code != expected or len(payload) > MAX_BODY_BYTES:
                    raise RuntimeError(f"{self.role}: {method} {UUID.sub('{id}', path)} returned {code}, expected {expected}.")
                if path.startswith("/api/v1/") and "no-store" not in cache_directives:
                    raise RuntimeError(f"{self.role}: missing no-store on {method} {UUID.sub('{id}', path)}.")
                if attachment and (not disposition.lower().startswith("attachment;")
                                   or content_type.split(";")[0] != attachment
                                   or response.getheader("X-Content-Type-Options") != "nosniff"):
                    raise RuntimeError(f"{self.role}: unexpected attachment headers on {UUID.sub('{id}', path)}.")
        finally:
            connection.close()

        for name, value in received:
            if name.lower() == "set-cookie":
                cookie = SimpleCookie(value)
                for item in cookie.values():
                    if item.value:
                        self.cookies[item.key] = item.value
                    else:
                        self.cookies.pop(item.key, None)

        safe_path = UUID.sub("{id}", path)
        entry = {"role": self.role, "method": method, "path": safe_path, "status": code}
        if attachment:
            entry.update(attachment=True, mediaType=attachment, noStore=True, noSniff=True)
        self.evidence.append(entry)
        if path == "/api/v1/auth/csrf":
            archive_text = '{"token":"[omitted]"}'
        elif path.startswith("/api/v1/auth/mfa/"):
            archive_text = "{}"
        elif path == "/api/v1/auth/me" and code == 200:
            archive_text = '{"id":"[omitted]","email":"fixture@example.test"}'
        else:
            archive_text = payload.decode("utf-8", errors="replace")
        duration = round((monotonic() - clock) * 1000)
        self.archive.append({
            "startedDateTime": started,
            "time": duration,
            "request": {
                "method": method, "url": f"http://127.0.0.1:{self.port}{target}",
                "httpVersion": "HTTP/1.1", "headers": headers_for_archive(headers.items()),
                "queryString": [{"name": key, "value": str(value)} for key, value in (query or {}).items()],
                "cookies": [], "headersSize": -1, "bodySize": len(encoded or b"")
            },
            "response": {
                "status": code, "statusText": reason, "httpVersion": "HTTP/1.1",
                "headers": headers_for_archive(received), "cookies": [],
                "content": {"size": len(payload), "mimeType": content_type, "text": archive_text},
                "redirectURL": "", "headersSize": -1, "bodySize": len(payload)
            },
            "cache": {},
            "timings": {"send": 0, "wait": duration, "receive": 0}
        })
        return payload

    def read_json(self, path, **options):
        return json.loads(self.request(path, **options))

    def post_json(self, path, body=None, *, expected=201):
        return self.read_json(path, method="POST", body=body, protected=True, expected=expected)

    def csrf(self):
        return self.read_json("/api/v1/auth/csrf")["token"]

    def sign_in(self, credentials, organization, role):
        password = {key: credentials[key] for key in ("email", "password")}
        challenge = self.post_json("/api/v1/auth/login", password, expected=202)
        self.request("/api/v1/organizations", 401)
        enrollment = challenge["step"] == "enroll"
        if enrollment:
            credentials["authenticatorKey"] = self.read_json("/api/v1/auth/mfa/status")["key"]
        self.request("/api/v1/auth/mfa/complete", 200 if enrollment else 204, method="POST",
                     body={"code": authenticator_code(credentials["authenticatorKey"])}, protected=True)
        user = self.read_json("/api/v1/auth/me")
        memberships = self.read_json("/api/v1/organizations")
        if user["email"] != credentials["email"] or not any(
            row["id"] == organization and row["role"] == role for row in memberships
        ):
            raise RuntimeError(f"{role} sign-in or organization role verification failed.")

    def sign_out(self):
        self.request("/api/v1/auth/logout", 204, method="POST", protected=True)
        self.request("/api/v1/auth/me", 401)


def import_source(analyst, root, payload, fixture_format, media, count, **parameters):
    preview = analyst.read_json(root + "/imports/previews", method="POST", body=payload,
                                media=media, query={"format": fixture_format, **parameters}, protected=True)
    if not preview["canConfirm"] or preview["accepted"] != count or preview["rejected"]:
        raise RuntimeError(f"Unexpected preview totals for the {fixture_format} fixture.")
    batch = analyst.post_json(f"{root}/imports/previews/{preview['previewId']}/confirm", expected=200)
    if batch["inserted"] != count:
        raise RuntimeError(f"Unexpected confirmation total for the {fixture_format} fixture.")
    return batch["batchId"]


def capture_financial_journey(root, admin, analyst, reviewer, auditor):
    investigation = json.loads((ROOT / "tests/fixtures/investigation/expected.json").read_text(encoding="utf-8"))
    marketplace = json.loads((ROOT / "tests/fixtures/marketplace/expected.json").read_text(encoding="utf-8"))
    account = admin.post_json(root + "/bank-accounts", {
        "source": investigation["bankSource"], "externalKey": investigation["bankAccount"],
        "displayName": "Synthetic security clearing account",
    })
    for terms in marketplace["initialRules"]:
        draft = admin.post_json(root + "/financial-rules/drafts", {
            **terms, "marketplace": marketplace["marketplace"], "requestId": str(uuid4()),
            "rounding": "AwayFromZero", "reason": "Approved terms for the synthetic security fixture.",
        })
        admin.post_json(f"{root}/financial-rules/drafts/{draft['id']}/publish")
    admin.request(root + "/financial-rules")

    invoice_files = generate_investigation(42)
    for name, source in invoice_files.items():
        if name.endswith(".xml"):
            import_source(analyst, root, source, "ubl-tr-xml", "application/xml", 1)
    bank_source = invoice_files["investigation-bank.csv"]
    batch = import_source(analyst, root, bank_source, "bank-csv-v1", "text/csv",
                          investigation["bankRows"], source=investigation["bankSource"])
    run = analyst.post_json(root + "/reconciliation/runs", {
        "requestId": str(uuid4()), "bankAccountId": account["id"], "cutoff": investigation["cutoff"],
    })
    if run["allocations"] != investigation["automaticallyAllocated"]:
        raise RuntimeError("The synthetic reconciliation made an unexpected number of allocations.")

    cases = root + "/reconciliation/investigations"
    matches = reviewer.read_json(cases, query={"kind": "AmbiguousMatch"})
    if len(matches) != 1:
        raise RuntimeError("Expected one ambiguous synthetic payment for review.")
    case = f"{cases}/{matches[0]['investigation']['id']}"
    detail = reviewer.read_json(case)
    candidates = {f"{row['reference']} · {row['issuerKey']}": row["id"] for row in detail["invoices"]}
    postings = [{
        "transactionId": detail["evidence"]["transactionId"], "invoiceId": candidates[row["source"]],
        "amountMinor": str(int(Decimal(row["amount"]) * 100)),
    } for row in investigation["splitRows"]]
    decision = reviewer.post_json(case + "/decisions", {
        "action": "Allocate", "requestId": str(uuid4()), "reason": "Independent review of the synthetic split.",
        "runId": detail["runId"], "caseVersion": detail["investigation"]["version"],
        "financialRevision": detail["financialRevision"], "postings": postings,
    }, expected=200)
    rows = auditor.read_json(case + "/allocations")
    observed = sorted(row["amountMinor"] for row in rows if row["reviewDecisionId"] == decision["id"])
    if observed != sorted(row["amountMinor"] for row in postings):
        raise RuntimeError("The reviewed postings do not match the synthetic fixture.")
    replay = auditor.read_json(f"{root}/reconciliation/runs/{run['id']}/reproduce")
    if not replay["matchesStored"]:
        raise RuntimeError("The original reconciliation no longer reproduces after a reviewed allocation.")
    source = auditor.request(f"{root}/imports/{batch}/original", attachment="application/octet-stream")
    if source != bank_source:
        raise RuntimeError("The original bank statement differs from the imported fixture.")
    export = auditor.request(root + "/reporting/invoices/export", method="POST", protected=True, attachment="text/csv")
    invoices = list(csv.DictReader(export.decode("utf-8").splitlines()))
    split = [row for row in invoices if row["invoice"] == investigation["splitReference"]]
    if sorted(row["net_allocated_minor"] for row in split) != observed:
        raise RuntimeError("The invoice export does not reflect the verified postings.")

    market_files = generate_marketplace(42)
    import_source(analyst, root, market_files["marketplace.csv"], "marketplace-csv-v1", "text/csv", 14)
    import_source(analyst, root, market_files["marketplace-bank.csv"], "bank-csv-v1", "text/csv", 3,
                  source=marketplace["bankSource"])
    saved = analyst.post_json(root + "/marketplace/calculations", {
        "requestId": str(uuid4()), "bankAccountId": account["id"], "marketplace": marketplace["marketplace"],
        "merchant": marketplace["merchant"], "settlementKey": "historical", "businessCutoff": marketplace["cutoff"],
    })
    calculation = f"{root}/marketplace/calculations/{saved['id']}"
    original = auditor.read_json(calculation)
    scenario = auditor.post_json(calculation + "/scenario", {
        "commissionRate": marketplace["alternativeCommission"],
    }, expected=200)
    if (original["outcome"]["expectedMinor"] != marketplace["payouts"]["historical"]["expectedMinor"]
            or scenario["recalculated"]["expectedMinor"] != marketplace["alternativeExpectedMinor"]
            or not auditor.read_json(calculation + "/reproduce")["matchesStored"]):
        raise RuntimeError("The marketplace baseline, counterfactual, or replay differs from the fixture.")
    if auditor.read_json(calculation) != original:
        raise RuntimeError("The read-only marketplace scenario modified the saved result.")
    actions = {row["action"] for row in auditor.read_json(root + "/audit")}
    if not {"investigation.Allocate", "report.exported.Invoices"}.issubset(actions):
        raise RuntimeError("Expected audit evidence for the reviewed allocation and export.")


def main(directory):
    if not re.fullmatch(r"ledgerlens-security-[a-f0-9]{10}", os.environ.get("COMPOSE_PROJECT_NAME", "")):
        raise RuntimeError("Use a fresh ledgerlens-security Compose project.")
    binding = compose("port", "app", "8080", check=True).stdout.strip()
    match = re.fullmatch(r"127\.0\.0\.1:([1-9][0-9]{0,4})", binding)
    if not match:
        raise RuntimeError("The LedgerLens application must have a single loopback binding.")
    port = int(match[1])
    archive, evidence = [], []
    started = monotonic()
    public = Journey(port, archive, evidence, "Anonymous")
    shell = public.request("/")
    assets = sorted(set(ASSET.findall(shell)))
    if {Path(asset.decode()).suffix for asset in assets} != {".js", ".css"} or len(assets) != 2:
        raise RuntimeError("Expected one same-origin JavaScript bundle and one stylesheet.")
    for asset in assets:
        public.request(asset.decode())
    public.request("/health/live")
    public.request("/health/ready")
    public.csrf()
    public.request("/api/v1/auth/me", 401)

    administrator, identity = provision(True, "Synthetic security verification")
    organization = identity["Organization ID"]
    if not UUID.fullmatch(organization):
        raise RuntimeError("The synthetic organization ID is invalid.")
    root = f"/api/v1/organizations/{organization}"
    admin = Journey(port, archive, evidence, "Administrator")
    admin.sign_in(administrator, organization, "Administrator")
    admin.request(root + "/members")
    admin.request(root + "/financial-rules")
    roles = {
        "FinanceAnalyst": ("/invoices", "/imports"),
        "Reviewer": ("/reporting/overview", "/reconciliation/investigations"),
        "Auditor": ("/reporting/overview", "/audit")
    }
    journeys = {"Administrator": admin}
    for role, paths in roles.items():
        credentials, user = provision(False)
        member = root + "/members/" + user["User ID"]
        admin.request(member, 204, method="PUT", body={"role": role}, protected=True)
        journey = Journey(port, archive, evidence, role)
        journey.sign_in(credentials, organization, role)
        for path in paths:
            journey.request(root + path)
        journeys[role] = journey
    capture_financial_journey(root, admin, journeys["FinanceAnalyst"], journeys["Reviewer"], journeys["Auditor"])
    for journey in journeys.values():
        journey.sign_out()

    (directory / "capture.har").write_text(json.dumps({
        "log": {"version": "1.2", "creator": {"name": "LedgerLens", "version": "1"}, "entries": archive}
    }), encoding="utf-8")
    (directory / "coverage.json").write_text(
        json.dumps({"seconds": round(monotonic() - started, 2), "requests": evidence}, indent=2), encoding="utf-8")
    plan = Path(__file__).with_name("passive.yaml").read_text(encoding="utf-8")
    plan = plan.replace("__PORT__", str(port)).replace("__MAX_MESSAGES__", str(MAX_MESSAGES))
    (directory / "passive.yaml").write_text(plan, encoding="utf-8")


if __name__ == "__main__":
    main(Path(sys.argv[1]))
