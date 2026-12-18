"""Durable boundaries for one manual task. Never store raw observations or arguments."""
import json
import time
import re
import sqlite3
from contextlib import closing
from typing import TypedDict

from langgraph.graph import StateGraph, START, END

RECOVERABLE = ("ready", "approval", "paused", "replan")
RETRYABLE = {"list_processes", "mcp_local_time"}


def decompose(goal):
    actions = []
    for clause in re.split(r"然后|接着|之后|再帮我|[；;。]|[，,]最后", goal):
        part = clause.strip(" ，,")
        if not part or re.fullmatch(r"(如果|若)查询暂时失败[，,]?请?重试", part):
            continue
        if re.fullmatch(r"(告诉我|回复)(电池)?电量(百分比)?", part) and any("电量" in a for a in actions):
            continue
        actions.append(part)
    return actions


class Event(TypedDict):
    record: dict
    request: dict


def advance(state):
    task = state["record"].copy()
    req = state["request"]
    event = req["event"]
    phase = task["phase"]
    failed = "partial" if task.get("confirmed_write") else "failed"
    if event == "resume" and phase in RECOVERABLE:
        task.update(phase="replan" if task["steps"] and task["steps"][-1]["result"] == "transient" else "ready", resumed=True)
    elif event == "pause" and phase in RECOVERABLE:
        task.update(phase="paused")
    elif event == "unavailable" and phase == "ready":
        task["next"] += 1
        task["retries"] += 1
        if task["retries"] > 2:
            task["phase"] = failed
    elif event == "duplicate" and phase == "ready":
        # A blocked proposal consumes planning budget, never a tool receipt.
        task["next"] += 1
    elif event == "approval" and phase in ("ready", "replan"):
        task.update(phase="proposed", pending=req["tool"])
    elif event == "submit" and phase == "approval" and req["tool"] == task["pending"]:
        if task["resumed"] and task["wrote"] and not req["readOnly"]:
            task.update(phase="unknown")
        else:
            task.update(phase="submitted", wrote=task["wrote"] or not req["readOnly"],
                        readOnly=req["readOnly"])
    elif event == "receipt" and phase == "submitted":
        reason = req["reason"]
        task["next"] += 1
        task["steps"] = task["steps"] + [dict(tool=task["pending"], result=reason,
                                             ms=req["ms"], tokens=req.get("tokens"))]
        if reason == "completed" and not task["readOnly"]:
            task["confirmed_write"] = True
        task["phase"] = "ready" if reason == "completed" else failed
        if reason == "transient" and task["readOnly"] and task["pending"] in RETRYABLE and task["retries"] < 2:
            task.update(phase="replan", retries=task["retries"] + 1)
        elif reason == "unknown":
            task["phase"] = "unknown"
    elif event == "finish" and phase in ("ready", "replan"):
        task["final"] = dict(ms=req["ms"], tokens=req.get("tokens"))
        task["phase"] = "verify"
    elif event == "close":
        if phase == "submitted":
            task["phase"] = "unknown"
        elif phase in RECOVERABLE:
            reason = req["reason"]
            task["phase"] = "denied" if reason == "user_denied" else (
                reason if reason in ("paused", "cancelled", "partial", "unknown") else failed)
    else:
        raise ValueError("invalid task transition")
    return {"record": task}


EVIDENCE = (
    (r"内存|磁盘空间|开机时长", {"system_resources", "list_processes"}),
    (r"电量|电池", {"system_status"}), (r"切换到|切到|切换至", {"focus_window"}),
    (r"最大化", {"maximize_window"}), (r"截图保存|保存截图", {"save_screenshot"}),
    (r"等待", {"wait"}), (r"当前时间|几点|星期", {"mcp_local_time", "system_status"}),
    (r"定时任务", {"list_scheduled_tasks", "schedule_task"}),
    (r"工作流", {"list_workflows", "run_workflow"}), (r"进程", {"list_processes", "stop_process"}),
    (r"输入(?!框)|填入|键入", {"ui_type"}), (r"(?<!截图)保存(?!截图)", {"ui_click"}),
    (r"写入剪贴板", {"write_clipboard"}), (r"(读回|读取)剪贴板", {"read_clipboard"}),
    (r"剪贴板", {"read_clipboard", "write_clipboard"}), (r"启动应用|打开应用|打开测试编辑器", {"open_app"}),
    (r"整理文件", {"organize_files"}), (r"笔记", {"write_text_note", "read_text_snippet"}),
)


def requirements(goal):
    checks = []
    for part in decompose(goal):
        matches = []
        for pattern, allowed in EVIDENCE:
            if pattern == "剪贴板" and re.search("写入剪贴板|读回剪贴板|读取剪贴板", part):
                continue
            if pattern.startswith("内存") and "进程" in part:
                continue
            for match in re.finditer(pattern, part):
                tools = ["list_processes"] if pattern == "进程" and "内存" in part else sorted(allowed)
                if not any(existing == tools for _, existing in matches):
                    matches.append((match.start(), tools))
        if not matches:
            checks.append(dict(target=part, tools=[]))
        for _, tools in sorted(matches):
            checks.append(dict(target=part, tools=tools))
    return checks


def verify(state):
    task = state["record"].copy()
    results = task["steps"]
    # Protocol v2 supplies the host's ordered requirements. Older journals use the legacy parser.
    contract = state["request"].get("required")
    if contract is None:
        checks = requirements(task["goal"])
    elif isinstance(contract, list) and all(isinstance(group, list) and
                                            all(isinstance(tool, str) for tool in group) for group in contract):
        checks = [{"tools": group} for group in contract]
    else:
        checks = []
    successful = iter(row["tool"] for row in results if row["result"] == "completed")
    ok = bool(checks and results and results[-1]["result"] == "completed")
    for check in checks:
        if not any(tool in check["tools"] for tool in successful):
            ok = False
            break
    task["phase"] = "completed" if ok and state["request"]["verified"] else "unknown"
    return {"record": task}


def replan(state):
    task = state["record"].copy()
    task["hint"] = "只读操作暂时失败，请根据最新观察重新规划，不能改用写入操作来绕过失败。"
    return {"record": task}


def wait_for_human(state):
    return {"record": dict(state["record"], phase="approval")}


graph = StateGraph(Event)
for node in (advance, verify, replan, wait_for_human):
    graph.add_node(node.__name__, node)
graph.add_edge(START, "advance")
graph.add_conditional_edges("advance", lambda s: {
    "proposed": "wait_for_human", "verify": "verify", "replan": "replan"
}.get(s["record"]["phase"], END), ["wait_for_human", "verify", "replan", END])
for node in ("verify", "replan", "wait_for_human"):
    graph.add_edge(node, END)
FLOW = graph.compile()


def journal(req, path="agent-tasks.sqlite3"):
    with closing(sqlite3.connect(path, timeout=3)) as db, db:
        db.execute("CREATE TABLE IF NOT EXISTS tasks(id TEXT PRIMARY KEY, profile TEXT, data TEXT, updated INTEGER)")
        db.execute("BEGIN IMMEDIATE")
        profile = req["profile"]
        if req["event"] == "list":
            records = (json.loads(row[0]) for row in db.execute(
                "SELECT data FROM tasks WHERE profile=? ORDER BY updated DESC", (profile,)))
            return [t for t in records if t["phase"] in RECOVERABLE][:10]
        key = req["id"]
        row = db.execute("SELECT data FROM tasks WHERE id=? AND profile=?", (key, profile)).fetchone()
        if req["event"] == "start" and not row:
            task = dict(id=key, profile=profile, goal=req["goal"], next=1, phase="ready",
                        steps=[], wrote=False, resumed=False, retries=0, revision=0)
        else:
            if not row:
                raise ValueError("task not found")
            task = json.loads(row[0])
            if task["revision"] != req["revision"]:
                raise ValueError("stale task")
            task = FLOW.invoke(dict(record=task, request=req))["record"]
        task["revision"] += 1
        db.execute("INSERT INTO tasks VALUES(?,?,?,?) ON CONFLICT(id) DO UPDATE SET data=excluded.data, updated=excluded.updated",
                   (key, profile, json.dumps(task, ensure_ascii=False), time.time_ns()))
        return task
