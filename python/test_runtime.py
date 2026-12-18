"""Cross-process boundaries, independent goal checks and note retrieval."""
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from planner import retrieve, semantic
from task_state import journal, verify


class EvidenceTests(unittest.TestCase):
    def check_goal(self, goal, tools, expected):
        record = dict(goal=goal, steps=[dict(tool=t, result="completed") for t in tools])
        result = verify(dict(record=record, request=dict(verified=True)))
        self.assertEqual(result["record"]["phase"], expected)

    def test_instructions_and_actions(self):
        self.check_goal("查看进程。如果查询暂时失败请重试。", ["list_processes"], "completed")
        self.check_goal("查看电量，然后等待，最后告诉我电量百分比。", ["system_status", "wait"], "completed")
        self.check_goal("查看电量，然后等待，最后告诉我当前时间。", ["system_status", "wait"], "unknown")
        self.check_goal("查看进程。然后发送邮件。", ["list_processes"], "unknown")

    def test_combined_goals(self):
        for goal in ("输入 hello 并保存", "填入 hello 后点击保存按钮", "键入 hello，接着保存"):
            self.check_goal(goal, ["ui_type"], "unknown")
            self.check_goal(goal, ["ui_click", "ui_type"], "unknown")
            self.check_goal(goal, ["ui_type", "ui_click"], "completed")
        self.check_goal("切换到 Atlas 并最大化", ["maximize_window", "focus_window"], "unknown")
        self.check_goal("查询内存最高的进程", ["system_resources"], "unknown")

    def test_distinct_actions(self):
        self.check_goal("输入 hello，然后点击保存按钮", ["ui_type", "ui_click"], "completed")
        self.check_goal("输入 hello，然后点击保存按钮", ["ui_click", "ui_type"], "unknown")
        self.check_goal("写入剪贴板，然后读回剪贴板", ["read_clipboard"] * 2, "unknown")
        self.check_goal("写入剪贴板，然后读回剪贴板", ["write_clipboard"] * 2, "unknown")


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

    def test_missing_target_budget(self):
        for expected in ("ready", "ready", "failed"):
            self.send("unavailable")
            self.assertEqual(self.state["phase"], expected)
        self.assertEqual(self.state["steps"], [])
        self.assertFalse(self.pending())

    def test_partial_after_successful_write(self):
        self.submit("ui_type", False)
        self.receipt()
        self.submit("ui_click", False)
        self.send("receipt", reason="failed", ms=1)
        self.assertEqual(self.state["phase"], "partial")
        self.assertFalse(self.pending())

    def test_denial_is_terminal(self):
        self.send("approval", tool="ui_type")
        self.send("close", reason="user_denied")
        self.assertEqual(self.state["phase"], "denied")
        self.assertFalse(self.pending())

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

    def test_deleted_note_never_reappears(self):
        sentinel = "M5_DELETED_SENTINEL"
        notes = [f"{sentinel} 练习钢琴", "日常待办"]
        with patch.object(semantic, "rank", side_effect=lambda g, ns: [0.95 if sentinel in n else 0.1 for n in ns]):
            self.assertEqual(retrieve("练习钢琴", notes), [notes[0]])
            remaining = [n for n in notes if sentinel not in n]
            self.assertEqual(retrieve("练习钢琴", remaining), [])
        with patch.object(semantic, "rank", side_effect=OSError):
            self.assertEqual(retrieve(sentinel, notes), [notes[0]])
            remaining = [n for n in notes if sentinel not in n]
            self.assertEqual(retrieve(sentinel, remaining), [])
        self.assertEqual(semantic.load.cache_info().maxsize, 1)


if __name__ == "__main__":
    unittest.main()
