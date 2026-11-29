"""Prepare synthetic M7 balances and exercise the Compose web workspace in Chromium."""

import json
from pathlib import Path
import subprocess
import sys
from urllib.parse import urlencode
from uuid import NAMESPACE_URL, uuid4, uuid5

sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from imports import Api, compose, provision
from tools.generate_import_fixtures import bank_csv, generate_marketplace, invoice


def post(api, path, data, expected=201):
    return api.json(path, method="POST", body=json.dumps(data).encode() if data is not None else None, protect=True, expected=expected)


def grant(api, organization, user, role):
    api.request(organization + "/members/" + user["User ID"], method="PUT", protect=True,
                body=json.dumps({"role": role}).encode(), expected=204)


def upload(api, root, data, format, media, **parameters):
    query = urlencode({"format": format, **parameters})
    preview = api.json(root + "/imports/previews?" + query, method="POST", body=data, media=media, protect=True)
    assert preview["canConfirm"] and preview["rejected"] == 0, preview["rows"]
    return api.json(root + "/imports/previews/" + preview["previewId"] + "/confirm", method="POST", protect=True)


def main():
    port = compose("port", "app", "8080", check=True).stdout.strip()
    assert port.startswith("127.0.0.1:"), "Use loopback Compose with a disposable database."
    origin = "http://" + port
    golden = json.loads(Path("tests/fixtures/reporting/expected.json").read_text())
    primary_admin, primary_ids = provision(True, "Atlas Finance")
    secondary_admin, secondary_ids = provision(True, "Orion Services")
    finance, finance_ids = provision(False)
    auditor, auditor_ids = provision(False)
    primary = "/organizations/" + primary_ids["Organization ID"]
    secondary = "/organizations/" + secondary_ids["Organization ID"]
    owner = Api(origin)
    owner.login(primary_admin)
    grant(owner, primary, finance_ids, "FinanceAnalyst")
    grant(owner, primary, auditor_ids, "Auditor")
    account = post(owner, primary + "/bank-accounts", {"source": golden["bankSource"],
                   "externalKey": golden["cashAccountKey"], "displayName": "TRY operating account"})
    other_owner = Api(origin)
    other_owner.login(secondary_admin)
    grant(other_owner, secondary, auditor_ids, "Reviewer")

    api = Api(origin)
    api.login(finance)
    references = [f"ATL2026{index:09d}" for index in range(1, 27)]
    for index, reference in enumerate(references):
        minor = [100_000, 80_000][index] if index < 2 else 10_000
        xml = invoice(reference, uuid5(NAMESPACE_URL, f"ledgerlens.synthetic/reporting/{reference}"), minor)
        if index % 3 == 0:
            xml = xml.replace("2026-11-29", "2026-11-06")
        elif index % 3 == 1:
            xml = xml.replace("2026-11-29", "2026-12-15")
        else:
            xml = "\n".join(line for line in xml.splitlines() if "<cac:PaymentMeans>" not in line)
        upload(api, primary, xml.encode(), "ubl-tr-xml", "application/xml")

    bank = bank_csv([
        [golden["cashAccountKey"], key, date, amount, "TRY", reference, "VKN:0000000001", "Synthetic ledger evidence"]
        for key, date, amount, reference in [
            ("atlas-receipt-a", "2026-11-04", "600,00", references[0]),
            ("atlas-receipt-b", "2026-11-05", "400,00", references[0]),
            ("atlas-partial", "2026-11-08", "500,00", references[1]),
            (golden["filteredReference"], golden["filteredBookingDate"], "200,00", golden["filteredScope"]),
            ("atlas-prior-period", "2026-10-26", "30,00", ""),
            ("atlas-refund-debit", "2026-11-12", "-150,00", ""),
        ]
    ])
    upload(api, primary, bank, "bank-csv-v1", "text/csv", source=golden["bankSource"])
    # A distinct file with the same source facts retains duplicate statistics for the new batch.
    upload(api, primary, b"\xef\xbb\xbf" + bank, "bank-csv-v1", "text/csv", source=golden["bankSource"])
    post(api, primary + "/reconciliation/runs", {"requestId": str(uuid4()), "bankAccountId": account["id"], "cutoff": "2026-11-30"})
    marketplace = json.loads(Path("tests/fixtures/marketplace/expected.json").read_text())
    for terms in marketplace["initialRules"]:
        draft = post(owner, primary + "/financial-rules/drafts", {
            **terms, "marketplace": marketplace["marketplace"], "requestId": str(uuid4()),
            "rounding": "AwayFromZero", "reason": "Approved synthetic demo terms."
        })
        post(owner, primary + "/financial-rules/drafts/" + draft["id"] + "/publish", None)
    upload(api, primary, generate_marketplace(42)["marketplace.csv"], "marketplace-csv-v1", "text/csv")
    post(api, primary + "/marketplace/calculations", {
        "requestId": str(uuid4()), "bankAccountId": account["id"], "marketplace": marketplace["marketplace"],
        "merchant": marketplace["merchant"], "settlementKey": "historical", "businessCutoff": marketplace["cutoff"]
    })

    settings = {"origin": origin, "organization": primary_ids["Organization ID"],
                "other": secondary_ids["Organization ID"], "account": account["id"],
                "finance": finance, "auditor": auditor, "golden": golden}
    subprocess.run(["node", "src/web/tests/reporting.browser.mjs"], input=json.dumps(settings), text=True, check=True)


if __name__ == "__main__":
    main()
