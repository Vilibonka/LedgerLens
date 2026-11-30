"""Measure bank import, production snapshot capture, reconciliation and review on disposable Compose."""

import argparse
import hashlib
import json
import math
from pathlib import Path
import statistics
import subprocess
import sys
import tempfile
from time import perf_counter_ns, sleep
from uuid import NAMESPACE_URL, uuid4, uuid5

sys.dont_write_bytecode = True
from imports import Api, compose, provision

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "tools"))
from generate_import_fixtures import ACCOUNT, SOURCE, bank_csv, invoice


CUTOFF = "2026-11-30"
PAYER = "VKN:0000000001"


def time_call(work):
    start = perf_counter_ns()
    value = work()
    return (perf_counter_ns() - start) / 1_000_000, value


def summary(readings):
    ordered = sorted(readings)
    return {"medianMs": statistics.median(readings), "p95Ms": ordered[math.ceil(len(ordered) * .95) - 1],
            "minMs": ordered[0], "maxMs": ordered[-1], "readingsMs": readings}


def login(client, credentials):
    try:
        client.login(credentials)
    except AssertionError as error:
        if not str(error).endswith("returned 429, expected 204"):
            raise
        print("Waiting for the existing login window to reset outside the measured workload.", file=sys.stderr, flush=True)
        sleep(60)
        client.login(credentials)


def workspace(origin, identities):
    owner, identifiers = provision(True, "Synthetic M8 benchmark")
    organization = identifiers["Organization ID"]
    base = "/organizations/" + organization
    administrator = Api(origin)
    login(administrator, owner)
    for role, (user, _) in identities.items():
        administrator.request(base + "/members/" + user, method="PUT",
                              body=json.dumps({"role": role}).encode(), protect=True, expected=204)
    account = administrator.json(base + "/bank-accounts", method="POST", protect=True, expected=201,
                                 body=json.dumps({"source": SOURCE, "externalKey": ACCOUNT,
                                                  "displayName": "M8 synthetic benchmark"}).encode())
    return organization, account["id"]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--samples", type=int, default=7, choices=range(3, 11), metavar="3..10")
    parser.add_argument("--warmups", type=int, default=2, choices=range(1, 4), metavar="1..3")
    args = parser.parse_args()
    port = compose("port", "app", "8080", check=True).stdout.strip()
    assert port.startswith("127.0.0.1:"), "Use a disposable loopback Compose instance."
    origin = "http://" + port
    numbers = [f"BEN2026{index:09d}" for index in range(1, 4)]
    invoices = [invoice(number, uuid5(NAMESPACE_URL, "ledgerlens.synthetic/benchmark/" + number), amount).encode()
                for number, amount in zip(numbers, (4_000, 6_000, 2_500))]
    rows = [
        [ACCOUNT, "splittable", "2026-11-04", "100,00", "TRY", "", PAYER, "Synthetic split"],
        [ACCOUNT, "automatic", "2026-11-04", "25,00", "TRY", numbers[2], PAYER, "Synthetic exact credit"],
    ]
    rows.extend([ACCOUNT, f"unmatched-{row:04}", "2026-11-04", f"19,{row % 100:02d}", "TRY",
                 "", "", "Synthetic unmatched credit"] for row in range(995))
    data = bank_csv(rows)
    times = {key: [] for key in ("bankPreview", "bankConfirm", "reconciliation", "reviewedAllocation")}
    capture = None
    identities = {}
    for role in ("FinanceAnalyst", "Reviewer"):
        credentials, user = provision(False)
        client = Api(origin)
        login(client, credentials)
        identities[role] = user["User ID"], client
    analyst = identities["FinanceAnalyst"][1]
    reviewer = identities["Reviewer"][1]
    for sample in range(args.warmups + args.samples):
        organization, account = workspace(origin, identities)
        base = "/organizations/" + organization
        for xml in invoices:
            preview = analyst.json(base + "/imports/previews?format=ubl-tr-xml", method="POST", body=xml,
                                   media="application/xml", protect=True)
            assert preview["accepted"] == 1
            receipt = analyst.json(base + "/imports/previews/" + preview["previewId"] + "/confirm",
                                   method="POST", protect=True)
            assert receipt["inserted"] == 1

        preview_ms, preview = time_call(lambda: analyst.json(
            base + "/imports/previews?format=bank-csv-v1&source=" + SOURCE, method="POST",
            body=data, media="text/csv", protect=True))
        assert preview["accepted"] == len(rows)
        confirm_ms, receipt = time_call(lambda: analyst.json(
            base + "/imports/previews/" + preview["previewId"] + "/confirm", method="POST", protect=True))
        assert receipt["inserted"] == len(rows)

        if sample == 0:
            with tempfile.TemporaryDirectory(prefix="ledgerlens-capture-") as directory:
                config = Path(directory) / "capture.json"
                config.write_text(json.dumps({"organizationId": organization, "bankAccountId": account, "cutoff": CUTOFF,
                                              "warmups": args.warmups, "samples": args.samples}), encoding="utf-8")
                assembly = "tools/LedgerLens.Benchmarks/bin/Release/net10.0/LedgerLens.Benchmarks.dll"
                capture = json.loads(subprocess.check_output(["dotnet", assembly, "capture", str(config)], text=True))
                assert all(item["invoices"] == len(invoices) and item["transactions"] == len(rows) for item in capture["readings"])

        runs = base + "/reconciliation/runs"
        request = json.dumps({"bankAccountId": account, "cutoff": CUTOFF, "requestId": str(uuid4())}).encode()
        run_ms, run = time_call(lambda: analyst.json(runs, method="POST", body=request, protect=True, expected=201))
        assert run["allocations"] == 1
        investigations = base + "/reconciliation/investigations"
        candidates = reviewer.json(investigations + "?candidates=true")
        assert len(candidates) == 1
        path = investigations + "/" + candidates[0]["investigation"]["id"]
        detail = reviewer.json(path)
        evidence = detail["evidence"]
        assert len(evidence["subsetSearch"]["combinations"]) == 1
        lines = evidence["subsetSearch"]["combinations"][0]["lines"]
        assert [line["proposedMinor"] for line in lines] == ["4000", "6000"]
        decision = {"requestId": str(uuid4()), "action": "Allocate", "reason": "Independently defined synthetic remittance.",
                    "runId": run["id"], "caseVersion": detail["investigation"]["version"],
                    "financialRevision": detail["financialRevision"],
                    "postings": [{"transactionId": evidence["transactionId"], "invoiceId": line["invoiceId"],
                                  "amountMinor": line["proposedMinor"]} for line in lines]}
        review_ms, result = time_call(lambda: reviewer.json(path + "/decisions", method="POST",
                                                            body=json.dumps(decision).encode(), protect=True))
        assert [posting["amountMinor"] for posting in result["details"]["postings"]] == ["4000", "6000"]
        assert reviewer.json(path)["current"]["payments"][0]["availableMinor"] == "0"

        if sample >= args.warmups:
            times["bankPreview"].append(preview_ms)
            times["bankConfirm"].append(confirm_ms)
            times["reconciliation"].append(run_ms)
            times["reviewedAllocation"].append(review_ms)

    methods = {key: summary(readings) for key, readings in times.items()}
    methods["bankImportRowsPerSecond"] = 1_000 * len(rows) / statistics.median(
        [preview + confirm for preview, confirm in zip(times["bankPreview"], times["bankConfirm"])])
    print(json.dumps({"warmups": args.warmups, "samples": args.samples, "invoices": len(invoices), "bankRows": len(rows),
                      "sourceFingerprint": hashlib.sha256(b"".join(invoices) + data).hexdigest(), "http": methods,
                      "postgresCapture": capture, "captureSummary": {
                          key: summary([reading[key] for reading in capture["readings"]])
                          for key in ("captureMs", "serializeAndHashMs")
                      }}))


if __name__ == "__main__":
    main()
