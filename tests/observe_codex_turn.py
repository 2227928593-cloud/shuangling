"""Bounded real desktop diagnostic. Explicitly select the current thread and start time."""
import ctypes
import os
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))
import codex_turn_probe as watch


def main():
    start, hwnd, pid = map(int, sys.argv[1:4])
    samples = int(sys.argv[4]) if len(sys.argv) == 5 else 90
    if not 1 <= samples <= 1200:
        raise SystemExit("expected 1 to 1200 samples")
    user = ctypes.windll.user32
    folder = Path.home() / ".codex"
    items = watch.candidates(folder, str(Path.cwd().parent))
    target, = [item for item in items if item.thread == os.environ["CODEX_THREAD_ID"]
               and item.start == start]
    probe = watch.Probe()
    probe.bind(folder, target)
    previous = None
    for index in range(samples):
        before = time.monotonic()
        owner = ctypes.c_ulong()
        user.GetWindowThreadProcessId(hwnd, ctypes.byref(owner))
        if owner.value != pid:
            raise SystemExit("window changed")
        fg = user.GetForegroundWindow()
        mode = ("unknown" if not fg else "minimized" if user.IsIconic(hwnd)
                else "foreground" if fg == hwnd else "background")
        result = probe.tick(folder)
        status = result or (probe.pending[0] if probe.pending else
                            "retry" if probe.error_at is not None else "inProgress")
        event = (mode, status, bool(result))
        now = time.time()
        if event != previous or index % 5 == 0 or samples > 90:
            print("%.3f" % now, index, *event, "end", probe.pending[2] if probe.pending else "-",
                  "query_ms", round((time.monotonic()-before)*1000), flush=True)
        if result:
            return
        previous = event
        time.sleep(max(0, 2 - (time.monotonic()-before)))
    print("timeout")


if __name__ == "__main__":
    main()
