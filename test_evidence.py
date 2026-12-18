"""Check frozen live-run evidence and independently reject subtle data corruptions."""

from copy import deepcopy
from hashlib import sha256
import json
import unittest

from run_demo import EXPECTED_LINES, RECEIPTS, ROOT, audit_db


def packaged():
    return json.loads((ROOT / "evidence/result.json").read_bytes())


def known_database():
    lines = [
        {"invoice_key": key, "receipt_key": batch, "label": label, "cents": cents}
        for key, batch, label, cents in EXPECTED_LINES
    ]
    receipts = []
    for key, (name, cents) in sorted(RECEIPTS.items()):
        source = (ROOT / "fixtures" / name).read_bytes()
        receipts.append({"receipt_key": key, "payload_hex": source.hex(), "sha256": sha256(source).hexdigest(),
                         "line_count": 2, "net_cents": cents})
    return {"lines": lines, "receipts": receipts,
            "outbox": [{"receipt_key": key, "event_name": "receipt.accepted"} for key in sorted(RECEIPTS)]}


class LedgerEvidence(unittest.TestCase):
    def test_live_receipt_net_key_and_byte_evidence(self):
        data = packaged()
        self.assertEqual(audit_db(known_database()), data["postgres_audit"])
        self.assertEqual(64122, data["postgres_audit"]["net_cents"])
        self.assertEqual(["000701", "000702", "000703", "000704", "000705", "000706"],
                         data["postgres_audit"]["invoice_keys"])
        self.assertEqual(3, data["postgres_audit"]["matching_payloads"])

    def test_concurrent_duplicates_waited_on_database(self):
        row = packaged()["observed"]["concurrent"]
        self.assertEqual([201, 200], row["statuses"])
        self.assertTrue(row["postgres_lock_observed"])
        self.assertTrue(row["no_partial_rows_visible"])
        self.assertTrue(row["equal_response_bodies"])
        self.assertEqual((1, 1), (row["committed_receipts"], row["committed_events"]))

    def test_lost_response_conflict_and_rollback_counts(self):
        data = packaged()["observed"]
        lost = data["lost_response"]
        self.assertTrue(lost["no_response_bytes"])
        self.assertEqual({"events": 1, "lines": 2, "receipts": 1}, lost["committed_before_retry"])
        self.assertEqual((200, 0), (lost["retry_status"], lost["extra_rows_on_retry"]))
        self.assertEqual({"status": 409, "same_parsed_rows": True, "extra_rows": 0, "reason": "request_key_bytes_differ"},
                         data["key_conflict"])
        rollback = data["rollback"]
        self.assertEqual((503, 201), (rollback["first_status"], rollback["retry_status"]))
        self.assertEqual({"events": 2, "lines": 4, "receipts": 2}, rollback["rows_after_failure"])
        self.assertEqual({"events": 3, "lines": 6, "receipts": 3}, rollback["receipt_line_event_counts"])

    def test_bad_line_endings_and_encoding_have_zero_effects(self):
        self.assertEqual(
            {"malformed_utf8": 422, "utf16_bom": 422, "bare_cr": 422, "duplicate_invoice": 409, "extra_rows": 0},
            packaged()["observed"]["negative_controls"],
        )

    def test_equal_total_disagreement_at_invoice_grain_is_rejected(self):
        snapshot = known_database()
        baseline = sum(row["cents"] for row in snapshot["lines"])
        first, second = snapshot["lines"][:2]
        first["cents"], second["cents"] = second["cents"], first["cents"]
        self.assertEqual(baseline, sum(row["cents"] for row in snapshot["lines"]))
        with self.assertRaisesRegex(RuntimeError, "line keys, Unicode labels or cents"):
            audit_db(snapshot)

    def test_normalized_lf_and_duplicate_outbox_are_rejected(self):
        snapshot = known_database()
        normalized = deepcopy(snapshot)
        source = next(row for row in normalized["receipts"] if row["receipt_key"] == "response-drop-07")
        original = bytes.fromhex(source["payload_hex"])
        alternate = original[3:].replace(b"\r\n", b"\n")
        self.assertEqual(original.decode("utf-8-sig").splitlines(), alternate.decode("utf-8").splitlines())
        source["payload_hex"] = alternate.hex()
        source["sha256"] = sha256(alternate).hexdigest()
        with self.assertRaisesRegex(RuntimeError, "did not preserve the fixture bytes"):
            audit_db(normalized)
        snapshot["outbox"].append(snapshot["outbox"][0])
        with self.assertRaisesRegex(RuntimeError, "committed outbox differs"):
            audit_db(snapshot)

    def test_exact_sources_and_loopback_cleanup(self):
        data = packaged()
        self.assertEqual(11, data["observed"]["requests"])
        self.assertTrue(data["observed"]["framework_runtime"].startswith("8."))
        self.assertIn("run_demo.py", data["source_sha256"])
        self.assertTrue(data["owned_resources_removed"])
        docker = data["runtime"]
        self.assertEqual((384, 1, 64, 0, "IPv4 loopback", True, True, True), tuple(docker[key] for key in
                         ("memory_cap_mib", "cpu_cap", "pid_cap", "host_mounts", "database_port_binding",
                          "private_bridge", "tmpfs_database", "read_only_root")))
        for name, digest in data["source_sha256"].items():
            self.assertEqual(digest, sha256((ROOT / name).read_bytes()).hexdigest())
        bundle = (ROOT / "evidence/result.js").read_text(encoding="utf-8")
        self.assertEqual(data, json.loads(bundle.removeprefix("window.LEDGER_EVIDENCE = ").removesuffix(";\n")))


if __name__ == "__main__":
    unittest.main()
