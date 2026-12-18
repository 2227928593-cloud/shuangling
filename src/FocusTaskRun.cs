using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

// One instance owns both private requests. No external step, arguments or resume entry point.
internal sealed class FocusTaskRun
{
    internal const string Command = "查看专注状态，如果空闲就列出今天未完成的学习任务";
    internal readonly Guid RunId = Guid.NewGuid();
    private readonly AgentTools tools;
    private readonly AgentTools.Request focus, tasks;
    private readonly CancellationToken token;
    private readonly Func<bool> owner;
    private readonly Func<int> version;
    private readonly Func<DateTime> today;
    private readonly Func<double> seconds;
    private readonly DateTime day;
    internal string Outcome { get; private set; }
    private int started, submitted, snapshotVersion;

    internal static bool Matches(string text)
    {
        string value = (text ?? "").Trim();
        return value == Command || value == Command + "。";
    }

    internal FocusTaskRun(AgentTools tools, CancellationToken token, Func<bool> owner,
        Func<int> version, Func<DateTime> today, Func<double> seconds)
    {
        Outcome = "failed";
        this.tools = tools;
        this.token = token;
        this.owner = () => owner() && tools.CurrentPersona(focus);
        this.version = version;
        this.today = today;
        this.seconds = seconds;
        day = today();
        focus = tools.BeginRequest(ToolIntent.GetFocusStatus, false, RunId);
        tasks = tools.BeginRequest(ToolIntent.TodayTasks);
    }

    private string StopReason(bool second)
    {
        if (token.IsCancellationRequested) return "已取消";
        if (seconds() >= 120) return "查询超时";
        if (day != today()) return "日期已变化";
        if (second && version() != snapshotVersion) return "专注状态已变化";
        if (!tools.TryPresent(focus, ToolAccess.ReadOnly, delegate {}) ||
            (second && !tools.TryPresent(tasks, ToolAccess.ReadOnly, delegate {}))) return "工具权限已变化";
        return null;
    }

    private Task<ToolResult> Read(AgentTools.Request request, int step)
    {
        var call = new AgentToolCall(request.ToolName, new Dictionary<string, object>());
        return tools.ExecuteAsync(request, call, null, null, delegate {
            // Called inside AgentTools' permission lock immediately before the synchronous read.
            if (!owner() || StopReason(step == 2) != null ||
                Interlocked.CompareExchange(ref submitted, step, step - 1) != step - 1) return false;
            if (step == 1) snapshotVersion = version();
            return true;
        });
    }

    private static string Failure(ToolResult result)
    {
        return result == null || result.Status == ToolStatus.ResultUnknown || result.Status == ToolStatus.Success
            ? "结果未知" : "失败";
    }

    internal async Task ExecuteAsync(string command, Action<string> show, Func<Task> pause)
    {
        if (Interlocked.Exchange(ref started, 1) != 0 || !Matches(command) || !owner()) return;
        string receipt = "";
        for (int step = 1; step <= 2; step++)
        {
            bool second = step == 2;
            var request = second ? tasks : focus;
            if (!tools.TryPresent(focus, ToolAccess.ReadOnly, delegate {
                if (owner()) show(receipt + (second ? "第 2 步：查询今日学习任务…" : "第 1 步：查询专注状态…"));
            }))
            {
                tools.Reject(request);
                if (owner()) show(receipt + "工具权限已变化，未查询今日任务。");
                return;
            }
            await pause();
            if (!owner()) return;
            ToolResult result = null;
            if (StopReason(second) == null) result = await Read(request, step);
            else tools.Reject(request);
            if (!owner()) return;

            string reason = StopReason(second);
            if (reason != null)
            {
                show(receipt + reason + (submitted == 2 ? "，今日任务已提交查询，结果已丢弃。" :
                    !second && submitted == 1 ? "，专注查询已提交，结果已丢弃。未查询今日任务。" : "，未查询今日任务。"));
                return;
            }
            if (submitted != step || result == null || result.Status != ToolStatus.Success ||
                String.IsNullOrWhiteSpace(result.Text) || (!second && !(result is FocusStatusQuery.LocalResult)))
            {
                show(receipt + (second ? "今日任务查询" : "专注查询") + Failure(result) +
                    (second ? "。" : "，未查询今日任务。"));
                return;
            }
            if (second || !((FocusStatusQuery.LocalResult)result).Idle)
            {
                if (!tools.TryPresent(request, ToolAccess.ReadOnly, delegate {
                    if (!owner()) return;
                    string stop = StopReason(second);
                    Outcome = stop == null ? "completed" : "cancelled";
                    show(receipt + (stop == null ? result.Text + (second ? "" : "，未查询今日任务。")
                        : stop + "，已丢弃本步结果。"));
                }) && owner()) show(receipt + "工具权限已变化，查询已停止。");
                return;
            }
            receipt = result.Text + "\n";
        }
    }
}
