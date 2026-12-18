using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class AgentLoopOptions
{
    public TaskRun Run { get; set; }
    public AgentSession Session;
    public Action<int, string> Activity { get; set; }
    public int MaxSteps = 6;
    public bool AutoApproveStandard = false;
    public bool IncludeScreenshot = false;
}

internal sealed class AgentPlanContext
{
    public readonly string Goal;
    public readonly string ToolCatalogText;
    public readonly string HistoryText;
    public readonly DesktopSnapshot Snapshot;
    public int? Tokens;
    public readonly int StepIndex;
    public readonly int MaxSteps;

    public AgentPlanContext(string goal, string toolCatalogText, string historyText,
        DesktopSnapshot snapshot, int stepIndex, int maxSteps)
    {
        Goal = goal;
        ToolCatalogText = toolCatalogText;
        HistoryText = historyText;
        Snapshot = snapshot;
        StepIndex = stepIndex;
        MaxSteps = maxSteps;
    }
}

internal sealed class AgentStepTrace
{
    public long ElapsedMs;
    public int? Tokens;
    public readonly int StepNumber;
    public readonly string Thought;
    public readonly string ToolName;
    public readonly string ArgumentsSummary;
    public readonly ActionRiskLevel Risk;
    public readonly bool Approved;
    public readonly bool Success;
    public readonly string OutcomeSummary;
    public readonly string Reason;

    public AgentStepTrace(int stepNumber, string thought, string toolName, string argumentsSummary,
        ActionRiskLevel risk, bool approved, bool success, string outcomeSummary, string reason = "failed")
    {
        StepNumber = stepNumber;
        Thought = thought ?? "";
        ToolName = toolName ?? "";
        ArgumentsSummary = argumentsSummary ?? "";
        Risk = risk;
        Approved = approved;
        Success = success;
        Reason = reason == "duplicate" || reason == "unavailable" ? reason : !approved ? "user_denied" : success ? "completed" : reason;
        OutcomeSummary = outcomeSummary ?? "";
    }

    public string FormatLine()
    {
        var sb = new StringBuilder();
        sb.Append("[步骤 ").Append(StepNumber).Append("] ");
        if (String.IsNullOrEmpty(ToolName))
        {
            sb.Append(OutcomeSummary);
        }
        else
        {
            sb.Append(ToolName);
            if (!String.IsNullOrEmpty(ArgumentsSummary) && ArgumentsSummary != "{}")
                sb.Append("(").Append(ArgumentsSummary).Append(")");
            sb.Append(" → ").Append(AgentRunLog.Status(Reason))
              .Append("：").Append(OutcomeSummary);
        }
        return sb.ToString();
    }
}

internal sealed class AgentLoopResult
{
    public readonly bool Completed;
    public readonly string StoppedReason;
    public readonly string FinalReply;
    public readonly string Emotion;
    public readonly string Action;
    public readonly AgentStepTrace[] Steps;
    public readonly DesktopSnapshot LastSnapshot;

    public AgentLoopResult(bool completed, string stoppedReason, string finalReply, string emotion,
        string action, AgentStepTrace[] steps, DesktopSnapshot lastSnapshot)
    {
        Completed = completed;
        StoppedReason = stoppedReason ?? "";
        FinalReply = finalReply ?? "";
        Emotion = PetEmotion.Clean(emotion);
        Action = String.IsNullOrWhiteSpace(action) ? "inspect" : action;
        Steps = steps ?? new AgentStepTrace[0];
        LastSnapshot = lastSnapshot;
    }

    public string FormatTranscript()
    {
        var sb = new StringBuilder();
        foreach (var step in Steps)
            sb.AppendLine(step.FormatLine());
        if (!String.IsNullOrEmpty(FinalReply))
            sb.Append("总结：").Append(FinalReply);
        return sb.ToString().Trim();
    }
}

internal sealed class AgentLoopRunner
{
    private readonly DesktopPerception perception;
    private readonly DesktopActions actions;
    private readonly Func<AgentPlanContext, CancellationToken, Task<AgentStepPlan>> planner;

    public AgentLoopRunner(DesktopPerception perception, DesktopActions actions,
        Func<AgentPlanContext, CancellationToken, Task<AgentStepPlan>> planner)
    {
        this.perception = perception ?? new DesktopPerception();
        this.actions = actions ?? new DesktopActions(null, this.perception);
        this.planner = planner;
    }

    internal static string Compact(string text)
    {
        if (String.IsNullOrEmpty(text)) return "";
        if (text.Length <= 2400) return text;
        int start = text.Length - 2048;
        if (Char.IsLowSurrogate(text[start])) start++;
        string summary = String.Join(" → ", text.Substring(0, start).Split('\n')
            .Where(line => line.StartsWith("[步骤 ")).Select(line => PersonalityStore.Limit(line, 42)));
        return "早期步骤摘要：" + PersonalityStore.Limit(summary, 320) + "\n最近回执：" + text.Substring(start);
    }

    public static string BuildToolCatalogText()
    {
        var sb = new StringBuilder();
        foreach (var spec in DesktopActions.Catalog)
        {
            sb.Append("- ").Append(spec.Name)
              .Append(" [").Append(spec.Risk).Append("]：")
              .Append(spec.Description)
              .Append(" 参数示例：").AppendLine(spec.ParametersHint);
        }
        return sb.ToString().Trim();
    }

    public async Task<AgentLoopResult> RunAsync(string goal, AgentLoopOptions options,
        Func<int, ActionRiskLevel, string, string, Task<bool>> confirmAsync,
        Action<AgentStepTrace> onProgress,
        CancellationToken cancel)
    {
        if (String.IsNullOrWhiteSpace(goal))
            return new AgentLoopResult(false, "empty_goal", "请先告诉我你想让我做什么任务。", "calm", "idle", new AgentStepTrace[0], null);
        if (planner == null)
            return new AgentLoopResult(false, "no_planner", "当前未配置规划模型，无法启动多步自主执行。", "calm", "idle", new AgentStepTrace[0], null);

        var opts = options ?? new AgentLoopOptions();
        int maxSteps = Math.Max(1, Math.Min(opts.Session == null ? 12 : 10, opts.MaxSteps));
        string catalogText = BuildToolCatalogText();
        var traces = new List<AgentStepTrace>();
        var serializer = new JavaScriptSerializer();

        var session = opts.Session;
        var evidence = new TaskEvidence();
        var spec = new TaskSpec(goal);
        var receipts = new List<string>();
        int retries = 0;
        bool readOnlyRetry = false;
        var successfulWrites = new HashSet<string>();
        DesktopWindowInfo target = null;
        string expectedWindow = "";
        bool requireMaximized = false;
        if (session != null)
            await session.Update(session.State.revision == 0 ? "start" : "resume").ConfigureAwait(false);
        if (session != null && session.State.resumed)
            receipts.AddRange(session.State.steps.Where(r => r.result == "completed").Select(r => r.tool));
        DesktopSnapshot currentSnapshot = await perception.CaptureAsync(opts.IncludeScreenshot, true, 1280, cancel).ConfigureAwait(false);
        bool needRefreshBeforePlan = false;

        for (int step = session == null ? 1 : session.State.next; step <= maxSteps; step++)
        {
            cancel.ThrowIfCancellationRequested();

            if (opts.Run != null)
            {
                opts.Run.Step = step;
                opts.Run.Phase = RunPhase.Planning;
                if (!opts.Run.ReserveRequest())
                    return new AgentLoopResult(false, "max_steps_reached", "规划请求预算已耗尽。", "calm", "idle", traces.ToArray(), currentSnapshot);
            }
            var watch = System.Diagnostics.Stopwatch.StartNew();
            if (session != null && session.Pause)
                return new AgentLoopResult(false, "paused", "已暂停，恢复时会重新检查桌面。", "calm", "idle", traces.ToArray(), currentSnapshot);
            if (needRefreshBeforePlan)
            {
                currentSnapshot = await perception.CaptureAsync(opts.IncludeScreenshot, true, 1280, cancel).ConfigureAwait(false);
                needRefreshBeforePlan = false;
            }

            string historyText = Compact(String.Join("\n", traces.Select(t => t.FormatLine())));
            if (session != null)
                historyText = session.Prior + (session.State.phase == "replan" ? session.State.hint + "\n" : "") + historyText;
            var planCtx = new AgentPlanContext(goal, catalogText, historyText, currentSnapshot, step, maxSteps);
            cancel.ThrowIfCancellationRequested();
            if (opts.Activity != null) opts.Activity(step, "正在规划");
            AgentStepPlan plan = await planner(planCtx, cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if (plan == null)
            {
                return new AgentLoopResult(false, "empty_plan", "模型没有返回有效的下一步计划，已停止执行。",
                    "calm", "idle", traces.ToArray(), currentSnapshot);
            }
            plan.Normalize();

            if (plan.Done ? plan.Tool.Length != 0 || plan.Reply.Length == 0 : DesktopActions.FindSpec(plan.Tool) == null)
                return new AgentLoopResult(false, "invalid_plan", "模型未返回有效操作或完成回执，已停止。",
                    "calm", "idle", traces.ToArray(), currentSnapshot);

            if (session != null && session.Pause)
                return new AgentLoopResult(false, "paused", "已暂停，没有提交新的操作。", "calm", "idle", traces.ToArray(), currentSnapshot);
            if (plan.Done)
            {
                if (opts.Run != null) opts.Run.Phase = RunPhase.Verifying;
                if (opts.Activity != null) opts.Activity(step, "正在核对结果");
                {
                    if (Regex.IsMatch(goal, "输入|填入|键入|保存"))
                        currentSnapshot = await perception.CaptureAsync(false, true, 640, cancel).ConfigureAwait(false);
                    string missing = evidence.Check(goal, plan.Reply, currentSnapshot);
                    if (!spec.SatisfiedBy(receipts)) missing = "缺少与任务目标匹配的有序执行回执。";
                    bool verified = missing.Length == 0;
                    if (expectedWindow.Length > 0)
                    {
                        string issue = "";
                        for (int attempt = 0; attempt < 3; attempt++)
                        {
                            if (attempt > 0) await Task.Delay(150, cancel).ConfigureAwait(false);
                            currentSnapshot = await perception.CaptureAsync(false, false, 640, cancel).ConfigureAwait(false);
                            var fg = currentSnapshot.Foreground;
                            if (fg == null || !fg.IsForeground)
                                issue = "无法确认目标仍在前台。";
                            else if (fg.IsSelf || target == null || target.Handle != fg.Handle || target.ProcessId != fg.ProcessId ||
                                goal.IndexOf(expectedWindow, StringComparison.OrdinalIgnoreCase) < 0)
                            {
                                issue = "目标窗口身份已变化或与任务不符。";
                                break;
                            }
                            else if (requireMaximized && !fg.IsMaximized)
                                issue = "未观察到最大化状态。";
                            else { issue = ""; break; }
                        }
                        if (missing.Length == 0) missing = issue;
                        verified &= issue.Length == 0;
                    }
                    else if (session != null && session.State.resumed && session.State.steps.Any(s => s.tool == "focus_window" || s.tool == "maximize_window"))
                        verified = false;
                    if (session != null) await session.Update("finish", verified: verified, required: spec.Requirements, ms: watch.ElapsedMilliseconds, tokens: planCtx.Tokens).ConfigureAwait(false);
                    if (!verified || (session != null && session.State.phase != "completed"))
                        return new AgentLoopResult(false, "unknown", missing.Length > 0 ? missing : "缺少目标达成的证据，请检查实际结果。", "calm", "inspect", traces.ToArray(), currentSnapshot);
                }
                var doneTrace = new AgentStepTrace(step, plan.Thought, "", "", ActionRiskLevel.ReadOnly, true, true,
                    plan.Reply);
                doneTrace.ElapsedMs = watch.ElapsedMilliseconds;
                doneTrace.Tokens = planCtx.Tokens;
                traces.Add(doneTrace);
                if (onProgress != null) onProgress(doneTrace);
                return new AgentLoopResult(true, "completed",
                    plan.Reply,
                    plan.Emotion, plan.Action, traces.ToArray(), currentSnapshot);
            }

            plan.Tool = DesktopActions.FindSpec(plan.Tool).Name;
            if (plan.Arguments == null) plan.Arguments = new Dictionary<string, object>();
            if (!DesktopActions.FindSpec(plan.Tool).Accepts(plan.Arguments))
                return new AgentLoopResult(false, "invalid_plan", "工具参数与注册契约不符，未执行。", "calm", "idle", traces.ToArray(), currentSnapshot);
            string argsSummary = "{}";
            try { argsSummary = serializer.Serialize(plan.Arguments ?? new Dictionary<string, object>()); }
            catch (Exception) { argsSummary = "{...}"; }

            ActionRiskLevel risk = DesktopActions.ClassifyRisk(plan.Tool, plan.Arguments);
            bool needsConfirm = risk == ActionRiskLevel.HighRisk ||
                (risk == ActionRiskLevel.Standard && !opts.AutoApproveStandard);

            string writeKey = null;
            {
                if (risk != ActionRiskLevel.ReadOnly && (readOnlyRetry || (session != null && (session.State.phase == "replan" || (session.State.resumed && session.State.wrote)))))
                    return new AgentLoopResult(false, "unknown", "为避免重复或扩大操作，本次只允许只读检查。", "calm", "inspect", traces.ToArray(), currentSnapshot);
                if (risk != ActionRiskLevel.ReadOnly)
                {
                    writeKey = plan.Tool + serializer.Serialize(plan.Arguments.OrderBy(p => p.Key, StringComparer.Ordinal));
                    if (successfulWrites.Contains(writeKey))
                    {
                        if (session != null) await session.Update("duplicate").ConfigureAwait(false);
                        var blocked = new AgentStepTrace(step, plan.Thought, plan.Tool, argsSummary, risk, false, false,
                            "此操作已经成功，未重复执行。请根据已有结果继续或结束。", "duplicate");
                        blocked.ElapsedMs = watch.ElapsedMilliseconds;
                        blocked.Tokens = planCtx.Tokens;
                        traces.Add(blocked);
                        if (onProgress != null) onProgress(blocked);
                        continue;
                    }
                }
                if (plan.Tool == "wait")
                {
                    var duration = System.Text.RegularExpressions.Regex.Match(goal, @"等待\s*(\d+)\s*毫秒");
                    if (duration.Success && duration.Groups[1].Value != DesktopActions.ReadInt(plan.Arguments, "ms", 1000).ToString())
                        return new AgentLoopResult(false, "unknown", "等待时长与目标不一致。", "calm", "idle", traces.ToArray(), currentSnapshot);
                }
                if (plan.Tool == "ui_type" || plan.Tool == "ui_click" || plan.Tool == "focus_window" || plan.Tool == "maximize_window")
                {
                    var fresh = await perception.CaptureAsync(false, true, 640, cancel).ConfigureAwait(false);
                    string name = DesktopActions.ReadString(plan.Arguments, "name");
                    string query = DesktopActions.ReadString(plan.Arguments, "query");
                    bool ui = plan.Tool.StartsWith("ui_", StringComparison.Ordinal);
                    if (ui && (fresh.Foreground == null || !fresh.Foreground.IsForeground || fresh.Foreground.IsSelf || currentSnapshot.Foreground == null ||
                        fresh.Foreground.Handle != currentSnapshot.Foreground.Handle ||
                        fresh.Foreground.ProcessId != currentSnapshot.Foreground.ProcessId))
                        return new AgentLoopResult(false, "paused", "前台窗口已改变，请确认目标后恢复。", "calm", "idle", traces.ToArray(), fresh);
                    bool available = name.Length == 0 || fresh.ForegroundElements.Any(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (!ui)
                    {
                        var matches = fresh.VisibleWindows.Where(w => !w.IsSelf && query.Length > 0 &&
                            (w.Title.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                             w.ProcessName.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)).ToArray();
                        if (matches.Length > 1)
                            return new AgentLoopResult(false, "unknown", "多个窗口匹配，请指定更完整的窗口标题。", "calm", "idle", traces.ToArray(), fresh);
                        available = matches.Length == 1;
                        if (available)
                        {
                            if (target != null && plan.Tool == "maximize_window" &&
                                (matches[0].Handle != target.Handle || matches[0].ProcessId != target.ProcessId))
                                return new AgentLoopResult(false, "unknown", "目标窗口已改变，未最大化。", "calm", "idle", traces.ToArray(), fresh);
                            target = matches[0];
                        }
                    }
                    if (!available)
                    {
                        if (session != null) await session.Update("unavailable").ConfigureAwait(false);
                        bool retry = session == null ? ++retries <= 2 : session.State.phase == "ready";
                        var skipped = new AgentStepTrace(step, "", plan.Tool, argsSummary, risk, false, false,
                            retry ? "目标尚不可见，未操作，等待后重新观察。" : "目标仍不可见，已停止。", "unavailable");
                        skipped.ElapsedMs = watch.ElapsedMilliseconds;
                        skipped.Tokens = planCtx.Tokens;
                        traces.Add(skipped);
                        if (onProgress != null) onProgress(skipped);
                        if (!retry) return new AgentLoopResult(false, session == null ? "unknown" : session.State.phase, skipped.OutcomeSummary, "calm", "idle", traces.ToArray(), fresh);
                        await Task.Delay(350, cancel).ConfigureAwait(false);
                        needRefreshBeforePlan = true;
                        continue;
                    }
                }
                if (opts.Run != null && plan.Tool != "run_workflow" && !opts.Run.ReserveActions(1))
                    return new AgentLoopResult(false, opts.Run.Wrote ? "partial" : "max_steps_reached",
                        "执行预算已耗尽。", "calm", "idle", traces.ToArray(), currentSnapshot);
                if (session != null) await session.Update("approval", plan.Tool).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
            }
            bool approved = true;
            if (needsConfirm)
            {
                if (opts.Run != null) opts.Run.Phase = RunPhase.WaitingApproval;
                approved = confirmAsync != null && await confirmAsync(step, risk, plan.Tool, argsSummary).ConfigureAwait(false);
            }

            cancel.ThrowIfCancellationRequested();
            if (!approved)
            {
                var deniedTrace = new AgentStepTrace(step, plan.Thought, plan.Tool, argsSummary, risk, false, false,
                    risk == ActionRiskLevel.HighRisk ? "高风险操作未获确认，已中止任务。" : "用户取消了该步操作，已中止任务。");
                deniedTrace.ElapsedMs = watch.ElapsedMilliseconds;
                deniedTrace.Tokens = planCtx.Tokens;
                traces.Add(deniedTrace);
                if (onProgress != null) onProgress(deniedTrace);
                return new AgentLoopResult(false, "user_denied", deniedTrace.OutcomeSummary,
                    "calm", "idle", traces.ToArray(), currentSnapshot);
            }

            {
                if (session != null && session.Pause)
                    return new AgentLoopResult(false, "paused", "已暂停，原授权不会保留。", "calm", "idle", traces.ToArray(), currentSnapshot);
                if (plan.Tool == "ui_type" || plan.Tool == "ui_click")
                {
                    var fg = currentSnapshot.Foreground;
                    var fresh = await perception.CaptureAsync(false, false, 640, cancel).ConfigureAwait(false);
                    if (fresh.Foreground == null || !fresh.Foreground.IsForeground || fresh.Foreground.Handle != fg.Handle ||
                        fresh.Foreground.ProcessId != fg.ProcessId || fresh.Foreground.IsSelf)
                        return new AgentLoopResult(false, "paused", "确认期间窗口已改变，未执行操作。", "calm", "idle", traces.ToArray(), fresh);
                    if (session != null && session.Pause)
                        return new AgentLoopResult(false, "paused", "已暂停，未提交操作。", "calm", "idle", traces.ToArray(), fresh);
                    plan.Arguments["__window"] = fg;
                }
                if (plan.Tool == "focus_window" || plan.Tool == "maximize_window")
                    plan.Arguments["__window"] = target;
                cancel.ThrowIfCancellationRequested();
                if (session != null) await session.Update("submit", plan.Tool, risk == ActionRiskLevel.ReadOnly).ConfigureAwait(false);
                if (session != null && session.State.phase != "submitted") throw new PythonPlannerException("任务状态不允许提交。");
                cancel.ThrowIfCancellationRequested();
            }
            if (opts.Run != null) opts.Run.Phase = RunPhase.Running;
            if (opts.Activity != null) opts.Activity(step, "正在执行 " + plan.Tool);
            cancel.ThrowIfCancellationRequested();
            if (opts.Run != null && plan.Tool != "run_workflow") opts.Run.Phase = RunPhase.Submitted;
            DesktopActionOutcome outcome = String.Equals(plan.Tool, "run_workflow", StringComparison.OrdinalIgnoreCase)
                ? await actions.ExecuteRunWorkflowAsync(DesktopActions.ReadString(plan.Arguments, "name"), cancel,
                    opts.AutoApproveStandard, confirmAsync, maxSteps - step + 1, opts.Run).ConfigureAwait(false)
                : await actions.ExecuteAsync(plan.Tool, plan.Arguments, opts.IncludeScreenshot, cancel).ConfigureAwait(false);
            if (opts.Run != null)
            {
                opts.Run.Phase = RunPhase.Verifying;
                opts.Run.Checkpoint = step;
                opts.Run.Wrote |= outcome.Success && risk != ActionRiskLevel.ReadOnly;
            }
            var stepTrace = new AgentStepTrace(step, plan.Thought, plan.Tool, argsSummary, risk, true, outcome.Success, outcome.Summary, outcome.Reason);
            stepTrace.ElapsedMs = watch.ElapsedMilliseconds;
            stepTrace.Tokens = planCtx.Tokens;
            {
                if (outcome.Success)
                {
                    receipts.Add(plan.Tool);
                    if (writeKey != null) successfulWrites.Add(writeKey);
                    evidence.Observe(plan, outcome, currentSnapshot);
                }
                if (plan.Tool == "focus_window" || plan.Tool == "maximize_window")
                {
                    expectedWindow = DesktopActions.ReadString(plan.Arguments, "query");
                    requireMaximized = plan.Tool == "maximize_window";
                }
                if (session != null) await session.Update("receipt", reason: outcome.Reason, ms: stepTrace.ElapsedMs, tokens: planCtx.Tokens).ConfigureAwait(false);
            }
            traces.Add(stepTrace);
            if (onProgress != null) onProgress(stepTrace);

            readOnlyRetry = false;
            if (!outcome.Success && (session != null ? session.State.phase == "replan" :
                outcome.Reason == "transient" && risk == ActionRiskLevel.ReadOnly &&
                (plan.Tool == "list_processes" || plan.Tool == "mcp_local_time") && ++retries <= 2))
            {
                readOnlyRetry = true;
                needRefreshBeforePlan = true;
                continue;
            }
            if (!outcome.Success)
                return new AgentLoopResult(false, outcome.Reason != "unknown" && (successfulWrites.Count > 0 || (session != null && session.State.phase == "partial")) ? "partial" : outcome.Reason, outcome.Summary, "calm", "inspect", traces.ToArray(), currentSnapshot);
            cancel.ThrowIfCancellationRequested();
            if (outcome.UpdatedSnapshot != null)
            {
                currentSnapshot = outcome.UpdatedSnapshot;
                needRefreshBeforePlan = false;
            }
            else if (session != null || !String.Equals(plan.Tool, "wait", StringComparison.OrdinalIgnoreCase))
            {
                needRefreshBeforePlan = true;
            }
        }

        bool partial = traces.Any(t => t.Success && t.Risk != ActionRiskLevel.ReadOnly);
        return new AgentLoopResult(false, partial ? "partial" : "max_steps_reached",
            "已达到单次任务最大步数上限（" + maxSteps + " 步），为防止死循环已自动停止。",
            "calm", "idle", traces.ToArray(), currentSnapshot);
    }
}

internal sealed class AgentRunLog
{
    private const long MaxBytes = 524288;
    private readonly string path;
    private readonly object gate = new object();

    // Notification labels are session-only. Persist a random reference, never the label.
    private readonly Queue<KeyValuePair<string, string>> labels = new Queue<KeyValuePair<string, string>>();

    public AgentRunLog(string directory)
    {
        path = Path.Combine(directory, "agent-runs.jsonl");
    }

    public string FilePath { get { return path; } }

    public static string Status(string reason)
    {
        switch (reason)
        {
            case "partial": return "部分完成";
            case "unavailable": return "目标不可见";
            case "transient": return "暂时失败";
            case "paused": return "已暂停";
            case "completed": return "成功";
            case "cancelled": return "已取消或超时";
            case "user_denied": return "已拒绝";
            case "duplicate": return "已拦截重复操作";
            case "unknown": return "结果未知";
            case "notified": return "已转为提醒";
            default: return "失败";
        }
    }

    public string Recent()
    {
        var rows = new List<string>();
        var json = new JavaScriptSerializer();
        try
        {
            lock (gate)
            {
                if (!File.Exists(path)) return "暂无执行记录。";
                foreach (string line in File.ReadLines(path).Reverse().Take(20))
                {
                    try
                    {
                        var row = json.Deserialize<Dictionary<string, object>>(line);
                        if (row == null) continue;
                        object at, goal, reason, id;
                        string label = row.TryGetValue("runId", out id)
                            ? labels.FirstOrDefault(pair => pair.Key == id as string).Value : null;
                        DateTime time;
                        if (row.TryGetValue("atUtc", out at) && DateTime.TryParse(Convert.ToString(at), out time) &&
                            row.TryGetValue("goal", out goal) && row.TryGetValue("stoppedReason", out reason))
                            rows.Add(time.ToLocalTime().ToString("MM-dd HH:mm") + "  " + Status(Convert.ToString(reason)) +
                                " · " + (label ?? "本地任务").Replace("\n", " ").Replace("\r", " "));
                    }
                    catch (ArgumentException) { }
                    catch (InvalidOperationException) { }
                }
            }
        }
        catch (IOException) { return "执行记录读取失败。"; }
        catch (UnauthorizedAccessException) { return "没有执行记录读取权限。"; }
        return rows.Count == 0 ? "暂无有效执行记录。" : String.Join("\n", rows);
    }

    public bool Append(string goal, AgentLoopResult result, TaskRun run = null)
    {
        if (result == null) return false;
        try
        {
            var serializer = new JavaScriptSerializer();
            var entry = new {
                atUtc = DateTime.UtcNow.ToString("o"),
                runId = run == null ? Guid.NewGuid().ToString("N") : run.Id,
                source = run == null ? "local" : run.Source.ToString(),
                goal = "本地任务",
                completed = result.Completed,
                stoppedReason = result.StoppedReason,
                stepCount = result.Steps.Length,
                steps = result.Steps.Select(s => new {
                    step = s.StepNumber, elapsedMs = s.ElapsedMs, tokens = s.Tokens,
                    tool = s.ToolName,
                    risk = s.Risk.ToString(),
                    approved = s.Approved,
                    success = s.Success,
                    reason = s.Reason
                }).ToArray()
            };
            string line = serializer.Serialize(entry) + Environment.NewLine;
            lock (gate)
            {
                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
                {
                    File.Copy(path, path + ".old", true);
                    File.Delete(path);
                }
                File.AppendAllText(path, line, new UTF8Encoding(false));
                if (result.StoppedReason == "notified")
                {
                    labels.Enqueue(new KeyValuePair<string, string>(entry.runId, PersonalityStore.Limit(goal, 80)));
                    if (labels.Count > 20) labels.Dequeue();
                }
            }
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        return true;
    }
}
