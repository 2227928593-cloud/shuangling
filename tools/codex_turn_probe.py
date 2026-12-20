"""M4.7 read-only Codex turn probe and desktop worker."""
import argparse
import base64
import ntpath
import re
import sqlite3
import sys
import time
from contextlib import closing, contextmanager
from dataclasses import dataclass
from pathlib import Path

END = {"completed": "本轮已结束，请核对结果", "failed": "本轮失败", "interrupted": "本轮中断"}
FIELDS = {
    "threads": ("state_5.sqlite", {"id", "cwd", "archived", "agent_role", "attached_thread_parent_id"}, ["id"]),
    "thread_turns": ("thread_history_1.sqlite", {"thread_id", "turn_id", "root_turn_id", "started_at",
                                               "completed_at", "status"}, ["thread_id", "turn_id"]),
}


class Incompatible(Exception):
    pass


@contextmanager
def reader(folder, table):
    name, columns, key = FIELDS[table]
    uri = (folder / name).as_uri() + "?mode=ro"
    with closing(sqlite3.connect(uri, uri=True, timeout=0.25)) as db:
        db.execute("PRAGMA query_only=ON")
        db.execute("PRAGMA trusted_schema=OFF")
        info = db.execute(f"PRAGMA table_info({table})").fetchall()
        if not columns <= {r[1] for r in info} or [
            r[1] for r in sorted(info, key=lambda r: r[5]) if r[5]
        ] != key:
            raise Incompatible
        yield db


def normalize(path):
    path = path.replace("/", "\\")
    if path.lower().startswith("\\\\?\\unc\\"):
        path = "\\\\" + path[8:]
    return ntpath.normcase(ntpath.normpath(path.removeprefix("\\\\?\\")))


@dataclass(frozen=True)
class Target:
    thread: str
    turn: str
    start: int


def candidates(folder, project):
    with reader(folder, "threads") as db:
        ids = [tid for tid, cwd in db.execute(
            "SELECT id,cwd FROM threads WHERE archived=0 AND agent_role IS NULL "
            "AND attached_thread_parent_id IS NULL"
        ) if cwd and normalize(cwd) == normalize(project)]
    with reader(folder, "thread_turns") as db:
        return [Target(tid, turn, start) for tid in ids for turn, start in db.execute(
            "SELECT turn_id,started_at FROM thread_turns WHERE thread_id=? AND root_turn_id=turn_id "
            "AND status='inProgress' AND completed_at IS NULL", (tid,)
        ) if type(start) is int and 0 < start <= time.time()
                and all(isinstance(x, str) and re.fullmatch(r"[\da-fA-F-]{16,64}", x) for x in (tid, turn))]


def labels(items):
    for n in range(8, 65, 4):
        names = [(t.thread[:n], t.turn[:n]) for t in items]
        if len(set(names)) == len(items):
            return names
    raise Incompatible


def read(folder, target):
    with reader(folder, "thread_turns") as db:
        return db.execute("SELECT status,started_at,completed_at FROM thread_turns "
                          "WHERE thread_id=? AND turn_id=?", (target.thread, target.turn)).fetchone()


class Probe:
    def __init__(self):
        self.stop()

    def stop(self):
        self.token = self.target = self.pending = self.error_at = self.paused = None

    def bind(self, folder, target):
        self.stop()
        if read(folder, target) != ("inProgress", target.start, None):
            raise Incompatible
        self.target = target
        self.token = object()
        return self.token

    def pause(self, now):
        if self.token and self.paused is None:
            self.paused = now
            self.pending = self.token = None

    def resume(self, now):
        if self.paused is not None:
            if self.error_at is not None:
                self.error_at += now - self.paused
            self.paused = None
            self.token = object()
        return self.token

    def finish(self, result):
        self.stop()
        return result

    def accept(self, token, row, now, wall):
        if token is None or token is not self.token:
            return
        if self.error_at is not None and now - self.error_at >= 16:
            return self.finish("unavailable")
        if row:
            status, started, ended = row
            if started != self.target.start:
                return self.finish("changed")
            if status == "inProgress" and ended is None:
                self.error_at = self.pending = None
                return
            if status in END and type(ended) is int and started <= ended <= wall:
                self.error_at = None
                if self.pending == row:
                    return self.finish(status)
                self.pending = row
                return
        self.pending = None
        if self.error_at is None:
            self.error_at = now

    def tick(self, folder):
        token, target = self.token, self.target
        if token is None:
            return
        try:
            row = read(folder, target)
        except Incompatible:
            if token is self.token:
                return self.finish("changed")
            return
        except sqlite3.Error:
            row = None
        return self.accept(token, row, time.monotonic(), time.time())


def desktop(folder):
    # Only display labels and state codes cross back to WPF. IDs stay in this process.
    project = base64.b64decode(input().lstrip("\ufeff"), validate=True).decode("utf-8")
    items = candidates(folder, project)
    names = []
    for item, (thread, turn) in zip(items, labels(items)):
        age = int(time.time() - item.start)
        start = time.strftime("%m-%d %H:%M:%S", time.localtime(item.start))
        names.append(f"{start}  ·  {age//60}分{age%60}秒  ·  {thread} / {turn}"
                     + ("  长时间运行，待核实" if age >= 86400 else ""))
    print("\t".join(names), flush=True)
    if not items:
        return
    index = int(input())
    if not 0 <= index < len(items) or items[index] not in candidates(folder, project):
        raise Incompatible
    target = items[index]
    probe = Probe()
    probe.bind(folder, target)
    print("bound", flush=True)
    for line in sys.stdin:
        command = line.strip()
        if command.startswith("resume "):
            # A terminal reply may have crossed a pause and been discarded by WPF.
            if probe.target is None:
                probe.target, probe.token = target, object()
            now = time.monotonic()
            probe.pause(now - int(command.split()[1]) / 1000)
            probe.resume(now)
        elif command != "tick" or probe.token is None:
            return
        result = probe.tick(folder)
        print(result or ("retry" if probe.error_at is not None else "running"), flush=True)


def main():
    if sys.argv[1:] == ["--desktop"]:
        return desktop(Path.home() / ".codex")
    parser = argparse.ArgumentParser()
    parser.add_argument("project", type=Path)
    parser.add_argument("--list", action="store_true")
    args = parser.parse_args()
    folder = Path.home() / ".codex"
    project = str(args.project.absolute())
    items = candidates(folder, project)
    print("进行中的主轮次", len(items))
    for i, (item, name) in enumerate(zip(items, labels(items)), 1):
        age = int(time.time() - item.start)
        print(i, *name, time.strftime("%m-%d %H:%M:%S", time.localtime(item.start)),
              age, "秒", "长时间运行，待核实" if age >= 86400 else "")
    if args.list or not items:
        return
    choice = input("选择已核实的序号，无法辨认请直接回车退出：").strip()
    if choice not in {str(i+1) for i in range(len(items))}:
        return
    target = items[int(choice)-1]
    if target not in candidates(folder, project):
        raise Incompatible
    probe = Probe()
    probe.bind(folder, target)
    print("已绑定，Ctrl+C 停止。仅验证本地记录。", flush=True)
    while probe.token:
        before = time.monotonic()
        retrying = probe.error_at is not None
        result = probe.tick(folder)
        if result:
            print(time.strftime("%H:%M:%S"), END.get(result, "无法确认原轮次，已停止"), result)
            return 0 if result in END else 1
        if not retrying and probe.error_at is not None:
            print("暂时无法确认任务状态，16 秒内仅复查原轮次。", flush=True)
        if probe.pending:
            print("首次观察到候选终态", time.strftime("%H:%M:%S"), probe.pending[0],
                  "距库内结束时间约 %.1f 秒" % (time.time()-probe.pending[2]), flush=True)
        time.sleep(max(0, 2 - (time.monotonic() - before)))


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except (sqlite3.Error, OSError, Incompatible):
        raise SystemExit("记录不可用、结构或轮次已变化，已停止。")
    except (KeyboardInterrupt, EOFError):
        print("已停止。")
