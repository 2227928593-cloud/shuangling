using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class AgentLoopOptions
{
    public AgentSession Session;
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
        Reason = !approved ? "user_denied" : success ? "completed" : reason;
        OutcomeSummary = outcomeSummary ?? "";
    }

    public string FormatLine()
    {
        var sb = new StringBuilder();
        sb.Append("[步骤 ").Append(StepNumber).Append("] ");
        if (!String.IsNullOrEmpty(Thought))
            sb.Append(Thought).Append(" → ");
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
        int maxSteps = Math.Max(1, Math.Min(12, opts.MaxSteps));
        string catalogText = BuildToolCatalogText();
        var traces = new List<AgentStepTrace>();
        var serializer = new JavaScriptSerializer();

        var session = opts.Session;
        string expectedWindow = "";
        bool requireMaximized = false;
        if (session != null)
            await session.Update(session.State.revision == 0 ? "start" : "resume").ConfigureAwait(false);
        DesktopSnapshot currentSnapshot = await perception.CaptureAsync(opts.IncludeScreenshot, true, 1280, cancel).ConfigureAwait(false);
        bool needRefreshBeforePlan = false;

        for (int step = session == null ? 1 : session.State.next; step <= maxSteps; step++)
        {
            cancel.ThrowIfCancellationRequested();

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
            AgentStepPlan plan = await planner(planCtx, cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if (plan == null)
            {
                return new AgentLoopResult(false, "empty_plan", "模型没有返回有效的下一步计划，已停止执行。",
                    "calm", "idle", traces.ToArray(), currentSnapshot);
            }
            plan.Normalize();

            if (plan.Done ? plan.Tool.Length != 0 || plan.Reply.Length == 0 : plan.Tool.Length == 0)
                return new AgentLoopResult(false, "invalid_plan", "模型未返回有效操作或完成回执，已停止。",
                    "calm", "idle", traces.ToArray(), currentSnapshot);

            if (session != null && session.Pause)
                return new AgentLoopResult(false, "paused", "已暂停，没有提交新的操作。", "calm", "idle", traces.ToArray(), currentSnapshot);
            if (plan.Done)
            {
                if (session != null)
                {
                    bool verified = true;
                    if (expectedWindow.Length > 0)
                    {
                        var fresh = await perception.CaptureAsync(false, false, 640, cancel).ConfigureAwait(false);
                        var fg = fresh.Foreground;
                        verified = goal.IndexOf(expectedWindow, StringComparison.OrdinalIgnoreCase) >= 0 && fg != null && !fg.IsSelf && (!requireMaximized || fg.IsMaximized) &&
                            (fg.Title.IndexOf(expectedWindow, StringComparison.OrdinalIgnoreCase) >= 0 ||
                             fg.ProcessName.IndexOf(expectedWindow, StringComparison.OrdinalIgnoreCase) >= 0);
                    }
                    else if (session.State.resumed && session.State.steps.Any(s => s.tool == "focus_window" || s.tool == "maximize_window"))
                        verified = false;
                    await session.Update("finish", verified: verified, ms: watch.ElapsedMilliseconds, tokens: planCtx.Tokens).ConfigureAwait(false);
                    if (session.State.phase != "completed")
                        return new AgentLoopResult(false, "unknown", "缺少目标达成的证据，请检查实际结果。", "calm", "inspect", traces.ToArray(), currentSnapshot);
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

            string argsSummary = "{}";
            try { argsSummary = serializer.Serialize(plan.Arguments ?? new Dictionary<string, object>()); }
            catch (Exception) { argsSummary = "{...}"; }

            ActionRiskLevel risk = DesktopActions.ClassifyRisk(plan.Tool, plan.Arguments);
            bool needsConfirm = risk == ActionRiskLevel.HighRisk ||
                (risk == ActionRiskLevel.Standard && !opts.AutoApproveStandard);

            if (session != null)
            {
                if (risk != ActionRiskLevel.ReadOnly && (session.State.phase == "replan" || (session.State.resumed && session.State.wrote)))
                    return new AgentLoopResult(false, "unknown", "为避免重复或扩大操作，本次只允许只读检查。", "calm", "inspect", traces.ToArray(), currentSnapshot);
                if (plan.Tool == "wait")
                {
                    var duration = System.Text.RegularExpressions.Regex.Match(goal, @"等待\s*(\d+)\s*毫秒");
                    if (duration.Success && duration.Groups[1].Value != DesktopActions.ReadInt(plan.Arguments, "ms", 1000).ToString())
                        return new AgentLoopResult(false, "unknown", "等待时长与目标不一致。", "calm", "idle", traces.ToArray(), currentSnapshot);
                }
                await session.Update("approval", plan.Tool).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
            }
            bool approved = true;
            if (needsConfirm)
            {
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

            if (session != null)
            {
                if (session.Pause)
                    return new AgentLoopResult(false, "paused", "已暂停，原授权不会保留。", "calm", "idle", traces.ToArray(), currentSnapshot);
                await session.Update("submit", plan.Tool, risk == ActionRiskLevel.ReadOnly).ConfigureAwait(false);
                if (session.State.phase != "submitted") throw new PythonPlannerException("任务状态不允许提交。");
                cancel.ThrowIfCancellationRequested();
            }
            DesktopActionOutcome outcome = String.Equals(plan.Tool, "run_workflow", StringComparison.OrdinalIgnoreCase)
                ? await actions.ExecuteRunWorkflowAsync(DesktopActions.ReadString(plan.Arguments, "name"), cancel,
                    opts.AutoApproveStandard, confirmAsync).ConfigureAwait(false)
                : await actions.ExecuteAsync(plan.Tool, plan.Arguments, opts.IncludeScreenshot, cancel).ConfigureAwait(false);
            var stepTrace = new AgentStepTrace(step, plan.Thought, plan.Tool, argsSummary, risk, true, outcome.Success, outcome.Summary, outcome.Reason);
            stepTrace.ElapsedMs = watch.ElapsedMilliseconds;
            stepTrace.Tokens = planCtx.Tokens;
            if (session != null)
            {
                if (plan.Tool == "focus_window" || plan.Tool == "maximize_window")
                {
                    expectedWindow = DesktopActions.ReadString(plan.Arguments, "query");
                    requireMaximized = plan.Tool == "maximize_window";
                }
                await session.Update("receipt", reason: outcome.Reason, ms: stepTrace.ElapsedMs, tokens: planCtx.Tokens).ConfigureAwait(false);
            }
            traces.Add(stepTrace);
            if (onProgress != null) onProgress(stepTrace);

            if (!outcome.Success && session != null && session.State.phase == "replan")
            {
                needRefreshBeforePlan = true;
                continue;
            }
            if (!outcome.Success)
                return new AgentLoopResult(false, outcome.Reason, outcome.Summary, "calm", "inspect", traces.ToArray(), currentSnapshot);
            cancel.ThrowIfCancellationRequested();
            if (outcome.UpdatedSnapshot != null)
            {
                currentSnapshot = outcome.UpdatedSnapshot;
                needRefreshBeforePlan = false;
            }
            else if (!String.Equals(plan.Tool, "wait", StringComparison.OrdinalIgnoreCase))
            {
                needRefreshBeforePlan = true;
            }
        }

        return new AgentLoopResult(false, "max_steps_reached",
            "已达到单次任务最大步数上限（" + maxSteps + " 步），为防止死循环已自动停止。",
            "calm", "idle", traces.ToArray(), currentSnapshot);
    }
}

internal sealed class AgentRunLog
{
    private const long MaxBytes = 524288;
    private readonly string path;
    private readonly object gate = new object();

    public AgentRunLog(string directory)
    {
        path = Path.Combine(directory, "agent-runs.jsonl");
    }

    public string FilePath { get { return path; } }

    public static string Status(string reason)
    {
        switch (reason)
        {
            case "paused": return "已暂停";
            case "completed": return "成功";
            case "cancelled": return "已取消或超时";
            case "user_denied": return "已拒绝";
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
                        object at, goal, reason;
                        DateTime time;
                        if (row.TryGetValue("atUtc", out at) && DateTime.TryParse(Convert.ToString(at), out time) &&
                            row.TryGetValue("goal", out goal) && row.TryGetValue("stoppedReason", out reason))
                            rows.Add(time.ToLocalTime().ToString("MM-dd HH:mm") + "  " + Status(Convert.ToString(reason)) +
                                " · " + Convert.ToString(goal).Replace("\n", " ").Replace("\r", " "));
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

    public bool Append(string goal, AgentLoopResult result)
    {
        if (result == null) return false;
        try
        {
            var serializer = new JavaScriptSerializer();
            var entry = new {
                atUtc = DateTime.UtcNow.ToString("o"),
                goal = PersonalityStore.Limit((goal ?? "").Trim(), 200),
                completed = result.Completed,
                stoppedReason = result.StoppedReason,
                stepCount = result.Steps.Length,
                steps = result.Steps.Select(s => new {
                    step = s.StepNumber, elapsedMs = s.ElapsedMs, tokens = s.Tokens,
                    tool = s.ToolName,
                    risk = s.Risk.ToString(),
                    approved = s.Approved,
                    success = s.Success,
                    reason = s.Reason,
                    outcome = PersonalityStore.Limit(s.OutcomeSummary, 160)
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
            }
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        return true;
    }
}
