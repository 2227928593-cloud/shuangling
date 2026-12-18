using System;
using System.Threading;
using System.Threading.Tasks;

internal static class M4Tests
{
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception("M4 " + name);
    }

    public static void Run()
    {
        string command = FocusTaskRun.Command;
        Check(FocusTaskRun.Matches(" " + command + "。 "), "exact");
        foreach (string s in new[] { "查看专注状态", TodayTaskQuery.UserQuestion, "不要" + command,
            "“" + command + "”", command + "，开始专注", command + "{}", command + "？",
            "get_today_tasks", "workflow", "start_focus", command + command })
        {
            Check(!FocusTaskRun.Matches(s), "intent");
            int reads = 0;
            var tools = new AgentTools(() => "fixture", () => 0);
            FocusStatusQuery.Register(tools, () => { reads++; return new FocusStatusQuery.Snapshot(FocusState.Idle, 0).ToLocalResult(); });
            TodayTaskQuery.Register(tools, () => { reads++; return AgentTools.Denied(); });
            var run = new FocusTaskRun(tools, CancellationToken.None, () => true, () => 0, () => DateTime.Today, () => 0);
            foreach (string proposal in new[] { s, command })
                run.ExecuteAsync(proposal, msg => { throw new Exception("illegal proposal"); }, () => Task.FromResult(true)).Wait();
            Check(reads == 0, "no fallback or replay");
        }
        foreach (string test in new[] { "cancel", "timeout", "new", "closed", "persona" }) Delayed(test);
        foreach (FocusState state in Enum.GetValues(typeof(FocusState))) Case("normal", state);
        foreach (string test in new[] { "failed", "unknown", "missing", "fake", "invalid", "persona", "off", "toggle",
            "focus", "day", "cancel", "timeout", "early", "expired", "wait", "late", "secondFailed", "secondUnknown",
            "secondCancel", "owner", "replay", "firstWait", "firstLate", "secondLate", "lateOwner",
            "focusSubmittedCancel", "focusSubmittedTimeout" })
            Case(test, FocusState.Idle);
        Console.WriteLine("PASS M4 coordinator");
    }

    private static void Delayed(string test)
    {
        bool waiting = test == "cancel" || test == "timeout";
        int generation = 1, revision = 0, reads = 0;
        double elapsed = 0;
        string display = "";
        var cancel = new CancellationTokenSource();
        var gate = new SemaphoreSlim(0);
        var tools = new AgentTools(() => "fixture", () => revision);
        FocusStatusQuery.Register(tools, () => new FocusStatusQuery.Snapshot(FocusState.Idle, 0).ToLocalResult());
        tools.RegisterReadAsync(ToolMetadata.TodayTasks, a => a.Count == 0, async (a, begin) => {
            if (waiting) await gate.WaitAsync();
            if (!begin()) return AgentTools.Denied();
            int id = ++reads;
            if (id == 1 && !waiting) await gate.WaitAsync();
            return new ToolResult(ToolStatus.Success, id == 1 ? "stale" : "fresh");
        });
        Func<int, Task> start = id => new FocusTaskRun(tools, cancel.Token, () => generation == id,
            () => 0, () => DateTime.Today, () => elapsed).ExecuteAsync(FocusTaskRun.Command,
                s => display = s, () => Task.FromResult(true));
        Task old = start(1);
        Check(!old.IsCompleted, "must wait");
        if (test == "cancel") cancel.Cancel();
        if (test == "timeout") elapsed = 120;
        if (test == "persona") revision++;
        if (test == "closed" || test == "new") generation++;
        if (!waiting) display = "";
        if (test == "new") start(2).Wait();
        gate.Release();
        Check(old.Wait(3000) && reads == (waiting ? 0 : generation == 2 && test == "new" ? 2 : 1), test);
        Check(waiting ? display.Contains("未查询") : test == "new" ? display.Contains("fresh") : display == "", test);
        gate.Dispose();
        cancel.Dispose();
    }

    private static void Case(string test, FocusState state)
    {
        int revision = 0, version = 0, first = 0, second = 0, pauses = 0;
        bool owner = true;
        var cancel = new CancellationTokenSource();
        var day = DateTime.Today;
        double seconds = 0;
        var tools = new AgentTools(() => "fixture", () => revision);
        tools.RegisterReadAsync(ToolMetadata.FocusStatus, a => a.Count == 0, (a, begin) => {
            if (test == "firstWait") cancel.Cancel();
            if (test == "firstLate") seconds = 120;
            if (!begin()) return Task.FromResult(AgentTools.Denied());
            first++;
            if (test == "focusSubmittedCancel") cancel.Cancel();
            if (test == "focusSubmittedTimeout") seconds = 120;
            ToolResult result = new FocusStatusQuery.Snapshot(test == "invalid" ? (FocusState)99 : state, 0).ToLocalResult();
            if (test == "failed") result = new ToolResult(ToolStatus.Failed, "空闲");
            if (test == "unknown") result = new ToolResult(ToolStatus.ResultUnknown, "空闲");
            if (test == "fake") result = new ToolResult(ToolStatus.Success, "空闲");
            if (test == "missing") result = null;
            return Task.FromResult(result);
        });
        tools.RegisterReadAsync(ToolMetadata.TodayTasks, a => a.Count == 0, (a, begin) => {
            if (test == "wait") cancel.Cancel();
            if (test == "late") seconds = 120;
            if (!begin()) return Task.FromResult(AgentTools.Denied());
            Check(first == 1 && !begin(), "order and duplicate");
            second++;
            if (test == "secondCancel") cancel.Cancel();
            if (test == "secondLate") seconds = 120;
            if (test == "lateOwner") owner = false;
            return Task.FromResult(new ToolResult(test == "secondFailed" ? ToolStatus.Failed :
                test == "secondUnknown" ? ToolStatus.ResultUnknown : ToolStatus.Success, "private"));
        });
        string display = "";
        var run = new FocusTaskRun(tools, cancel.Token, () => owner, () => version, () => day, () => seconds);
        Func<Task> pause = () => {
            if (++pauses == 2)
            {
                if (test == "persona") revision++;
                if (test == "off" || test == "toggle") tools.SetEnabled(TodayTaskQuery.ToolName, false);
                if (test == "toggle") tools.SetEnabled(TodayTaskQuery.ToolName, true);
                if (test == "focus") version++;
                if (test == "day") day = day.AddDays(1);
                if (test == "cancel") cancel.Cancel();
                if (test == "timeout") seconds = 120;
                if (test == "owner") owner = false;
            }
            return Task.FromResult(true);
        };
        if (test == "early") cancel.Cancel();
        if (test == "expired") seconds = 120;
        Action execute = () => run.ExecuteAsync(FocusTaskRun.Command, s => display = s, pause).GetAwaiter().GetResult();
        if (test == "replay") Parallel.Invoke(execute, execute);
        execute();
        bool success = (test == "normal" || test == "replay") && state == FocusState.Idle;
        Check(first == (test == "early" || test == "expired" || test.StartsWith("first") ? 0 : 1), test + " first");
        Check(second == (success || test.StartsWith("second") || test == "lateOwner" ? 1 : 0), test + " second");
        Check(display.Contains("private") == success, test + " privacy");
        if (test.StartsWith("focusSubmitted"))
            Check(display.Contains("专注查询已提交") && display.Contains("未查询今日任务") && !display.Contains("空闲"), test);
        if (test == "secondCancel" || test == "secondLate")
            Check(display.Contains("空闲") && display.Contains("已提交查询") && display.Contains("已丢弃"), test);
        if (test == "early" || test == "expired" || test == "wait" || test == "late")
            Check(display.Contains("未查询今日任务") && !display.Contains("已提交"), test);
        if (test == "secondFailed" || test == "secondUnknown")
            Check(display.Contains("空闲") && display.Contains(test == "secondFailed" ? "失败" : "未知"), test);
        cancel.Dispose();
    }
}
