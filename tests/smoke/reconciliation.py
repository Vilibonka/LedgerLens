"""Verify the M4 golden reconciliation fixture against isolated local Compose."""

import argparse
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import uuid
import xml.etree.ElementTree as ET

sys.dont_write_bytecode = True
from imports import Api, compose, provision


def workspace(origin, golden):
    admin, ids = provision(True)
    finance, finance_ids = provision(False)
    auditor, auditor_ids = provision(False)
    organization = ids["Organization ID"]
    base = "/organizations/" + organization
    client = Api(origin)
    client.login(admin)
    for identity, role in ((finance_ids, "FinanceAnalyst"), (auditor_ids, "Auditor")):
        client.request(base + "/members/" + identity["User ID"], method="PUT",
                       body=json.dumps({"role": role}).encode(), protect=True, expected=204)
    account = client.json(base + "/bank-accounts", method="POST", body=json.dumps({
        "source": golden["bankSource"], "externalKey": golden["bankAccount"], "displayName": "Synthetic reconciliation account"
    }).encode(), protect=True, expected=201)
    return {"organization": organization, "account": account["id"], "finance": finance, "auditor": auditor}


def import_fixture(analyst, base, directory, source):
    for path in sorted(directory.iterdir()):
        csv = path.suffix == ".csv"
        query = "bank-csv-v1&source=" + source if csv else "ubl-tr-xml"
        preview = analyst.json(base + "/imports/previews?format=" + query, method="POST", body=path.read_bytes(),
                               media="text/csv" if csv else "application/xml", protect=True)
        assert preview["canConfirm"] and preview["accepted"] == (16 if csv else 1), path.name
        analyst.json(base + "/imports/previews/" + preview["previewId"] + "/confirm", method="POST", protect=True)


def verify_golden(origin, settings, other, directory, golden):
    base = "/organizations/" + settings["organization"]
    endpoint = base + "/reconciliation/runs"
    client = Api(origin)
    client.login(settings["finance"])
    import_fixture(client, base, directory, golden["bankSource"])
    body = {"bankAccountId": settings["account"], "cutoff": golden["cutoff"], "requestId": str(uuid.uuid4())}
    request = json.dumps(body).encode()
    run = client.json(endpoint, method="POST", body=request, protect=True, expected=201)
    assert run["allocations"] == golden["allocations"]
    assert client.json(endpoint, method="POST", body=request, protect=True)["id"] == run["id"]
    url = endpoint + "/" + run["id"]
    details = client.json(url)
    snapshot = details["snapshot"]
    payments = {entry["id"]: entry["externalKey"] for entry in snapshot["transactions"]}
    results = {payments[row["transactionId"]]: [row["status"], row["reason"], row["allocatedMinor"], row["availableAfter"]]
               for row in details["outcome"]["transactions"]}
    assert results == golden["transactions"]
    uuid_by_id = {value["id"]: value["sourceUuid"] for value in snapshot["invoices"]}
    actual_balances = {uuid_by_id[value["invoiceId"]]: value["outstandingAfter"] for value in details["outcome"]["invoices"]}
    matching_namespace = "{urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2}"
    for name, balance in golden["invoiceRemainders"].items():
        invoice = ET.parse(directory / f"reconciliation-{name}.xml")
        assert actual_balances[invoice.findtext(matching_namespace + "UUID")] == balance, name
    assert client.json(url + "/reproduce")["matchesStored"]

    body["requestId"] = str(uuid.uuid4())
    next_run = client.json(endpoint, method="POST", body=json.dumps(body).encode(), protect=True, expected=201)
    assert next_run["allocations"] == 0
    assert client.json(url) == details
    next_details = client.json(endpoint + "/" + next_run["id"])
    assert sum(row["reason"] == "AlreadyAllocated" for row in next_details["outcome"]["transactions"]) == golden["allocations"]

    body.update({"requestId": str(uuid.uuid4()), "cutoff": "2026-12-01"})
    last = client.json(endpoint, method="POST", body=json.dumps(body).encode(), protect=True, expected=201)
    assert last["allocations"] == 1
    body.update({"requestId": str(uuid.uuid4()), "bankAccountId": other["account"]})
    client.request(endpoint, method="POST", body=json.dumps(body).encode(), protect=True, expected=404)
    outsider = Api(origin)
    outsider.login(other["finance"])
    outsider.request(url, expected=404)

    auditor = Api(origin)
    auditor.login(settings["auditor"])
    assert auditor.json(url + "/reproduce")["matchesStored"]
    auditor.request(endpoint, method="POST", body=request, protect=True, expected=403)
    audits = [entry for entry in auditor.json(base + "/audit") if entry["action"] == "reconciliation.completed"]
    assert {entry["resourceId"] for entry in audits} == {run["id"], next_run["id"], last["id"]}
    print(f"Verified golden reconciliation: {len(results)} decisions, {len(actual_balances)} balances, retry, cutoff, audit, and organization boundaries.", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--browser", action="store_true")
    args = parser.parse_args()
    port = compose("port", "app", "8080", check=True).stdout.strip()
    assert port.startswith("127.0.0.1:"), "Use a disposable local Compose instance."
    origin = "http://" + port
    golden = json.loads(Path("tests/fixtures/reconciliation/expected.json").read_text(encoding="utf-8"))
    settings = workspace(origin, golden)
    other = workspace(origin, golden)
    with tempfile.TemporaryDirectory(prefix="ledgerlens-m4-fixtures-") as temp:
        target = Path(temp) / "data"
        subprocess.run([sys.executable, "tools/generate_import_fixtures.py", "--suite", "reconciliation",
                        "--seed", "42", "--output", str(target)], check=True)
        verify_golden(origin, settings, other, target, golden)
        if args.browser:
            browser_settings = {**other, "origin": origin, "directory": str(target),
                                "source": golden["bankSource"], "cutoff": golden["cutoff"]}
            subprocess.run(["node", "src/web/tests/reconciliation.browser.mjs"],
                           text=True, input=json.dumps(browser_settings), check=True)


if __name__ == "__main__":
    main()
