"""Cross-process boundaries, independent goal checks and note retrieval."""
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from planner import retrieve, semantic
from task_state import journal


class RecoveryTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.path = Path(folder.name) / "test.sqlite"
        self.state = dict(id="fixture", profile="alice", goal="查看电量，然后等待", revision=0)
        self.send("start")

    def send(self, event, **data):
        self.state = journal(dict(self.state, event=event, **data), self.path)

    def pending(self, profile="alice"):
        return journal(dict(event="list", profile=profile), self.path)

    def submit(self, name, read=True):
        self.send("approval", tool=name)
        self.send("submit", tool=name, readOnly=read)

    def receipt(self):
        self.send("receipt", reason="completed", ms=123, tokens=42)

    def test_submitted_is_not_resumable(self):
        self.submit("write_text_note", False)
        self.assertEqual(self.pending(), [])
        with self.assertRaises(ValueError):
            self.send("resume")
        self.send("close", reason="cancelled")
        self.assertEqual(self.state["phase"], "unknown")

    def test_reapproval_and_no_second_write(self):
        self.send("approval", tool="write_text_note")
        self.assertEqual(self.pending("bob"), [])
        old = self.pending()[0]
        self.send("resume")
        with self.assertRaises(ValueError):
            journal(dict(old, event="resume"), self.path)
        with self.assertRaises(ValueError):
            self.send("submit", tool="write_text_note", readOnly=False)
        self.submit("write_text_note", False)
        self.receipt()
        self.send("pause")
        self.send("resume")
        self.submit("write_text_note", False)
        self.assertEqual(self.state["phase"], "unknown")

    def test_ordered_goal(self):
        for tool in ("system_status", "wait"):
            self.submit(tool)
            self.receipt()
        self.send("finish", verified=True, ms=10, tokens=7)
        self.assertEqual(self.state["phase"], "completed")
        self.assertEqual(self.state["steps"][1]["tokens"], 42)
        self.assertEqual(self.pending(), [])

    def test_missing_goal(self):
        self.submit("wait")
        self.receipt()
        self.send("finish", verified=True, ms=10)
        self.assertEqual(self.state["phase"], "unknown")

    def test_semantic_and_offline_fallback(self):
        notes = ["每天练习写代码", "购物单：苹果"]
        if semantic.ROOT.is_dir():
            self.assertIsNotNone(semantic.load())
            self.assertEqual(retrieve("如何提高编程能力", notes), notes[:1])
        with patch.object(semantic, "rank", side_effect=OSError):
            self.assertEqual(retrieve("购物单", notes), notes[1:])


if __name__ == "__main__":
    unittest.main()
