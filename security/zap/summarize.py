"""Write a passive scan summary without HTTP messages, response bodies, or evidence values."""

from collections import Counter
import json
from pathlib import Path
import sys


def exchange_counts(archive, *, zap_export=False):
    entries = json.loads(archive.read_text(encoding="utf-8"))["log"]["entries"]
    # ZAP represents intermediate site-tree nodes as temporary entries without HTTP responses.
    if zap_export:
        entries = [entry for entry in entries
                   if (entry.get("_zapMessageType"), entry["response"]["status"]) != (0, 0)]
    return Counter((entry["request"]["method"], entry["request"]["url"], entry["response"]["status"])
                   for entry in entries)


def verified_import(recorded_archive, imported_archive):
    recorded = exchange_counts(recorded_archive)
    imported = exchange_counts(imported_archive, zap_export=True)
    if not recorded or recorded != imported:
        missing = sum((recorded - imported).values())
        extra = sum((imported - recorded).values())
        raise RuntimeError(f"ZAP history disagrees with the capture ({missing} missing, {extra} extra).")
    return imported.total()


def main(raw_report, recorded_archive, imported_archive, output):
    imported = verified_import(recorded_archive, imported_archive)
    report = json.loads(raw_report.read_text(encoding="utf-8"))
    sites = report["site"]
    if len(sites) != 1:
        raise RuntimeError("Expected exactly one imported LedgerLens site in the ZAP report.")
    alerts = [
        {"id": alert["pluginid"], "name": alert["name"], "risk": int(alert["riskcode"]),
         "cwe": alert["cweid"], "count": len(alert["instances"])}
        for alert in sites[0]["alerts"]
    ]
    summary = {"version": report["@version"], "importedExchanges": imported, "alerts": alerts}
    output.write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    print(f"ZAP {report['@version']}: {imported} verified exchanges, {len(alerts)} passive alert types.")
    return int(any(alert["risk"] >= 3 for alert in alerts))


if __name__ == "__main__":
    sys.exit(main(*(Path(argument) for argument in sys.argv[1:])))
