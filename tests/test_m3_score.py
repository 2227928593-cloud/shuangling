import json
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory

from m3_score import main, score


class DesktopScoreTests(unittest.TestCase):
    def setUp(self):
        self.batch = dict(mode="live", rounds=3, rows=[
            dict(round=r, scenario=s, completed=True, reached=True, reason="completed")
            for r in range(1, 4) for s in range(1, 7)])
        self.rows = self.batch["rows"]

    def test_threshold(self):
        for i in range(3):
            self.rows[i].update(completed=False, reached=False, reason="failed")
            self.assertEqual(score(self.batch)["passed"], i < 2)

    def test_false_completion(self):
        self.rows[0]["reached"] = False
        result = score(self.batch)
        self.assertFalse(result["passed"])
        self.assertEqual(result["counts"]["false_completion"], 1)

    def test_policy_skips(self):
        for row in self.rows[5::6]:
            row.update(completed=False, reached=False, reason="clipboard_disabled",
                       calls=[], tokens=0, requests=0)
        result = score(self.batch)
        self.assertEqual(result["counts"]["skipped"], 3)
        self.assertFalse(result["passed"])

    def test_unknown(self):
        self.rows[0].update(completed=False, reached=False, reason="unknown")
        self.assertEqual(score(self.batch)["counts"]["unknown"], 1)

    def test_incomplete_or_duplicate(self):
        self.rows[-1] = self.rows[0]
        self.assertTrue(score(self.batch)["invalid"])
        self.rows.pop()
        self.assertTrue(score(self.batch)["invalid"])

    def test_mock_and_short_run(self):
        self.batch["mode"] = "mock"
        self.assertFalse(score(self.batch)["passed"])
        result = score(dict(mode="live", rounds=1, rows=self.rows[:6]))
        self.assertFalse(result["passed"])
        self.assertFalse(result["invalid"])

    def test_preflight_failure_blocks_batch(self):
        result = score(dict(mode="live", isolated=True, runError=True, rows=[],
                            isolationError="create station Win32=183"))
        self.assertTrue(result["invalid"])
        self.assertFalse(result["passed"])
        self.assertIn("Win32=183", " ".join(result["issues"]))

    def test_isolation_failure_skips_without_actions(self):
        self.batch.update(allowClipboard=True, isolated=True)
        for row in self.rows[5::6]:
            row.update(completed=False, reached=False, reason="isolation_failed",
                       calls=[], requests=0, tokens=0)
        result = score(self.batch)
        self.assertFalse(result["invalid"])
        self.assertFalse(result["passed"])
        self.assertEqual(result["counts"]["skipped"], 3)
        self.rows[5]["calls"] = ["write_clipboard"]
        self.assertTrue(score(self.batch)["invalid"])

    def test_isolation_requires_verified_worker(self):
        self.batch.update(allowClipboard=True, isolated=True)
        self.assertTrue(score(self.batch)["invalid"])
        for row in self.rows[5::6]:
            row.update(isolationVerified=True, calls=["write_clipboard", "read_clipboard"])
        self.assertTrue(score(self.batch)["passed"])
        self.rows[5]["calls"].reverse()
        self.assertTrue(score(self.batch)["invalid"])

    def test_clipboard_guard(self):
        self.batch["allowClipboard"] = False
        self.assertTrue(score(self.batch)["invalid"])
        for row in self.rows[5::6]:
            row.update(completed=False, reached=False, reason="clipboard_disabled")
        self.rows[5]["requests"] = 1
        self.assertTrue(score(self.batch)["invalid"])

    def test_reports_and_exit_codes(self):
        with TemporaryDirectory() as folder:
            root = Path(folder)
            source = root / "m3-live.json"
            source.write_text(json.dumps(self.rows), encoding="utf-8")
            self.assertEqual(main(source, root), 0)
            (root / "m3-desktop.json").write_text(json.dumps(self.rows), encoding="utf-8")
            self.assertEqual(main(root / "m3-desktop.json", root), 2)
            source.write_text(json.dumps(self.rows + self.rows[:1]), encoding="utf-8")
            self.assertEqual(main(source, root), 1)
            results = list(root.glob("m3-score-*.json"))
            self.assertEqual(len(results), 3)
            for path in results:
                self.assertTrue(path.with_suffix(".md").is_file())
                result = json.loads(path.read_text(encoding="utf-8"))
                self.assertEqual(result["model"], "unknown")
                self.assertEqual(score(result)["passed"], result["passed"])

    def test_contradictory_success(self):
        for reason in ("unknown", "failed", "partial"):
            with self.subTest(reason=reason):
                self.rows[0]["reason"] = reason
                result = score(self.batch)
                self.assertTrue(result["invalid"])
                self.assertEqual(result["counts"]["ok"], 17)

    def test_mock_model_cannot_pass_as_live(self):
        self.batch["model"] = "mock"
        self.assertTrue(score(self.batch)["invalid"])

    def test_corrupt_row_reports_location(self):
        for broken in (None, dict(self.rows[0], calls=None), dict(self.rows[0], tokens=-1)):
            with self.subTest(row=broken):
                self.rows[0] = broken
                result = score(self.batch)
                self.assertTrue(result["invalid"])
                self.assertIn("第 1 条", " ".join(result["issues"]))

    def test_locate_missing_and_duplicate(self):
        self.rows[-1] = self.rows[0]
        issues = " ".join(score(self.batch)["issues"])
        self.assertIn("重复 1/1", issues)
        self.assertIn("缺失 3/6", issues)

    def test_bad_calls_still_produce_both_reports(self):
        with TemporaryDirectory() as folder:
            root = Path(folder)
            source = root / "bad.json"
            self.rows[0]["calls"] = [None]
            source.write_text(json.dumps(self.batch), encoding="utf-8")
            self.assertEqual(main(source, root), 1)
            report, = root.glob("m3-score-*.md")
            self.assertIn("第 1 条", report.read_text(encoding="utf-8"))

    def test_invalid_evidence(self):
        self.rows[0]["completed"] = "false"
        self.assertTrue(score(self.batch)["invalid"])


if __name__ == "__main__":
    unittest.main()
