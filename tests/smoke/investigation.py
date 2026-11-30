"""Run an investigation Chromium journey on the local Compose application and PostgreSQL."""

import argparse
import json
from pathlib import Path
import subprocess
import sys
import tempfile

sys.dont_write_bytecode = True
from imports import Api, compose, provision


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--advanced", action="store_true")
    advanced = parser.parse_args().advanced
    port = compose("port", "app", "8080", check=True).stdout.strip()
    assert port.startswith("127.0.0.1:"), "Use an isolated local Compose instance."
    origin = "http://" + port
    golden = ({"bankSource": "demo-bank", "bankAccount": "synthetic-try", "cutoff": "2026-11-30"}
              if advanced else json.loads(Path("tests/fixtures/investigation/expected.json").read_text(encoding="utf-8")))
    admin, ids = provision(True)
    organization = ids["Organization ID"]
    base = "/organizations/" + organization
    client = Api(origin)
    client.login(admin)
    settings = {"origin": origin, "organization": organization, "golden": golden}
    for role in ("FinanceAnalyst", "Reviewer", "Auditor"):
        who, identity = provision(False)
        client.request(base + "/members/" + identity["User ID"], method="PUT",
                       body=json.dumps({"role": role}).encode(), protect=True, expected=204)
        settings[role] = who
    account = client.json(base + "/bank-accounts", method="POST", body=json.dumps({
        "source": golden["bankSource"], "externalKey": golden["bankAccount"], "displayName": "Synthetic investigation account",
    }).encode(), protect=True, expected=201)
    settings["account"] = account["id"]
    with tempfile.TemporaryDirectory(prefix="ledgerlens-investigation-") as temp:
        suite = "advanced" if advanced else "investigation"
        subprocess.run([sys.executable, "tools/generate_import_fixtures.py", "--suite", suite,
                        "--seed", "42", "--output", temp], check=True)
        subprocess.run(["node", f"src/web/tests/{suite}.browser.mjs"],
                       text=True, input=json.dumps({**settings, "directory": temp}), check=True)


if __name__ == "__main__":
    main()
