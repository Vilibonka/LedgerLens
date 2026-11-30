"""Verify the advisory gate with package inventories and incomplete reports."""

import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest


GATE = Path(__file__).resolve().parents[2] / "security" / "check-advisories.py"


class TrivyAdvisoryGateTests(unittest.TestCase):
    def test_rejects_an_invocation_without_reports(self):
        run = subprocess.run([sys.executable, str(GATE), "trivy"], capture_output=True, text=True, check=False)
        self.assertEqual(2, run.returncode, run.stderr)

    def test_requires_a_package_inventory_before_classifying_findings(self):
        packages = [{"Name": "synthetic-component", "Version": "1"}]
        cases = (
            ("missing results", "container_image", None, 2),
            ("configuration only", "filesystem", [{"Class": "config"}], 2),
            ("missing OS inventory", "container_image", [{"Class": "lang-pkgs", "Packages": packages}], 2),
            ("clean OS inventory", "container_image", [{"Class": "os-pkgs", "Packages": packages}], 0),
            ("clean language inventory", "filesystem", [{"Class": "lang-pkgs", "Packages": packages}], 0),
            (
                "high advisory", "container_image",
                [{"Class": "os-pkgs", "Packages": packages, "Vulnerabilities": [
                    {"Severity": "HIGH", "VulnerabilityID": "fixture-advisory"}
                ]}],
                1,
            ),
        )
        with TemporaryDirectory() as directory:
            report_file = Path(directory) / "report.json"
            for name, artifact_type, results, expected in cases:
                with self.subTest(name=name):
                    report = {"SchemaVersion": 2, "ArtifactName": "fixture", "ArtifactType": artifact_type}
                    if results is not None:
                        report["Results"] = results
                    report_file.write_text(json.dumps(report), encoding="utf-8")
                    run = subprocess.run(
                        [sys.executable, str(GATE), "trivy", str(report_file)],
                        capture_output=True,
                        text=True,
                        check=False,
                    )
                    self.assertEqual(expected, run.returncode, run.stderr or run.stdout)


if __name__ == "__main__":
    unittest.main()
