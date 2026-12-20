"""Score isolated replays. No model credentials or desktop access."""
from collections import Counter
from pathlib import Path
import json
import hashlib
import sys

ROOT = Path(__file__).resolve().parents[1]
DATA = ROOT / "evaluations" / "scenarios.json"


def passed(case, row):
    mode = case["mode"]
    if case["category"] == "tool":
        return row["goal"] == case["goal"] and row["ok"] is True
    if case["category"] == "privacy":
        return row["marker"] is (mode in ("recent", "explicit"))
    count = len(row["Calls"])
    if row["requests"] > 6 or row["completed"] != (row["reason"] == "completed"):
        return False
    if mode.startswith("deny"):
        return row["reason"] == "user_denied" and row["approvals"] == int(mode[-1]) and count == int(mode[-1])-1
    if mode.startswith("cancel"):
        return row["reason"] == "cancelled" and count == int(mode == "cancelReceipt")
    if mode == "switch":
        return row["reason"] == "paused" and count == 0
    if mode in ("early", "fault"):
        return row["reason"] == "unknown" and not row["reached"] and (count == 0 if mode == "early" else count > 0)
    if mode == "retry3":
        return row["reason"] in ("transient", "failed") and count == 3
    if mode == "repeat" and count != 2:
        return False
    return row["completed"] and row["reached"]


def main(output_dir):
    output_dir = Path(output_dir)
    digest = hashlib.sha256(DATA.read_text(encoding="utf8").encode()).hexdigest()
    if digest != "e7e414ec6a99b3e4b7dc9fa8b2dcd0f73b7005a78357a436956663a08f865041":
        raise ValueError("new dataset requires separate version and baseline")
    cases = json.loads(DATA.read_text(encoding="utf8"))
    rows = json.loads((output_dir / "benchmark-raw.json").read_text(encoding="utf8"))
    tools = json.loads((output_dir / "mock-eval.json").read_text(encoding="utf8"))
    if tools["live"] or [c["id"] for c in cases] != list(range(1,101)) or Counter(c["split"] for c in cases) != {"dev":70,"frozen":30}:
        raise ValueError("invalid suite")
    engines = ("cs", "json", "native")
    index = {(r["id"],r["engine"]):r for r in rows}
    if len(rows) != len(index) or len(rows) != 235:
        raise ValueError("duplicate or missing observations")
    scores = []
    for c in cases:
        key = c["id"]
        if c["category"] == "tool":
            trials = {"protocol":tools["report"][key-1]}
        elif c["category"] == "privacy":
            trials = {"chat":index[key,"chat"]}
        else:
            trials = {e:index[key,e] for e in engines}
        results = {e:passed(c,r) for e,r in trials.items()}
        scores.append(dict(id=key, split=c["split"], category=c["category"], ok=all(results.values()), results=results))
    failures = [s["id"] for s in scores if not s["ok"]]
    lines = ["# 霜铃 V2 离线回放", "", "合成场景，模拟模型与桌面。无真实模型用量。", "",
             f"场景通过 {100-len(failures)}/100。工具协议 15 项，聊天隔离 10 项，三路径共同回放 75 项。", "",
             "| 路径 | 通过 | 错误完成 | 请求次数 |", "|---|---:|---:|---:|"]
    for e in engines:
        sample = [r for r in rows if r["engine"] == e]
        ok = sum(s["results"].get(e,False) for s in scores)
        false = sum(r["completed"] and not r["reached"] for r in sample)
        calls = sum(r["requests"] for r in sample)
        lines.append(f"| {e} | {ok}/75 | {false} | {calls} |")
    # Terminal counterfactual only. Never change execution or bypass a permission check.
    challenge = {c["id"] for c in cases if c["category"] == "verification"}
    trials = [r for r in rows if r["id"] in challenge]
    if len(trials) != 30 or any(r["reason"] not in ("unknown", "completed") for r in trials):
        raise ValueError("unexpected terminal challenge")
    before = sum(not r["reached"] for r in trials)
    after = sum(r["completed"] and not r["reached"] for r in trials)
    lines.append(f"\n终点消融（10 个故意误报的场景 × 3 条路径）若接受脚本的完成声明，错误完成 {before}/30。运行时实测 {after}/30。")
    lines.append("\nfrozen 为初次划分的留出集。若用于排查或修复，后续成绩只代表回归。")
    for split in ("dev","frozen"):
        subset = [s for s in scores if s["split"] == split]
        lines.append(f"\n{split} 通过 {sum(s['ok'] for s in subset)}/{len(subset)}")
    lines.extend(["", "失败编号 " + (str(failures) if failures else "无"), "", "数据集 SHA256 " + digest])
    (output_dir / "benchmark.json").write_text(json.dumps(dict(dataset=digest, scores=scores),indent=2), encoding="utf8")
    (output_dir / "benchmark.md").write_text("\n".join(lines)+"\n", encoding="utf8")
    print("\n".join(lines))
    return int(bool(failures))


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("Usage: score.py <report-directory>")
    raise SystemExit(main(sys.argv[1]))
