"""Verify the passive recorder's boundary, redaction and attachment checks."""

import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import MagicMock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "security" / "zap"))
from capture import Journey, MAX_BODY_BYTES, MAX_MESSAGES
from summarize import verified_import


class PassiveCaptureTests(unittest.TestCase):
    def fixture_response(self, connection, payload, headers):
        response = MagicMock(status=200, reason="OK")
        response.read.return_value = payload
        response.getheaders.return_value = list(headers.items())
        response.getheader.side_effect = headers.get
        connection.return_value.getresponse.return_value.__enter__.return_value = response

    @patch("capture.HTTPConnection")
    def test_rejects_targets_outside_the_capture_paths_and_stops_at_the_limit(self, connection):
        journey = Journey(8080, [], [], "Auditor")
        for path in ("https://example.test/", "//example.test/", "/api/v1/../health/live"):
            with self.subTest(path=path), self.assertRaisesRegex(ValueError, "capture scope"):
                journey.request(path)
        with self.assertRaisesRegex(ValueError, "capture body limit"):
            journey.request("/api/v1/auth/logout", method="POST", protected=True, body=b"x" * (MAX_BODY_BYTES + 1))
        journey.archive.extend({} for _ in range(MAX_MESSAGES - 1))
        with self.assertRaisesRegex(ValueError, "request limit"):
            journey.request("/api/v1/auth/logout", method="POST", protected=True)
        connection.assert_not_called()

    @patch("capture.sleep")
    @patch("capture.HTTPConnection")
    def test_archives_cookie_attributes_and_omits_the_cookie_and_csrf_values(self, connection, _sleep):
        self.fixture_response(connection, b'{"token":"synthetic-response-token"}', {
            "Set-Cookie": "Antiforgery=synthetic-cookie-value; path=/; httponly; samesite=strict",
            "Cache-Control": "no-store",
            "Content-Type": "application/json",
        })
        journey = Journey(8080, [], [], "Auditor")
        journey.cookies["Session"] = "synthetic-session-value"

        self.assertEqual("synthetic-response-token", journey.csrf())
        connection.assert_called_once_with("127.0.0.1", 8080, timeout=6)
        archive = json.dumps(journey.archive)
        for value in ("synthetic-response-token", "synthetic-cookie-value", "synthetic-session-value"):
            self.assertNotIn(value, archive)
        self.assertIn("Antiforgery=[omitted]; path=/; httponly; samesite=strict", archive)

    @patch("capture.sleep")
    @patch("capture.HTTPConnection")
    def test_omits_mfa_provisioning_and_recovery_material(self, connection, _sleep):
        journey = Journey(8080, [], [], "Auditor")
        headers = {"Cache-Control": "no-store", "Content-Type": "application/json"}
        for path, method, payload, body in (
            ("status", "GET", b'{"key":"synthetic-totp-key","uri":"synthetic-uri"}', None),
            ("complete", "POST", b'{"recoveryCodes":["synthetic-recovery-code"]}', {"code": "fixture-code"}),
        ):
            self.fixture_response(connection, payload, headers)
            self.assertEqual(payload, journey.request("/api/v1/auth/mfa/" + path, method=method, body=body))
        archive = json.dumps(journey.archive)
        for value in ("synthetic-totp-key", "synthetic-uri", "synthetic-recovery-code", "fixture-code"):
            self.assertNotIn(value, archive)

    @patch("capture.sleep")
    @patch("capture.HTTPConnection")
    def test_requires_no_store_and_attachment_metadata_for_financial_downloads(self, connection, _sleep):
        expected = {
            "Cache-Control": "private, no-store",
            "Content-Disposition": 'attachment; filename="fixture.csv"',
            "Content-Type": "text/csv; charset=utf-8",
            "X-Content-Type-Options": "nosniff",
        }
        path = "/api/v1/organizations/fixture/reporting/invoices/export"
        for key in expected:
            with self.subTest(missing=key):
                headers = {name: value for name, value in expected.items() if name != key}
                self.fixture_response(connection, b"fixture", headers)
                journey = Journey(8080, [], [], "Auditor")
                with self.assertRaisesRegex(RuntimeError, "missing no-store|unexpected attachment headers"):
                    journey.request(path, attachment="text/csv")
                self.assertEqual([], journey.evidence)

        self.fixture_response(connection, b"fixture", expected)
        journey = Journey(8080, [], [], "Auditor")
        self.assertEqual(b"fixture", journey.request(path, attachment="text/csv"))
        self.assertTrue(journey.evidence[0]["attachment"])
        self.assertTrue(journey.evidence[0]["noStore"])

    def test_import_check_counts_http_exchanges_and_ignores_only_zap_site_nodes(self):
        entry = {"request": {"method": "POST", "url": "http://127.0.0.1:8080/api/v1/example"},
                 "response": {"status": 200}}
        site_node = {"_zapMessageType": 0,
                     "request": {"method": "GET", "url": "http://127.0.0.1:8080/api/v1"},
                     "response": {"status": 0}}
        with TemporaryDirectory() as directory:
            recorded = Path(directory) / "capture.har"
            imported = Path(directory) / "imported.har"
            recorded.write_text(json.dumps({"log": {"entries": [entry, entry]}}), encoding="utf-8")
            imported.write_text(json.dumps({"log": {"entries": [entry, site_node]}}), encoding="utf-8")
            with self.assertRaisesRegex(RuntimeError, "1 missing, 0 extra"):
                verified_import(recorded, imported)
            imported.write_text(json.dumps({"log": {"entries": [entry, site_node, entry]}}), encoding="utf-8")
            self.assertEqual(2, verified_import(recorded, imported))
            unexpected = {**site_node, "response": {"status": 200}}
            imported.write_text(json.dumps({"log": {"entries": [entry, site_node, entry, unexpected]}}),
                                encoding="utf-8")
            with self.assertRaisesRegex(RuntimeError, "0 missing, 1 extra"):
                verified_import(recorded, imported)


if __name__ == "__main__":
    unittest.main()
