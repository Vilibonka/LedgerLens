"""Run the synthetic marketplace golden scenarios in Chromium against local Compose."""

import json
from pathlib import Path
import subprocess
import sys
import tempfile

sys.dont_write_bytecode = True
from imports import Api, compose, provision


def main():
    port = compose("port", "app", "8080", check=True).stdout.strip()
    assert port.startswith("127.0.0.1:"), "Use an isolated local Compose instance."
    origin = "http://" + port
    golden = json.loads(Path("tests/fixtures/marketplace/expected.json").read_text(encoding="utf-8"))
    admin, identity = provision(True)
    organization = identity["Organization ID"]
    root = "/organizations/" + organization
    client = Api(origin)
    client.login(admin)
    settings = {"origin": origin, "organization": organization, "golden": golden, "Administrator": admin}
    for role in ("FinanceAnalyst", "Reviewer", "Auditor"):
        credentials, user = provision(False)
        client.request(root + "/members/" + user["User ID"], method="PUT", protect=True,
                       body=json.dumps({"role": role}).encode(), expected=204)
        settings[role] = credentials
    account = client.json(root + "/bank-accounts", method="POST", protect=True, expected=201,
                          body=json.dumps({"source": golden["bankSource"], "externalKey": golden["bankAccount"],
                                           "displayName": "Synthetic marketplace account"}).encode())
    with tempfile.TemporaryDirectory(prefix="ledgerlens-m6-demo-") as directory:
        subprocess.run([sys.executable, "tools/generate_import_fixtures.py", "--suite", "marketplace",
                        "--seed", "42", "--output", directory], check=True)
        subprocess.run(["node", "src/web/tests/marketplace.browser.mjs"], text=True, check=True,
                       input=json.dumps({**settings, "directory": directory, "account": account["id"]}))


if __name__ == "__main__":
    main()
