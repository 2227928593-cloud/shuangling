"""Score one M3 desktop batch. Exit 0 passed, 2 below gate, 1 invalid."""
import json
import sys
from collections import Counter
from datetime import datetime, timezone
from pathlib import Path

LABELS = dict(ok="通过", unknown="未知", failed="失败", skipped="跳过", false_completion="错误完成")
GOALS = ["启动编辑器", "切换并最大化", "正文输入", "输入并保存", "进程内存", "剪贴板读写"]


def score(batch):
    rounds = batch.get("rounds", 3)
    if type(rounds) is not int or not 1 <= rounds <= 3:
        raise ValueError("Invalid round count")
    expected = {(r, s) for r in range(1, rounds + 1) for s in range(1, 7)}
    rows = []
    issues = []
    if batch.get("isolationError"):
        issues.append(f"剪贴板隔离预检失败，未启动模型请求。{batch['isolationError']}")
    elif batch.get("invalid") or batch.get("runError"):
        issues.append("原报告无效或运行中断")
    if batch.get("mode") == "live" and batch.get("model") == "mock":
        issues.append("真实模式与模拟模型标记冲突")
    seen = set()
    for index, item in enumerate(batch["rows"], 1):
        if not isinstance(item, dict):
            issues.append(f"第 {index} 条记录不是对象")
            continue
        r, s = item.get("round"), item.get("scenario")
        if type(r) is not int or type(s) is not int or (r, s) not in expected:
            issues.append(f"第 {index} 条轮次或场景无效")
            continue
        if (r, s) in seen:
            issues.append(f"第 {index} 条重复 {r}/{s}")
            continue
        seen.add((r, s))
        location = f"第 {index} 条（{r}/{s}）"
        done, reached = item.get("completed"), item.get("reached")
        reason = item.get("reason", "unknown")
        calls = item.get("calls", [])
        if type(done) is not bool or type(reached) is not bool or not isinstance(reason, str):
            issues.append(location + "完成标记、读回标记或原因无效")
            continue
        if not isinstance(calls, list) or not all(isinstance(tool, str) for tool in calls):
            issues.append(location + "工具调用记录无效")
            continue
        if any(type(item[k]) is not int or item[k] < 0 for k in ("requests", "tokens", "ms") if k in item):
            issues.append(location + "请求数、Token 或耗时无效")
            continue
        if s == 6 and batch.get("allowClipboard") is False and reason != "clipboard_disabled":
            issues.append(location + "剪贴板保护已开启但场景未按策略跳过")
            continue
        if s == 6 and batch.get("isolated") and reason != "isolation_failed":
            if item.get("isolationVerified") is not True or (done and calls != ["write_clipboard", "read_clipboard"]):
                issues.append(location + "缺少窗口站隔离证据或剪贴板工具顺序不符")
                continue
        if reason == "false_completion" or (done and not reached):
            status = "false_completion"
        elif reason in ("clipboard_disabled", "clipboard_busy", "isolation_failed"):
            status = "skipped"
            if s != 6 or done or reached or any(item.get(k) for k in ("calls", "requests", "tokens")):
                issues.append(location + "跳过状态与场景或执行记录冲突")
                continue
        elif "reason" in item and (reason == "completed") != done:
            issues.append(location + "完成标记与结束原因冲突")
            continue
        elif done and reached:
            status = "ok"
        else:
            status = "unknown" if reason == "unknown" else "failed"
        rows.append(dict(item, status=status))

    counts = Counter(row["status"] for row in rows)
    for r, s in sorted(expected - seen):
        issues.append(f"缺失 {r}/{s}（{GOALS[s-1]}）")
    invalid = bool(issues)
    if batch.get("mode") != "live":
        issues.append("非真实模型或模式未知")
    if rounds != 3:
        issues.append("未执行完整三轮")
    if not invalid and counts["ok"] < 16:
        issues.append(f"距 16 项通过还差 {16 - counts['ok']} 项")
    if counts["skipped"] == 3:
        issues.append("剪贴板三轮均跳过，本批最多通过 15 项")
    if counts["false_completion"]:
        issues.append("存在错误完成")
    return dict(batch, rows=rows, counts={k: counts[k] for k in LABELS},
                invalid=invalid, passed=not issues, issues=issues)


def markdown(result):
    counts = result["counts"]
    state = "报告无效" if result["invalid"] else "阶段通过" if result["passed"] else "阶段未通过"
    lines = ["# M3 真实桌面验收", "",
             " · ".join(f"{label} {result.get(key) or '未知'}" for key, label in
                        [("version", "版本"), ("started", "开始时间"), ("mode", "模式"), ("model", "模型")]),
             "独立 Windows 窗口站剪贴板" if result.get("isolated") else "",
             "", f"输入报告 {result['source']}", "", f"评分时间 {result['scored']}　{state}　{counts['ok']}/18",
             "", " · ".join(f"{label} {counts[key]}" for key, label in LABELS.items()),
             "", *["- " + issue for issue in result["issues"]], "",
             "| 轮次 | 任务 | 结果 | 原因 | 工具 | 毫秒 | Token |",
             "|---|---|---|---|---|---:|---:|"]
    for row in result["rows"]:
        calls = (", ".join(row["calls"]) or "无") if "calls" in row else "未知"
        reason = row.get("isolationError") or row.get("reason", "未知")
        lines.append(f"| {row['round']} | {GOALS[row['scenario']-1]} | {LABELS[row['status']]} | "
                     f"{reason} | {calls} | {row.get('ms', '未知')} | {row.get('tokens', '未知')} |")
    return "\n".join(lines) + "\n"


def main(source, output):
    data = json.loads(source.read_text(encoding="utf-8-sig"))
    if isinstance(data, list):
        mode = {"m3-live.json": "live", "m3-desktop.json": "mock"}.get(source.name, "unknown")
        data = dict(mode=mode, rows=data)
    if not isinstance(data, dict) or not isinstance(data.get("rows"), list):
        raise ValueError("Expected one M3 desktop report")
    result = score(data)
    now = datetime.now(timezone.utc)
    result["scored"] = now.isoformat()
    result["source"] = source.name
    for field in ("started", "version", "model", "mode"):
        result.setdefault(field, "unknown")
    base = output / now.strftime("m3-score-%Y%m%dT%H%M%S%fZ")
    with base.with_suffix(".json").open("x", encoding="utf-8") as f:
        json.dump(result, f, ensure_ascii=False, indent=2)
    with base.with_suffix(".md").open("x", encoding="utf-8") as f:
        f.write(markdown(result))
    print(base.name, result["counts"], "passed=", result["passed"], "invalid=", result["invalid"])
    return 1 if result["invalid"] else 0 if result["passed"] else 2


if __name__ == "__main__":
    sys.exit(main(Path(sys.argv[1]), Path(sys.argv[2])))
