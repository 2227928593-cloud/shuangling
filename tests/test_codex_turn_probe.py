import base64
import io
import sqlite3
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))
import codex_turn_probe as watch


class TurnTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.folder = Path(temp.name)
        self.a = watch.Target("a"*16, "b"*16, 10)
        self.b = watch.Target("a"*15+"1", "b"*15+"1", 11)
        self.project = "D:/project"
        self.state = sqlite3.connect(self.folder / "state_5.sqlite")
        self.addCleanup(self.state.close)
        self.db = sqlite3.connect(self.folder / "thread_history_1.sqlite")
        self.addCleanup(self.db.close)
        self.state.execute("CREATE TABLE threads(id TEXT PRIMARY KEY,cwd,archived,agent_role,attached_thread_parent_id)")
        self.db.execute("CREATE TABLE thread_turns(thread_id,turn_id,root_turn_id,started_at,completed_at,status,"
                        "PRIMARY KEY(thread_id,turn_id))")
        for t in self.a, self.b:
            self.state.execute("INSERT INTO threads VALUES(?,?,0,NULL,NULL)", (t.thread, r"\\?\d:\PROJECT\\"))
            self.insert(t)
        self.state.commit()
        self.probe = watch.Probe()
        self.key = self.probe.bind(self.folder, self.a)

    def insert(self, t):
        self.db.execute("INSERT INTO thread_turns VALUES(?,?,?,?,NULL,'inProgress')",
                        (t.thread, t.turn, t.turn, t.start))
        self.db.commit()

    def test_selection(self):
        def items():
            return watch.candidates(self.folder, self.project)
        self.assertCountEqual(items(), [self.a, self.b])
        self.assertEqual(len(set(watch.labels(items()))), 2)
        self.assertEqual(watch.candidates(self.folder, "d:/project2"), [])
        for field, value in [("archived", 1), ("agent_role", "worker"), ("attached_thread_parent_id", "x")]:
            with self.state:
                self.state.execute(f"UPDATE threads SET {field}=? WHERE id=?", (value, self.b.thread))
            self.assertEqual(items(), [self.a])
            with self.state:
                self.state.execute(f"UPDATE threads SET {field}=? WHERE id=?", (0 if field=="archived" else None, self.b.thread))
        with self.db:
            self.db.execute("UPDATE thread_turns SET root_turn_id='other' WHERE thread_id=?", (self.b.thread,))
        self.assertEqual(items(), [self.a])

    def test_explicit_selection_only(self):
        with patch.object(Path, "home", return_value=self.folder.parent), \
                patch.object(watch, "candidates", return_value=[self.a]), \
                patch.object(sys, "argv", ["probe", "."]), \
                patch("builtins.input", return_value=""), patch("builtins.print") as output, \
                patch.object(watch.Probe, "bind") as bind:
            watch.main()
            bind.assert_not_called()
            self.assertIn("待核实", str(output.call_args_list))

    def test_loss_resets_confirmation(self):
        row = ("completed", 10, 20)
        for n, sample in enumerate([row, None, row]):
            self.assertIsNone(self.probe.accept(self.key, sample, n*2, 30))
        self.assertEqual(self.probe.accept(self.key, row, 6, 30), "completed")

    def test_desktop_rechecks_original_after_discarded_terminal(self):
        project = base64.b64encode(self.project.encode()).decode()
        for state in ("failed", "interrupted", "completed"):
            with self.db:
                self.db.execute("UPDATE thread_turns SET status='inProgress',completed_at=NULL")
            def commands():
                with self.db:
                    self.db.execute("UPDATE thread_turns SET status=?,completed_at=30", (state,))
                yield from ["tick", "tick", "resume 5000", "tick"]
            with patch("builtins.input", side_effect=[project, "0"]), \
                    patch.object(sys, "stdin", commands()), \
                    patch.object(sys, "stdout", new_callable=io.StringIO) as out:
                watch.desktop(self.folder)
            lines = out.getvalue().splitlines()
            self.assertEqual(lines[1:], ["bound", "running", state, "running", state])

    def test_desktop_rejects_stale_selection(self):
        project = base64.b64encode(self.project.encode()).decode()
        def select():
            yield project
            with self.db:
                self.db.execute("UPDATE thread_turns SET status='completed',completed_at=30")
            yield "0"
        with patch("builtins.input", side_effect=select()), patch("builtins.print"):
            with self.assertRaises(watch.Incompatible):
                watch.desktop(self.folder)

    def test_wal_and_new_turn(self):
        self.assertEqual(self.db.execute("PRAGMA journal_mode=WAL").fetchone()[0], "wal")
        self.insert(watch.Target(self.a.thread, "c"*16, 30))
        with self.db:
            self.db.execute("UPDATE thread_turns SET status='failed',completed_at=50 WHERE turn_id<>?", (self.a.turn,))
        self.assertIsNone(self.probe.tick(self.folder))
        self.assertIsNone(self.probe.pending)
        with self.db:
            self.db.execute("UPDATE thread_turns SET status='completed',completed_at=40 WHERE turn_id=?", (self.a.turn,))
        self.assertIsNone(self.probe.tick(self.folder))
        self.assertEqual(self.probe.tick(self.folder), "completed")
        self.assertIsNone(self.probe.tick(self.folder))
        with self.assertRaises(watch.Incompatible):
            self.probe.bind(self.folder, self.a)

    def test_rebind_pause_stop(self):
        new = self.probe.bind(self.folder, self.b)
        self.assertIsNone(self.probe.accept(self.key, ("failed", 10, 20), 0, 30))
        self.probe.pause(1)
        self.assertIsNone(self.probe.tick(self.folder))
        key = self.probe.resume(99)
        end = ("interrupted", 11, 20)
        self.assertIsNone(self.probe.accept(new, end, 100, 110))
        self.assertIsNone(self.probe.accept(key, end, 102, 110))
        self.assertEqual(self.probe.accept(key, end, 104, 110), "interrupted")
        self.assertIsNone(self.probe.accept(key, end, 106, 110))

    def test_invalid_and_flapping(self):
        def send(row, n):
            return self.probe.accept(self.key, row, n, 100)
        failed = ("failed", 10, 20)
        for i, row in enumerate([failed, None, failed, ("completed",10,20), ("completed",10,9),
                                 ("completed",10,200), ("other",10,20), failed]):
            self.assertIsNone(send(row, i*2))
        self.assertEqual(send(failed, 16), "failed")

    def test_lock_and_timeout(self):
        self.db.execute("BEGIN EXCLUSIVE")
        with patch.object(watch.time, "monotonic", return_value=0):
            self.assertIsNone(self.probe.tick(self.folder))
        self.db.rollback()
        self.probe.pause(4)
        self.probe.resume(104)
        with patch.object(watch.time, "monotonic", return_value=116):
            self.assertEqual(self.probe.tick(self.folder), "unavailable")

    def test_structure_and_identity(self):
        self.assertEqual(self.probe.accept(self.key, ("completed", 12, 20), 0, 30), "changed")
        self.probe.bind(self.folder, self.a)
        self.db.execute("ALTER TABLE thread_turns DROP COLUMN completed_at")
        self.assertEqual(self.probe.tick(self.folder), "changed")

    def test_read_only(self):
        with watch.reader(self.folder, "thread_turns") as db:
            with self.assertRaises(sqlite3.OperationalError):
                db.execute("DELETE FROM thread_turns")
        with tempfile.TemporaryDirectory() as empty:
            with self.assertRaises(sqlite3.Error):
                watch.candidates(Path(empty), self.project)
            self.assertFalse(list(Path(empty).iterdir()))


if __name__ == "__main__":
    unittest.main()
