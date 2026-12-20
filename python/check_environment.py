"""Check the existing local Python environment without installing packages or starting workers."""
from importlib import import_module, metadata
from pathlib import Path

HERE = Path(__file__).resolve().parent


def pins(name):
    return {line.strip() for line in (HERE / name).read_text(encoding="utf-8").splitlines()
            if line.strip() and not line.startswith("#")}


def main():
    direct = pins("requirements.in")
    locked = pins("requirements.txt")
    if not direct <= locked:
        raise SystemExit("Direct dependencies missing from lock: " + ", ".join(sorted(direct - locked)))
    for pin in sorted(locked):
        name, version = pin.split("==")
        try:
            actual = metadata.version(name)
        except metadata.PackageNotFoundError:
            actual = "missing"
        if actual != version:
            raise SystemExit(f"Expected {pin}, found {actual}. Install python/requirements.txt in .venv.")
    for entry in ("planner.py", "task_state.py", "semantic.py", "clock_server.py", "local_ocr.py",
                  "../tools/codex_turn_probe.py"):
        if not (HERE / entry).is_file():
            raise SystemExit(f"Missing runtime file: {entry}")
    for module in ("langgraph.graph", "mcp.server.fastmcp", "onnxruntime", "tokenizers",
                   "numpy", "cv2", "rapidocr", "PIL.Image"):
        import_module(module)
    print(f"PASS local Python environment: {len(direct)} direct, {len(locked)} locked packages")


if __name__ == "__main__":
    main()
