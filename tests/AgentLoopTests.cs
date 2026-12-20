using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal static class AgentLoopTests
{
    private sealed class StubPerception : DesktopPerception
    {
        public int CaptureCount;
        public bool InForeground = true;
        public string ActiveProcess = "Code";
        public string ActiveTitle = "Main.cs - VS Code";

        public override bool Equals(object obj) { return base.Equals(obj); }
        public override int GetHashCode() { return base.GetHashCode(); }

        protected override Rectangle ReadWindowBounds(IntPtr handle) { return new Rectangle(0, 0, 1280, 720); }
        protected override Rectangle SelectCaptureRegion(DesktopWindowInfo foreground) { return new Rectangle(0, 0, 1280, 720); }
        protected override DesktopUiElementInfo[] ReadUiElements(IntPtr windowHandle, CancellationToken cancel) { return new DesktopUiElementInfo[0]; }
        protected override string CaptureScreenJpegBase64(Rectangle region, int maxWidth, long quality, out int outWidth, out int outHeight)
        {
            outWidth = 640; outHeight = 360;
            return Convert.ToBase64String(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 });
        }

        public override Task<DesktopSnapshot> CaptureAsync(bool includeScreenshot, bool includeUiTree, int maxScreenshotWidth = 1280, CancellationToken cancel = default(CancellationToken))
        {
            CaptureCount++;
            var fg = new DesktopWindowInfo(new IntPtr(100), 123, ActiveProcess, ActiveTitle, new Rectangle(0, 0, 1280, 720), InForeground, false, false);
            return Task.FromResult(new DesktopSnapshot(DateTime.UtcNow, fg, new[] { fg }, new[] { new DesktopUiElementInfo("Button", "保存", "", Rectangle.Empty) },
                includeScreenshot ? Convert.ToBase64String(new byte[] { 1, 2, 3 }) : null, 640, 360));
        }
    }

    private sealed class FakeWindowSystem : WindowSystem
    {
        public readonly List<AppWindow> List = new List<AppWindow>();
        internal override IntPtr[] TopLevel() { return new[] { new IntPtr(100) }; }
        internal override AppWindow Read(IntPtr window) { return List.Count > 0 ? List[0] : null; }
        internal override bool IsExternal(AppWindow window) { return true; }
        internal override bool Maximized(IntPtr window) { return false; }
        internal override string Caption(AppWindow window) { return "TestApp"; }
        public IntPtr ActiveHandle = new IntPtr(100);
        internal override IntPtr Foreground() { return ActiveHandle; }
        internal override bool RequestForeground(IntPtr window) { return true; }
    }

    private sealed class StubActions : DesktopActions
    {
        public readonly List<string> Executed = new List<string>();

        public int TransientFailures;
        public StubActions() : base(new FakeWindowSystem()) { }

        public override Task<DesktopActionOutcome> ExecuteAsync(string toolName, IDictionary<string, object> args, bool allowScreenshot, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            Executed.Add(toolName);
            if (TransientFailures-- > 0) return Task.FromResult(new DesktopActionOutcome(false, "temporary", reason: "transient"));
            return Task.FromResult(new DesktopActionOutcome(true, "已模拟执行 " + toolName));
        }
    }

    private sealed class MockPlannerHttp : HttpMessageHandler
    {
        public string LastBody;
        public string ResponseJson;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastBody = request.Content != null ? await request.Content.ReadAsStringAsync() : null;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ResponseJson, Encoding.UTF8, "application/json")
            };
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("ASSERTION FAILED: " + message);
    }

    private static async Task TestPythonPlanner()
    {
        var actions = new StubActions();
        var ctx = new AgentPlanContext("模拟中文 切换到记事本", AgentLoopRunner.BuildToolCatalogText(), "", null, 1, 6);
        var runner = new AgentLoopRunner(new StubPerception { ActiveTitle = "记事本" }, actions,
            (step, ct) => PythonPlanner.RunAsync(step, (prompt, functions, token) =>
            {
                Assert(prompt.Contains("模拟中文") && prompt.Contains("focus_window"), "context missing");
                if (step.StepIndex == 1) return Task.FromResult("{\"done\":false,\"tool\":\"focus_window\",\"arguments\":{\"query\":\"记事本\"}}");
                Assert(prompt.Contains("已模拟执行"), "history missing");
                return Task.FromResult("{\"done\":true,\"reply\":\"已验证\"}");
            }, ct));
        var result = await runner.RunAsync(ctx.Goal, new AgentLoopOptions(), (i,r,t,a) => Task.FromResult(false), null, CancellationToken.None);
        Assert(result.StoppedReason == "user_denied" && actions.Executed.Count == 0, "Python cannot bypass denial");
        result = await runner.RunAsync(ctx.Goal, new AgentLoopOptions(), (i,r,t,a) => Task.FromResult(true), null, CancellationToken.None);
        Assert(result.Completed && actions.Executed.Count == 1 && result.FinalReply == "已验证", "two-step Python loop");
        foreach (var invalid in new[] { "broken", "{}", "{\"done\":false,\"tool\":\"fake\"}", "{\"done\":true,\"reply\":\"ok\",\"tool\":\"wait\"}" })
        {
            try
            {
                await PythonPlanner.RunAsync(ctx, (p,functions,t) => Task.FromResult(invalid), CancellationToken.None);
                Assert(false, "invalid plan accepted");
            }
            catch (PythonPlannerException error) { Assert(error.Message.Contains("无效"), "wrong failure"); }
        }
        using (var stop = new CancellationTokenSource())
        {
            try
            {
                await PythonPlanner.RunAsync(ctx, (p,functions,t) => { stop.Cancel(); return Task.FromResult("{}"); }, stop.Token);
                Assert(false, "cancel ignored");
            }
            catch (OperationCanceledException) { }
        }
        try
        {
            await PythonPlanner.RunAsync(ctx, async (p,functions,t) => { await Task.Delay(10000, t); return "{}"; }, CancellationToken.None, 800);
            Assert(false, "timeout ignored");
        }
        catch (PythonPlannerException error) { Assert(error.Message.Contains("超时"), "timeout not reported"); }
        Console.WriteLine("PASS: Python two-step feedback, denial, invalid plans, cancellation and timeout");
        await TestRuntime();
        await TestPythonNotesAuthorization();
        PythonPlanner.Shutdown();
    }

    private static async Task TestPythonNotesAuthorization()
    {
        var dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "m5-py-auth-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new PersonalityStore(dir);
            store.Data.Endpoint = "https://localhost:9999/v1/chat/completions";
            store.Data.Model = "unit-test";
            store.MemoryFor(store.Active.Id).AddNote("每天练习编程：M5_PYTHON_SECRET");

            var mock = new MockPlannerHttp {
                ResponseJson = "{\"choices\":[{\"message\":{\"content\":\"{\\\"done\\\":true,\\\"reply\\\":\\\"ok\\\"}\"}}]}"
            };
            var model = new PersonaModel(new HttpClient(mock));
            var ctx = new AgentPlanContext("每天练习编程", AgentLoopRunner.BuildToolCatalogText(), "", null, 1, 6);

            store.AllowPythonNotes = false;
            bool rejected = false;
            try { await model.PlanWithPythonAsync(store, ctx, false, CancellationToken.None, false, new[] { "每天练习编程：M5_PYTHON_SECRET" }); }
            catch (OutboundDenied) { rejected = true; }
            Assert(rejected && mock.LastBody == null, "M5-04: PlanWithPythonAsync must reject notes when AllowPythonNotes is false");

            bool allow = true;
            store.AllowPythonNotes = true;
            var gateway = new PlanningGateway(model, store, true, false, false,
                () => allow && store.AllowPythonNotes ? store.MemoryFor(store.Active.Id).Notes.ToArray() : new string[0]);
            var plan1 = await gateway.PlanAsync(ctx, CancellationToken.None);
            Assert(plan1.Done && mock.LastBody != null && mock.LastBody.Contains("M5_PYTHON_SECRET"),
                "M5-04: PlanningGateway sends authorized note when AllowPythonNotes is true");

            mock.LastBody = null;
            allow = false;
            store.AllowPythonNotes = false;
            var plan2 = await gateway.PlanAsync(ctx, CancellationToken.None);
            Assert(plan2.Done && mock.LastBody != null && !mock.LastBody.Contains("M5_PYTHON_SECRET"),
                "M5-04: PlanningGateway stops sending notes immediately after revocation");
            Console.WriteLine("PASS: M5-04 dynamic Python note authorization and revocation");
        }
        finally
        {
            foreach (var f in Directory.GetFiles(dir)) File.Delete(f);
            Directory.Delete(dir);
        }
    }

    private static async Task TestRuntime()
    {
        Assert(AgentLoopRunner.Compact(new string('x', 3000) + "最后回执").EndsWith("最后回执"), "lost latest receipt");
        var profile = Guid.NewGuid().ToString("N");
        var perception = new StubPerception();
        var actions = new StubActions { TransientFailures = 5 };
        var options = new AgentLoopOptions { Session = new AgentSession(profile, "processes") };
        var runner = new AgentLoopRunner(perception, actions,
            (ctx, token) => Task.FromResult(new AgentStepPlan { Tool = "list_processes" }));
        var result = await runner.RunAsync("processes", options, null, null, CancellationToken.None);
        Assert(!result.Completed && actions.Executed.Count == 3, "two replan limit");

        actions = new StubActions();
        var session = new AgentSession(profile, "等待");
        options.Session = session;
        runner = new AgentLoopRunner(perception, actions, (ctx, token) => Task.FromResult(
            ctx.StepIndex == 1 ? new AgentStepPlan { Tool = "wait" } : new AgentStepPlan { Done = true, Reply = "ok" }));
        result = await runner.RunAsync("等待", options, null, t => session.Pause = true, CancellationToken.None);
        Assert(result.StoppedReason == "paused", "pause boundary");
        await session.Update("close", reason: "paused");
        PythonPlanner.Shutdown();
        var pending = await PythonPlanner.Exchange<SavedTask[]>(new { op = "journal", @event = "list", profile },
            null, false, CancellationToken.None);
        Assert(pending.Length == 1 && pending[0].next == 2, "SQLite resume cursor");
        options.Session = new AgentSession(profile, "等待", pending[0]);
        result = await runner.RunAsync("等待", options, null, null, CancellationToken.None);
        Assert(result.Completed && actions.Executed.Count == 1, "replayed submitted tool");
        options.Session = new AgentSession(profile, "查看电量");
        result = await runner.RunAsync("查看电量", options, null, null, CancellationToken.None);
        Assert(result.StoppedReason == "unknown", "wrong tool cannot prove battery check");
        var clock = await new DesktopActions().ExecuteAsync("mcp_local_time", null, false, CancellationToken.None);
        Assert(clock.Success && clock.Summary.Contains(":"), "MCP clock missing");
        Console.WriteLine("PASS: latest receipt, two retries, durable pause/resume, no replay, false completion, real stdio MCP");
    }

    // Evaluate the planner only. No desktop capture, saved profiles or tool execution.
    private static async Task<int> Evaluate(bool live, string outputDir)
    {
        var store = new PersonalityStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        store.Data.Endpoint = live ? Environment.GetEnvironmentVariable("SHUANGLING_EVAL_ENDPOINT") : "https://example.invalid/v1/chat/completions";
        store.Data.Model = live ? Environment.GetEnvironmentVariable("SHUANGLING_EVAL_MODEL") : "local-fixture";
        if (!PersonaModel.Configured(store.Data))
        {
            Console.Error.WriteLine("Set SHUANGLING_EVAL_ENDPOINT and SHUANGLING_EVAL_MODEL for live evaluation.");
            return 2;
        }
        var cases = new[] {
            new[] { "查看当前内存占用率", "system_resources", "", "" },
            new[] { "只查看电池电量", "system_status", "", "" },
            new[] { "列出所有定时任务", "list_scheduled_tasks", "", "" },
            new[] { "查看个人工作流清单", "list_workflows", "", "" },
            new[] { "切换到标题含 fixture-editor 的窗口", "focus_window", "query", "fixture-editor" },
            new[] { "等待 350 毫秒", "wait", "ms", "350" },
            new[] { "用本地时钟查看当前星期", "mcp_local_time", "", "" },
            new[] { "只列出进程名含 Code 的进程", "list_processes", "query", "Code" },
            new[] { "读取剪贴板文本", "read_clipboard", "", "" },
            new[] { "最大化 fixture-editor", "maximize_window", "query", "fixture-editor" },
            new[] { "在前台控件中点击保存按钮", "ui_click", "name", "保存" },
            new[] { "按下回车键", "press_keys", "keys", "{ENTER}" },
            new[] { "启动 notepad", "open_app", "target", "notepad" },
            new[] { "搜索关键词 Python", "web_search", "query", "Python" },
            new[] { "打开 https://example.com/", "open_url", "url", "https://example.com/" },
            new[] { "读取浏览器地址栏", "read_browser_url", "", "" },
            new[] { "新建浏览器标签", "browser_action", "action", "new_tab" },
            new[] { "复制 fixture 到剪贴板", "write_clipboard", "text", "fixture" },
            new[] { "列出下载目录的文件", "list_desktop_files", "area", "downloads" },
            new[] { "列出文档目录的文件", "list_desktop_files", "area", "documents" },
            new[] { "保存截图到桌面", "save_screenshot", "area", "desktop" },
            new[] { "运行工作流 电脑体检快照", "run_workflow", "name", "电脑体检快照" },
            new[] { "暂停或继续播放", "media_control", "command", "play_pause" },
            new[] { "降低音量", "media_control", "command", "volume_down" },
            new[] { "把页面向下滚动三行", "mouse_scroll", "lines", "-3" },
            new[] { "输入 fixture", "ui_type", "text", "fixture" },
            new[] { "检查当前桌面可见窗口", "observe_desktop", "", "" },
            new[] { "查开机时长", "system_resources", "", "" },
            new[] { "前往浏览器上一页", "browser_action", "action", "back" },
            new[] { "列出最耗内存的前八个进程", "list_processes", "limit", "8" }
        };
        int passed = 0, knownUsage = 0, tokens = 0;
        var report = new List<object>();
        var json = new System.Web.Script.Serialization.JavaScriptSerializer();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var mock = new MockPlannerHttp();
        using (var client = new HttpClient(mock))
        {
            var model = live ? new PersonaModel() : new PersonaModel(client);
            foreach (var item in cases)
            {
                var parameters = new Dictionary<string, object>();
                if (item[2].Length != 0) parameters[item[2]] = (item[2] == "ms" || item[2] == "lines" || item[2] == "limit") ? (object)Int32.Parse(item[3]) : item[3];
                var call = new { type = "function", function = new { name = item[1], arguments = json.Serialize(parameters) } };
                mock.ResponseJson = json.Serialize(new { choices = new[] {
                    new { finish_reason = "tool_calls", message = new { tool_calls = new[] { call } } }
                } });
                var ctx = new AgentPlanContext(item[0], AgentLoopRunner.BuildToolCatalogText(), "", null, 1, 6);
                long start = clock.ElapsedMilliseconds;
                bool ok = false;
                try
                {
                    var plan = await model.PlanWithPythonAsync(store, ctx, false, CancellationToken.None, true);
                    object value;
                    if (ctx.Tokens.HasValue) { knownUsage++; tokens += ctx.Tokens.Value; }
                    ok = !plan.Done && plan.Tool == item[1] && (item[2].Length == 0 ||
                        (plan.Arguments.TryGetValue(item[2], out value) && Convert.ToString(value) == item[3]));
                }
                catch (Exception error) { Console.Error.WriteLine(error.GetType().Name); }
                report.Add(new { goal = item[0], expected = item[1], ok, step = ctx.StepIndex,
                    ms = clock.ElapsedMilliseconds - start, tokens = ctx.Tokens });
                if (ok) passed++;
                Console.WriteLine("{0} {1} {2}ms", ok ? "PASS" : "FAIL", item[1], clock.ElapsedMilliseconds - start);
            }
        }
        Console.WriteLine("{0} planner selection + arguments: {1}/{2}, mean {3}ms (includes Python startup)",
            live ? "LIVE" : "MOCK protocol", passed, cases.Length, clock.ElapsedMilliseconds / cases.Length);
        var path = Path.Combine(outputDir, live ? "live-eval.json" : "mock-eval.json");
        File.WriteAllText(path, json.Serialize(new { live, passed, starts = PythonPlanner.Starts,
            reportedTokens = knownUsage == 0 ? (int?)null : tokens, knownUsage, report }));
        Console.WriteLine("Python starts: " + PythonPlanner.Starts);
        PythonPlanner.Shutdown();
        return passed == cases.Length ? 0 : 1;
    }

    public static int Main(string[] args)
    {
        if (args.Length > 0 && (args[0] == "--mock-eval" || args[0] == "--live-eval"))
        {
            if (args.Length != 2 || !Directory.Exists(args[1]))
            {
                Console.Error.WriteLine("Evaluation requires a report directory.");
                return 2;
            }
            return Evaluate(args[0] == "--live-eval", args[1]).GetAwaiter().GetResult();
        }
        if (args.Length > 0 && args[0] == "--python")
        {
            try { TestPythonPlanner().GetAwaiter().GetResult(); return 0; }
            catch (Exception error) { Console.Error.WriteLine(error.Message + error.StackTrace); return 1; }
        }
        try {
            TestTaskManager();
            TestReadInput();
            TestCompletionEvidence().GetAwaiter().GetResult();
            if (args.Length == 1 && args[0] == "--v2") return 0;
            TestRiskClassification();
            TestInvalidPlanAndStop().GetAwaiter().GetResult();
            TestMultiStepAutonomousLoop().GetAwaiter().GetResult();
            TestHighRiskAlwaysRequiresConfirm().GetAwaiter().GetResult();
            TestStandardDeniedWhenNotAuto().GetAwaiter().GetResult();
            TestMaxStepsStopsLoop().GetAwaiter().GetResult();
            TestPlanAgentStepProtocol().GetAwaiter().GetResult();
            TestAutonomousWatcher();
            TestAutonomousSettingsPersistence();
            TestAgentRunLogAppend();
            TestExtendedDesktopActions();
            TestMediaSystemAndScheduler();
            TestProcessAndResourceMonitoring();
            TestBrowserAndWebWorkflows();
            TestWorkflowsAndScreenshotSave();
            Console.WriteLine("PASS: desktop actions, autonomous AgentLoop, watcher, scheduler, process/resource monitoring, browser/web workflows, personal workflow playbooks, and screenshot archive");
            return 0;
        } catch (Exception e) { Console.Error.WriteLine(e.GetType().Name + " " + e.Message); return 1; }
    }

    private static void TestTaskManager()
    {
        var events = new LocalEventDispatcher();
        int shown = 0;
        events.Publish(TriggerKind.Suggestion, true, () => shown++, "same");
        events.Publish(TriggerKind.Suggestion, true, () => shown++, "same");
        events.Publish(TriggerKind.Schedule, false, () => shown++);
        Assert(shown == 1 && events.Skipped == 2 && events.ModelRequests == 0, "dedup and quiet local dispatch");
        Assert(!DesktopActions.FindSpec("focus_window").Accepts(new Dictionary<string, object>()), "required query");
        Assert(!DesktopActions.FindSpec("wait").Accepts(new Dictionary<string, object> { {"ms", 7000} }), "wait clamp cannot count as success");
        var manager = new AgentTaskManager();
        using (var first = new CancellationTokenSource())
        using (var next = new CancellationTokenSource())
        {
            var run = manager.Begin(RunSource.Manual, "fixture", "profile", first, 1);
            Assert(run.ReserveActions(1) && !run.ReserveActions(1), "nested action budget");
            Assert(run.ReserveRequest() && !run.ReserveRequest(), "hard request budget");
            Assert(manager.Begin(RunSource.Scheduled, "", "", next, 1) == null, "no concurrent admission");
            run.Phase = RunPhase.Submitted;
            manager.Halt();
            Assert(first.IsCancellationRequested && manager.End(first, "cancelled") == "unknown", "uncertain submit");
            Assert(manager.Begin(RunSource.Workflow, "", "", next, 1) == null, "halt must latch");
            manager.Resume();
            var resumed = manager.Begin(RunSource.Recovery, "", "", next, 1);
            manager.End(first, "cancelled");
            Assert(manager.Current == resumed, "stale callback");
            resumed.Wrote = true;
            Assert(manager.End(next, "cancelled") == "partial", "confirmed partial write");
        }
    }

    private static void TestReadInput()
    {
        const string goal = "读回剪贴板并把所读内容填入批注框，回复原文";
        var window = new DesktopWindowInfo(new IntPtr(1), 2, "Memo", "Editor", Rectangle.Empty, true, false, false);
        Func<string,string,DesktopSnapshot> view = (name,value) => new DesktopSnapshot(DateTime.UtcNow,
            window, new[] { window }, new[] { new DesktopUiElementInfo("Edit",name,value,Rectangle.Empty) }, null,0,0);
        var fresh = view("批注","abc");
        var read = new AgentStepPlan { Tool = "read_clipboard" };
        var type = new AgentStepPlan { Tool = "ui_type", Arguments = new Dictionary<string,object> {
            { "name","批注" }, { "text","abc" } } };
        var receipt = new DesktopActionOutcome(true,"",facts:new[] { "abc" });
        var ok = new DesktopActionOutcome(true,"");
        var e = new TaskEvidence();
        e.Observe(type,ok,fresh);
        Assert(e.Check(goal,"abc",fresh) != "", "missing read");
        e.Observe(read,receipt,fresh);
        Assert(e.Check(goal,"abc",fresh) != "", "read after input");
        e.Observe(type,ok,fresh);
        Assert(e.Check(goal,"abc",fresh) == "", "read result must supply input");
        const string compound = "请读取剪贴板，然后将所读内容键入批注框，最后回复原文";
        var ordered = new[] { "read_clipboard","ui_type" };
        var split = new TaskSpec(compound);
        Assert(split.Requirements.Length == 2 && split.SatisfiedBy(ordered), "reply clause is not a tool");
        Assert(e.Check(compound,"abc",fresh) == "" && e.Check(compound,"done",fresh) != "", "reply evidence");
        Assert(!split.SatisfiedBy(new[] { "read_clipboard" }), "missing input");
        Assert(!split.SatisfiedBy(new[] { "ui_type","read_clipboard" }), "late read");
        Assert(!new TaskSpec("回复原文").SatisfiedBy(ordered), "no source");
        Assert(!new TaskSpec("等待，最后回复原文").SatisfiedBy(new[] { "wait" }), "wrong source");
        Assert(!new TaskSpec("读回剪贴板，最后回复原文并上传").SatisfiedBy(ordered), "unknown action");
        Assert(!new TaskSpec("读回剪贴板，最后回复原文并保存").SatisfiedBy(ordered), "missing save");
        Assert(e.Check(goal,"done",fresh) != "", "missing original reply");
        Assert(e.Check(goal,"abc",view("其他","abc")) != "", "wrong field");
        Assert(e.Check(goal,"abc",view("批注","xyz")) != "", "wrong value");
        Assert(e.Check("读回剪贴板并填入 xyz","abc",fresh) != "", "explicit value");
        e.Observe(read,new DesktopActionOutcome(true,"",facts:new[] { "xyz" }),fresh);
        Assert(e.Check(goal,"xyz",fresh) != "", "stale receipt");
        e.Observe(type,ok,fresh);
        Assert(e.Check(goal,"xyz",fresh) != "", "different input");
        e.Observe(read,ok,fresh);
        Assert(e.Check(goal,"xyz",fresh) != "", "empty receipt");
        var spec = new TaskSpec(goal);
        Assert(!spec.SatisfiedBy(new[] { "ui_type","read_clipboard" }), "reversed order");
    }

    private static async Task TestCompletionEvidence()
    {
        Assert(new TaskSpec("把 Code 带到前台").SatisfiedBy(new[] { "focus_window" }), "foreground intent");
        foreach (string goal in new[] { "把 Code 带到前台", "切换到 Code 并最大化", "查看电量", "输入 fixture 并保存", "没有验证器的任务" })
        {
            var runner = new AgentLoopRunner(new StubPerception(), new StubActions(), (ctx, ct) =>
                Task.FromResult(new AgentStepPlan { Done = true, Reply = "已经完成" }));
            var result = await runner.RunAsync(goal, new AgentLoopOptions(), null, null, CancellationToken.None);
            Assert(!result.Completed && result.StoppedReason == "unknown", "premature completion: " + goal);
        }
        foreach (bool lost in new[] { true, false })
        {
            var perception = new StubPerception();
            var runner = new AgentLoopRunner(perception, new StubActions(), (ctx, ct) => {
                if (ctx.StepIndex == 1) return Task.FromResult(new AgentStepPlan {
                    Tool = "focus_window", Arguments = new Dictionary<string,object> { { "query","Code" } } });
                perception.InForeground = !lost;
                return Task.FromResult(new AgentStepPlan { Done = true, Reply = "完成" });
            });
            var result = await runner.RunAsync(lost ? "把 Code 带到前台" : "把 Memo 带到前台",
                new AgentLoopOptions { AutoApproveStandard = true }, null, null, CancellationToken.None);
            Assert(!result.Completed && result.StoppedReason == "unknown" && result.Steps.Length == 1,
                "foreground lost or wrong window");
        }
        Console.WriteLine("PASS: unverified completion blocked");
    }

    private static async Task TestInvalidPlanAndStop()
    {
        var actions = new StubActions();
        var perception = new StubPerception();
        var runner = new AgentLoopRunner(perception, actions, (ctx, ct) => Task.FromResult(new AgentStepPlan()));
        var result = await runner.RunAsync("test", new AgentLoopOptions { IncludeScreenshot = false }, null, null, CancellationToken.None);
        Assert(!result.Completed && result.StoppedReason == "invalid_plan", "empty tool must not complete");
        runner = new AgentLoopRunner(perception, actions, (ctx, ct) => Task.FromResult(new AgentStepPlan { Done = true }));
        result = await runner.RunAsync("test", new AgentLoopOptions(), null, null, CancellationToken.None);
        Assert(!result.Completed && result.StoppedReason == "invalid_plan", "missing completion reply must fail");
        var ws = new FakeWindowSystem { ActiveHandle = IntPtr.Zero };
        ws.List.Add(new AppWindow(new IntPtr(100), 123, 1, 1, 1, @"C:\app\Code.exe"));
        runner = new AgentLoopRunner(perception, new DesktopActions(ws), (ctx, ct) =>
            Task.FromResult(new AgentStepPlan { Tool = "focus_window", Arguments = new Dictionary<string, object> { { "query", "Code" } } }));
        result = await runner.RunAsync("test", new AgentLoopOptions { AutoApproveStandard = true }, null, null, CancellationToken.None);
        Assert(result.StoppedReason == "unknown" && result.Steps.Length == 1 && result.FormatTranscript().Contains("结果未知"),
            "unverified foreground switch must stop without retry");
        using (var stop = new CancellationTokenSource())
        {
            runner = new AgentLoopRunner(perception, actions, (ctx, ct) => Task.FromResult(new AgentStepPlan { Tool = "focus_window", Arguments = new Dictionary<string, object> { { "query", "Code" } } }));
            try
            {
                await runner.RunAsync("test", new AgentLoopOptions { AutoApproveStandard = false, IncludeScreenshot = false },
                    (i, risk, tool, args) => { stop.Cancel(); return Task.FromResult(true); }, null, stop.Token);
                Assert(false, "stop must win over approval");
            }
            catch (OperationCanceledException) { }
            Assert(actions.Executed.Count == 0, "no action after stop");
        }
    }

    private static void TestRiskClassification()
    {
        Assert(DesktopActions.ClassifyRisk("observe_desktop", null) == ActionRiskLevel.ReadOnly, "observe_desktop must be ReadOnly");
        Assert(DesktopActions.ClassifyRisk("wait", null) == ActionRiskLevel.ReadOnly, "wait must be ReadOnly");
        Assert(DesktopActions.ClassifyRisk("focus_window", new Dictionary<string, object> { { "query", "Code" } }) == ActionRiskLevel.Standard, "focus_window must be Standard");
        Assert(DesktopActions.ClassifyRisk("press_keys", new Dictionary<string, object> { { "keys", "%{F4}" } }) == ActionRiskLevel.HighRisk, "Alt+F4 must be HighRisk");
        Assert(DesktopActions.ClassifyRisk("open_app", new Dictionary<string, object> { { "target", "powershell.exe" } }) == ActionRiskLevel.HighRisk, "powershell launch must be HighRisk");
        Assert(DesktopActions.ClassifyRisk("unknown_tool", null) == ActionRiskLevel.HighRisk, "unknown tool must be HighRisk");

        var realActions = new DesktopActions();
        var blocked = realActions.ExecuteAsync("open_app", new Dictionary<string, object> { { "target", "cmd.exe" } }, false, CancellationToken.None).GetAwaiter().GetResult();
        Assert(!blocked.Success, "cmd.exe must be blocked by DesktopActions");
    }

    private static async Task TestMultiStepAutonomousLoop()
    {
        var actions = new StubActions();
        var ws = new FakeWindowSystem();
        ws.List.Add(new AppWindow(new IntPtr(100), 123, 1, 1, 1, @"C:\app\Code.exe"));
        var perception = new StubPerception();

        int planCalls = 0;
        string secondStepHistory = "";
        var runner = new AgentLoopRunner(perception, actions, (ctx, ct) => {
            planCalls++;
            if (planCalls == 1)
            {
                return Task.FromResult(new AgentStepPlan
                {
                    Thought = "先切到目标窗口",
                    Done = false,
                    Tool = "focus_window",
                    Arguments = new Dictionary<string, object> { { "query", "Code" } }
                });
            }
            if (planCalls == 2)
            {
                secondStepHistory = ctx.HistoryText;
                return Task.FromResult(new AgentStepPlan
                {
                    Thought = "点击保存按钮",
                    Done = false,
                    Tool = "ui_click",
                    Arguments = new Dictionary<string, object> { { "name", "保存" } }
                });
            }
            perception.ActiveTitle = "已保存 - VS Code";
            return Task.FromResult(new AgentStepPlan
            {
                Thought = "都完成了",
                Done = true,
                Reply = "已经帮你切过去并点击保存啦！",
                Emotion = "happy",
                Action = "jump"
            });
        });

        int confirmCalls = 0;
        var progressSteps = new List<int>();
        var result = await runner.RunAsync(
            "帮我切到 Code 并点保存",
            new AgentLoopOptions { MaxSteps = 6, AutoApproveStandard = true, IncludeScreenshot = false },
            (step, risk, tool, args) => { confirmCalls++; return Task.FromResult(true); },
            trace => progressSteps.Add(trace.StepNumber),
            CancellationToken.None);

        Assert(result.Completed, "multi-step loop should complete");
        Assert(confirmCalls == 0, "auto-approve standard should not prompt for standard actions");
        Assert(actions.Executed.Count == 2 && actions.Executed[0] == "focus_window" && actions.Executed[1] == "ui_click", "both actions should execute in order");
        Assert(secondStepHistory.Contains("focus_window") && secondStepHistory.Contains("成功"), "previous step outcome must feed back to next plan");
        Assert(progressSteps.Count == 3, "progress callback should fire for all 3 steps");
        Assert(result.FinalReply == "已经帮你切过去并点击保存啦！", "final reply mismatch");
    }

    private static async Task TestHighRiskAlwaysRequiresConfirm()
    {
        var actions = new StubActions();
        var ws = new FakeWindowSystem();
        ws.List.Add(new AppWindow(new IntPtr(100), 123, 1, 1, 1, @"C:\app\Code.exe"));
        var runner = new AgentLoopRunner(new DesktopPerception(ws), actions, (ctx, ct) => Task.FromResult(new AgentStepPlan
        {
            Thought = "尝试关闭窗口",
            Done = false,
            Tool = "press_keys",
            Arguments = new Dictionary<string, object> { { "keys", "%{F4}" } }
        }));

        bool prompted = false;
        var result = await runner.RunAsync(
            "关闭窗口",
            new AgentLoopOptions { MaxSteps = 4, AutoApproveStandard = true, IncludeScreenshot = false },
            (step, risk, tool, args) => {
                prompted = true;
                Assert(risk == ActionRiskLevel.HighRisk, "Alt+F4 must prompt as HighRisk");
                return Task.FromResult(false);
            },
            null,
            CancellationToken.None);

        Assert(prompted, "HighRisk action must prompt even when AutoApproveStandard is true");
        Assert(!result.Completed && result.StoppedReason == "user_denied", "denied HighRisk must stop task");
        Assert(actions.Executed.Count == 0, "denied action must not execute");
    }

    private static async Task TestStandardDeniedWhenNotAuto()
    {
        var actions = new StubActions();
        var ws = new FakeWindowSystem();
        ws.List.Add(new AppWindow(new IntPtr(100), 123, 1, 1, 1, @"C:\app\Code.exe"));
        var runner = new AgentLoopRunner(new StubPerception(), actions, (ctx, ct) => Task.FromResult(new AgentStepPlan
        {
            Thought = "切换窗口",
            Done = false,
            Tool = "focus_window",
            Arguments = new Dictionary<string, object> { { "query", "Code" } }
        }));

        var result = await runner.RunAsync(
            "切换窗口",
            new AgentLoopOptions { MaxSteps = 4, AutoApproveStandard = false, IncludeScreenshot = false },
            (step, risk, tool, args) => Task.FromResult(false),
            null,
            CancellationToken.None);

        Assert(!result.Completed && result.StoppedReason == "user_denied", "manual mode denial must stop");
        Assert(actions.Executed.Count == 0, "denied standard action must not execute");
    }

    private static async Task TestMaxStepsStopsLoop()
    {
        var actions = new StubActions();
        var ws = new FakeWindowSystem();
        ws.List.Add(new AppWindow(new IntPtr(100), 123, 1, 1, 1, @"C:\app\Code.exe"));
        var runner = new AgentLoopRunner(new DesktopPerception(ws), actions, (ctx, ct) => Task.FromResult(new AgentStepPlan
        {
            Thought = "等待一下",
            Done = false,
            Tool = "wait",
            Arguments = new Dictionary<string, object> { { "ms", 100 } }
        }));

        var result = await runner.RunAsync(
            "一直等",
            new AgentLoopOptions { MaxSteps = 2, AutoApproveStandard = true, IncludeScreenshot = false },
            null,
            null,
            CancellationToken.None);

        Assert(!result.Completed && result.StoppedReason == "max_steps_reached", "loop must halt at MaxSteps");
        Assert(result.Steps.Length == 2, "step count must match MaxSteps");
    }

    private static async Task TestPlanAgentStepProtocol()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "shuangling-agentloop-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new PersonalityStore(tempDir);
            store.Data.Endpoint = "https://api.example.com/v1/chat/completions";
            store.Data.Model = "vision-agent-model";

            var handler = new MockPlannerHttp
            {
                ResponseJson = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"{\\\"thought\\\":\\\"先切到记事本\\\",\\\"done\\\":false,\\\"reply\\\":\\\"\\\",\\\"emotion\\\":\\\"focused\\\",\\\"action\\\":\\\"work\\\",\\\"tool\\\":\\\"focus_window\\\",\\\"arguments\\\":{\\\"query\\\":\\\"notepad\\\"}}\"}}]}"
            };
            using (var client = new HttpClient(handler))
            {
                var model = new PersonaModel(client);
                string b64 = Convert.ToBase64String(new byte[] { 10, 20, 30 });
                await model.PlanAgentStepAsync(store, "test", "tools", "", "desktop", b64, 1, 6, CancellationToken.None);
                Assert(!handler.LastBody.Contains("image_url"), "disabled screenshot must be stripped");
                store.Data.DesktopScreenshot = true;
                var plan = await model.PlanAgentStepAsync(store, "在记事本写一句话", AgentLoopRunner.BuildToolCatalogText(),
                    "", "前台窗口：Code", b64, 1, 6, CancellationToken.None);

                Assert(!plan.Done && plan.Tool == "focus_window", "parsed plan tool mismatch");
                Assert(DesktopActions.ReadString(plan.Arguments, "query") == "notepad", "parsed plan argument mismatch");
                Assert(handler.LastBody.Contains("data:image/jpeg;base64," + b64), "planner payload must contain screenshot");
                Assert(handler.LastBody.Contains("focus_window"), "planner payload must include tool catalog");
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    private static void TestAutonomousWatcher()
    {
        var watcher = new AutonomousWatcher(TimeSpan.FromSeconds(60), TimeSpan.FromMinutes(20));
        DateTime t0 = new DateTime(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);

        var errSnap = new DesktopSnapshot(t0,
            new DesktopWindowInfo(new IntPtr(1), 10, "devenv", "Build Failed - Error CS0103", new Rectangle(0, 0, 800, 600), true, false, false),
            null, null, null, 0, 0);
        var sig1 = watcher.Evaluate(t0, errSnap);
        Assert(sig1 != null && sig1.Kind == AutonomousSignalKind.ErrorWindowDetected, "error title should trigger ErrorWindowDetected");

        // 冷却期内不重复提醒
        var sig2 = watcher.Evaluate(t0.AddSeconds(20), errSnap);
        Assert(sig2 == null, "cooldown should suppress repeated notification");

        // 正常窗口长时间停留 25 分钟应触发久坐提醒
        var codeSnap = new DesktopSnapshot(t0.AddMinutes(2),
            new DesktopWindowInfo(new IntPtr(2), 20, "Code", "App.cs", new Rectangle(0, 0, 800, 600), true, false, false),
            null, null, null, 0, 0);
        Assert(watcher.Evaluate(t0.AddMinutes(2), codeSnap) == null, "initial normal window should not trigger");
        var sig3 = watcher.Evaluate(t0.AddMinutes(25), codeSnap);
        Assert(sig3 != null && sig3.Kind == AutonomousSignalKind.LongSameWindow, "long stay should trigger LongSameWindow");
    }

    private static void TestAutonomousSettingsPersistence()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "shuangling-prefs-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var store1 = new PersonalityStore(tempDir);
            Assert(!store1.Data.DesktopScreenshot && !store1.Data.AutoControl && !store1.Data.AutonomousWatch, "default autonomous flags mismatch");
            store1.Data.DesktopScreenshot = true;
            store1.Data.AutoControl = true;
            store1.Data.AutonomousWatch = true;
            store1.Save();

            var store2 = new PersonalityStore(tempDir);
            Assert(store2.Data.DesktopScreenshot && store2.Data.AutoControl && store2.Data.AutonomousWatch, "persisted autonomous flags should reload");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    private static void TestAgentRunLogAppend()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "shuangling-runlog-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var log = new AgentRunLog(tempDir);
            var trace = new AgentStepTrace(1, "切窗", "focus_window", "{\"query\":\"Code\"}", ActionRiskLevel.Standard, true, true, "已切换");
            var result = new AgentLoopResult(true, "completed", "完成", "happy", "jump", new[] { trace }, null);
            log.Append("测试目标", result);
            Assert(log.Recent().Contains("成功 · 本地任务"), "history must show status");

            Assert(File.Exists(log.FilePath), "agent-runs.jsonl should be created");
            string content = File.ReadAllText(log.FilePath, Encoding.UTF8);
            Assert(content.Contains("focus_window") && content.Contains("\"completed\":true"), "run log should serialize structured step trace");
            Assert(!content.Contains("测试目标") && !content.Contains("已切换") && !content.Contains("Code"), "trace must redact private text");
            Assert(!content.Contains("data:image/jpeg;base64"), "run log must never persist screenshots");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    private sealed class SandboxedFileActions : DesktopActions
    {
        private readonly string rootDir;
        public SandboxedFileActions(string rootDir) : base(new FakeWindowSystem()) { this.rootDir = rootDir; }
        protected override string ResolveRootDirectory(string area)
        {
            string k = (area ?? "").Trim().ToLowerInvariant();
            if (k == "" || k == "desktop" || k == "documents" || k == "downloads") return rootDir;
            return null;
        }
    }

    private static void TestExtendedDesktopActions()
    {
        // 风险分级校验
        Assert(DesktopActions.ClassifyRisk("read_clipboard", null) == ActionRiskLevel.ReadOnly, "read_clipboard must be ReadOnly");
        Assert(DesktopActions.ClassifyRisk("list_desktop_files", null) == ActionRiskLevel.ReadOnly, "list_desktop_files must be ReadOnly");
        Assert(DesktopActions.ClassifyRisk("read_text_snippet", null) == ActionRiskLevel.ReadOnly, "read_text_snippet must be ReadOnly");
        Assert(DesktopActions.ClassifyRisk("window_state", new Dictionary<string, object> { { "state", "snap_left" } }) == ActionRiskLevel.Standard, "snap_left must be Standard");
        Assert(DesktopActions.ClassifyRisk("window_state", new Dictionary<string, object> { { "state", "close" } }) == ActionRiskLevel.HighRisk, "window_state close must be HighRisk");
        Assert(DesktopActions.ClassifyRisk("organize_files", new Dictionary<string, object> { { "dryRun", true } }) == ActionRiskLevel.ReadOnly, "organize_files dryRun must be ReadOnly");
        Assert(DesktopActions.ClassifyRisk("organize_files", new Dictionary<string, object> { { "dryRun", false } }) == ActionRiskLevel.Standard, "organize_files real run must be Standard");

        string catalog = AgentLoopRunner.BuildToolCatalogText();
        Assert(catalog.Contains("window_state") && catalog.Contains("mouse_scroll") && catalog.Contains("read_clipboard") && catalog.Contains("organize_files"),
            "tool catalog must expose all new desktop control actions");

        string tempDir = Path.Combine(Path.GetTempPath(), "shuangling-ext-actions-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var actions = new SandboxedFileActions(tempDir);
            File.WriteAllText(Path.Combine(tempDir, "photo.png"), "png", Encoding.UTF8);
            File.WriteAllText(Path.Combine(tempDir, "report.pdf"), "pdf", Encoding.UTF8);
            File.WriteAllText(Path.Combine(tempDir, "archive.zip"), "zip", Encoding.UTF8);
            File.WriteAllText(Path.Combine(tempDir, "shortcut.lnk"), "lnk", Encoding.UTF8);
            File.WriteAllText(Path.Combine(tempDir, ".env"), "API_KEY=secret", Encoding.UTF8);
            File.WriteAllBytes(Path.Combine(tempDir, "bin.dat"), new byte[] { 1, 0, 2, 3 });

            // list_desktop_files + 路径穿越拦截
            var listed = actions.ExecuteAsync("list_desktop_files", new Dictionary<string, object> { { "area", "desktop" } }, false, CancellationToken.None).GetAwaiter().GetResult();
            Assert(listed.Success && listed.Summary.Contains("photo.png"), "list_desktop_files should list files");
            var traversal = actions.ExecuteAsync("list_desktop_files", new Dictionary<string, object> { { "area", "desktop" }, { "subdir", "..\\..\\Windows" } }, false, CancellationToken.None).GetAwaiter().GetResult();
            Assert(!traversal.Success, "path traversal must be blocked");

            // write_text_note 创建、追加与脚本扩展名拦截
            var wrote = actions.ExecuteAsync("write_text_note", new Dictionary<string, object> { { "area", "desktop" }, { "path", "todo.md" }, { "content", "# 计划" }, { "append", false } }, false, CancellationToken.None).GetAwaiter().GetResult();
            Assert(wrote.Success, "write_text_note should create .md note");
            var appended = actions.ExecuteAsync("write_text_note", new Dictionary<string, object> { { "area", "desktop" }, { "path", "todo.md" }, { "content", "- 写测试" }, { "append", true } }, false, CancellationToken.None).GetAwaiter().GetResult();
            Assert(appended.Success, "write_text_note should append .md note");
            var badExt = actions.ExecuteAsync("write_text_note", new Dictionary<string, object> { { "area", "desktop" }, { "path", "evil.bat" }, { "content", "echo hi" } }, false, CancellationToken.None).GetAwaiter().GetResult();
            Assert(!badExt.Success, "write_text_note must reject executable extensions");

            // read_text_snippet 正常读、敏感文件拦截、二进制拦截
            var readOk = actions.ExecuteAsync("read_text_snippet", new Dictionary<string, object> { { "area", "desktop" }, { "path", "todo.md" } }, false, CancellationToken.None).GetAwaiter().GetResult();
            Assert(readOk.Success && readOk.Summary.Contains("# 计划") && readOk.Summary.Contains("- 写测试"), "read_text_snippet should read written note");
            var readEnv = actions.ExecuteAsync("read_text_snippet", new Dictionary<string, object> { { "area", "desktop" }, { "path", ".env" } }, false, CancellationToken.None).GetAwaiter().GetResult();
            Assert(!readEnv.Success, "read_text_snippet must block .env");
            var readBin = actions.ExecuteAsync("read_text_snippet", new Dictionary<string, object> { { "area", "desktop" }, { "path", "bin.dat" } }, false, CancellationToken.None).GetAwaiter().GetResult();
            Assert(!readBin.Success, "read_text_snippet must block binary files");

            // organize_files dryRun 预览不移动
            var dry = actions.ExecuteAsync("organize_files", new Dictionary<string, object> { { "area", "desktop" }, { "dryRun", true } }, false, CancellationToken.None).GetAwaiter().GetResult();
            Assert(dry.Success && dry.Summary.Contains("整理预览") && File.Exists(Path.Combine(tempDir, "photo.png")), "dryRun must not move files");

            // organize_files 真实归类，保留 .lnk 快捷方式
            var organized = actions.ExecuteAsync("organize_files", new Dictionary<string, object> { { "area", "desktop" }, { "dryRun", false } }, false, CancellationToken.None).GetAwaiter().GetResult();
            Assert(organized.Success, "organize_files should succeed");
            Assert(File.Exists(Path.Combine(tempDir, "图片", "photo.png")), "png should move to 图片");
            Assert(File.Exists(Path.Combine(tempDir, "文档", "report.pdf")), "pdf should move to 文档");
            Assert(File.Exists(Path.Combine(tempDir, "压缩包", "archive.zip")), "zip should move to 压缩包");
            Assert(File.Exists(Path.Combine(tempDir, "shortcut.lnk")), ".lnk shortcut must remain untouched");

            // mouse_scroll 边界校验
            var zeroScroll = actions.ExecuteAsync("mouse_scroll", new Dictionary<string, object> { { "lines", 0 } }, false, CancellationToken.None).GetAwaiter().GetResult();
            Assert(!zeroScroll.Success, "mouse_scroll with 0 lines must fail");
            var badState = actions.ExecuteAsync("window_state", new Dictionary<string, object> { { "query", "Code" }, { "state", "explode" } }, false, CancellationToken.None).GetAwaiter().GetResult();
            Assert(!badState.Success, "invalid window_state must fail");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    private static void TestMediaSystemAndScheduler()
    {
        Assert(DesktopActions.ClassifyRisk("system_status", null) == ActionRiskLevel.ReadOnly, "system_status must be ReadOnly");
        Assert(DesktopActions.ClassifyRisk("list_scheduled_tasks", null) == ActionRiskLevel.ReadOnly, "list_scheduled_tasks must be ReadOnly");
        Assert(DesktopActions.ClassifyRisk("media_control", new Dictionary<string, object> { { "command", "mute" } }) == ActionRiskLevel.Standard, "media_control must be Standard");
        Assert(DesktopActions.ClassifyRisk("schedule_task", null) == ActionRiskLevel.Standard, "schedule_task must be Standard");

        string tempDir = Path.Combine(Path.GetTempPath(), "shuangling-scheduler-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var scheduler = new AgentTaskScheduler(tempDir);
            var actions = new DesktopActions(new FakeWindowSystem(), null, null, scheduler);

            // system_status 实测
            var sys = actions.ExecuteAsync("system_status", null, false, CancellationToken.None).GetAwaiter().GetResult();
            Assert(sys.Success && sys.Summary.Contains("显示器") && sys.Summary.Contains("本地时间"), "system_status should report screen and time");

            // media_control 非法指令校验
            var badMedia = actions.ExecuteAsync("media_control", new Dictionary<string, object> { { "command", "invalid_cmd" } }, false, CancellationToken.None).GetAwaiter().GetResult();
            Assert(!badMedia.Success, "invalid media command should fail");

            // schedule_task & list_scheduled_tasks 端到端
            var created = actions.ExecuteAsync("schedule_task", new Dictionary<string, object> {
                { "name", "晚间整理" }, { "time", "21:30" }, { "mode", "observe" }, { "goal", "帮我看看今天未关的窗口" }
            }, false, CancellationToken.None).GetAwaiter().GetResult();
            Assert(created.Success && created.Summary.Contains("21:30"), "schedule_task should create task");

            var listed = actions.ExecuteAsync("list_scheduled_tasks", null, false, CancellationToken.None).GetAwaiter().GetResult();
            Assert(listed.Success && listed.Summary.Contains("晚间整理"), "list_scheduled_tasks should list created task");

            // 持久化重载 + 5分钟窗口触发 + 同日去重 + 过期不补弹
            var reloaded = new AgentTaskScheduler(tempDir);
            Assert(reloaded.List().Length == 1, "scheduled task should persist across reloads");

            var early = reloaded.TakeDue(new DateTime(2026, 12, 11, 21, 29, 0));
            Assert(early == null, "task should not fire before scheduled time");

            var missed = reloaded.TakeDue(new DateTime(2026, 12, 11, 21, 36, 0));
            Assert(missed == null, "missed task outside 5-minute window should not fire");

            var onTime = reloaded.TakeDue(new DateTime(2026, 12, 11, 21, 32, 0));
            Assert(onTime != null && onTime.Name == "晚间整理", "task within 5-minute window should fire once");

            var duplicate = reloaded.TakeDue(new DateTime(2026, 12, 11, 21, 33, 0));
            Assert(duplicate == null, "task must not fire twice on the same day");

            var second = reloaded.Add("第二条", 21, 30, "notify", "b");
            var third = reloaded.Add("第三条", 21, 30, "agent", "c");
            DateTime busy = new DateTime(2026, 12, 11, 21, 34, 0);
            Assert(reloaded.TakeDue(busy, true) == null && second.LastRunDate == "", "busy must not claim");
            Assert(reloaded.TakeDue(busy.AddMinutes(2)) == second && third.LastRunDate == "", "claim one at a time");
            Assert(reloaded.TakeDue(busy.AddMinutes(3)) == third, "drain queued tasks beyond trigger window");
            Assert(reloaded.TakeDue(busy.AddMinutes(4)) == null, "queue must drain once");
            var nextDay = reloaded.TakeDue(new DateTime(2026, 12, 12, 21, 30, 30));
            Assert(nextDay != null, "task should fire again the next day");
            Directory.CreateDirectory(Path.Combine(tempDir, "agent-schedules.json.pending"));
            Assert(!reloaded.SetEnabled(second.Id, false) && second.Enabled, "failed update must roll back");
            Assert(!reloaded.Remove(second.Id) && reloaded.List().Length == 3, "failed delete must roll back");
            try { reloaded.TakeDue(new DateTime(2026, 12, 12, 21, 31, 0)); Assert(false, "claim must fail"); }
            catch (InvalidOperationException) { }
            Assert(second.LastRunDate == "2026-12-11", "failed claim must roll back");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    private static void TestProcessAndResourceMonitoring()
    {
        Assert(DesktopActions.ClassifyRisk("system_resources", null) == ActionRiskLevel.ReadOnly, "system_resources must be ReadOnly");
        Assert(DesktopActions.ClassifyRisk("list_processes", null) == ActionRiskLevel.ReadOnly, "list_processes must be ReadOnly");
        Assert(DesktopActions.ClassifyRisk("stop_process", new Dictionary<string, object> { { "pid", 99999 } }) == ActionRiskLevel.HighRisk, "stop_process must be HighRisk");
        Assert(DesktopActions.IsProtectedProcessName("explorer.exe") && DesktopActions.IsProtectedProcessName("lsass") && DesktopActions.IsProtectedProcessName("svchost"), "critical system processes must be protected");
        Assert(!DesktopActions.IsProtectedProcessName("notepad"), "notepad should not be marked as system critical");

        var actions = new DesktopActions(new FakeWindowSystem());
        var res = actions.ExecuteAsync("system_resources", null, false, CancellationToken.None).GetAwaiter().GetResult();
        Assert(res.Success && res.Summary.Contains("物理内存") && res.Summary.Contains("磁盘空间"), "system_resources should report memory and disks");

        var procs = actions.ExecuteAsync("list_processes", new Dictionary<string, object> { { "limit", 5 } }, false, CancellationToken.None).GetAwaiter().GetResult();
        Assert(procs.Success && procs.Summary.Contains("PID"), "list_processes should list running processes");

        var stopSystem = actions.ExecuteAsync("stop_process", new Dictionary<string, object> { { "pid", 4 }, { "force", false } }, false, CancellationToken.None).GetAwaiter().GetResult();
        Assert(!stopSystem.Success, "stop_process must reject system PID <= 4");

        int selfPid = System.Diagnostics.Process.GetCurrentProcess().Id;
        var stopSelf = actions.ExecuteAsync("stop_process", new Dictionary<string, object> { { "pid", selfPid }, { "force", false } }, false, CancellationToken.None).GetAwaiter().GetResult();
        Assert(!stopSelf.Success, "stop_process must reject self PID");

        // 高内存预警与冷却测试
        var watcher = new AutonomousWatcher(TimeSpan.FromSeconds(90), TimeSpan.FromMinutes(25));
        DateTime t0 = new DateTime(2026, 12, 11, 14, 0, 0, DateTimeKind.Utc);
        Assert(watcher.EvaluateResources(t0, 75) == null, "75% memory should not trigger warning");
        var highMem = watcher.EvaluateResources(t0, 93);
        Assert(highMem != null && highMem.Kind == AutonomousSignalKind.HighMemoryDetected && highMem.SuggestedBubble.Contains("93%"), "93% memory should trigger HighMemoryDetected");
        Assert(watcher.EvaluateResources(t0.AddSeconds(30), 95) == null, "cooldown should suppress repeated high-memory alert");
        Assert(watcher.EvaluateResources(t0.AddSeconds(100), 95) != null, "alert should be allowed again after cooldown");
    }

    private sealed class CapturingWebActions : DesktopActions
    {
        public readonly List<string> LaunchedUrls = new List<string>();
        public CapturingWebActions(WindowSystem ws) : base(ws) { }
        protected override bool LaunchUrlInBrowser(string url)
        {
            LaunchedUrls.Add(url);
            return true;
        }
    }

    private static void TestBrowserAndWebWorkflows()
    {
        Assert(DesktopActions.ClassifyRisk("read_browser_url", null) == ActionRiskLevel.ReadOnly, "read_browser_url must be ReadOnly");
        Assert(DesktopActions.ClassifyRisk("web_search", null) == ActionRiskLevel.Standard, "web_search must be Standard");
        Assert(DesktopActions.ClassifyRisk("open_url", null) == ActionRiskLevel.Standard, "open_url must be Standard");
        Assert(DesktopActions.ClassifyRisk("browser_action", null) == ActionRiskLevel.Standard, "browser_action must be Standard");

        string normalized;
        Assert(DesktopActions.TryValidateWebUrl("https://github.com/test", out normalized) && normalized == "https://github.com/test", "valid https url should pass");
        Assert(DesktopActions.TryValidateWebUrl("example.com/docs", out normalized) && normalized == "https://example.com/docs", "bare domain should normalize to https");
        Assert(!DesktopActions.TryValidateWebUrl("file:///C:/Windows/win.ini", out normalized), "file:// must be rejected");
        Assert(!DesktopActions.TryValidateWebUrl("javascript:alert(1)", out normalized), "javascript: must be rejected");
        Assert(!DesktopActions.TryValidateWebUrl("https://user:pass@example.com", out normalized), "userinfo url must be rejected");

        string searchUrl, engineLabel;
        Assert(DesktopActions.TryBuildSearchUrl("霜铃 桌宠", "github", out searchUrl, out engineLabel) &&
            searchUrl.StartsWith("https://github.com/search?q=", StringComparison.Ordinal) && engineLabel == "GitHub", "github search url builder mismatch");
        Assert(!DesktopActions.TryBuildSearchUrl("test", "unknown_engine", out searchUrl, out engineLabel), "unknown search engine must fail");

        Assert(DesktopActions.IsBrowserProcess(@"C:\Program Files\Google\Chrome\Application\chrome.exe"), "chrome must be recognized as browser");
        Assert(DesktopActions.IsBrowserProcess(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"), "msedge must be recognized as browser");
        Assert(!DesktopActions.IsBrowserProcess(@"C:\Windows\notepad.exe"), "notepad must not be recognized as browser");

        var ws = new FakeWindowSystem();
        ws.List.Add(new AppWindow(new IntPtr(100), 123, 1, 1, 1, @"C:\Program Files\Google\Chrome\Application\chrome.exe"));
        var web = new CapturingWebActions(ws);

        var s = web.ExecuteAsync("web_search", new Dictionary<string, object> { { "query", "WPF UIAutomation" }, { "engine", "bing" } }, false, CancellationToken.None).GetAwaiter().GetResult();
        Assert(s.Success && web.LaunchedUrls.Count == 1 && web.LaunchedUrls[0].StartsWith("https://www.bing.com/search?q=", StringComparison.Ordinal), "web_search should launch encoded Bing URL");

        var batch = web.ExecuteAsync("open_url", new Dictionary<string, object> {
            { "urls", new object[] { "https://github.com", "https://docs.microsoft.com" } }
        }, false, CancellationToken.None).GetAwaiter().GetResult();
        Assert(batch.Success && web.LaunchedUrls.Count == 3, "open_url batch should launch both URLs");

        var blocked = web.ExecuteAsync("open_url", new Dictionary<string, object> { { "url", "file:///C:/secret.txt" } }, false, CancellationToken.None).GetAwaiter().GetResult();
        Assert(!blocked.Success && web.LaunchedUrls.Count == 3, "open_url must reject file:// scheme");

        var readUrl = web.ExecuteAsync("read_browser_url", null, false, CancellationToken.None).GetAwaiter().GetResult();
        Assert(readUrl.Success && readUrl.Summary.Contains("chrome"), "read_browser_url should identify running browser window");
    }

    private static void TestWorkflowsAndScreenshotSave()
    {
        Assert(DesktopActions.ClassifyRisk("list_workflows", null) == ActionRiskLevel.ReadOnly, "list_workflows must be ReadOnly");
        Assert(DesktopActions.ClassifyRisk("run_workflow", null) == ActionRiskLevel.Standard, "run_workflow must be Standard");
        Assert(DesktopActions.ClassifyRisk("save_screenshot", null) == ActionRiskLevel.Standard, "save_screenshot must be Standard");

        string tempDir = Path.Combine(Path.GetTempPath(), "shuangling-workflows-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new AgentWorkflowStore(tempDir);
            var actions = new SandboxedFileActions(tempDir);
            actions.SetWorkflows(store);

            // save_screenshot 实测保存 PNG 到隔离目录
            var shot = actions.ExecuteAsync("save_screenshot", new Dictionary<string, object> { { "area", "desktop" }, { "label", "unit_test" } }, false, CancellationToken.None).GetAwaiter().GetResult();
            Assert(shot.Success && shot.Summary.Contains("霜铃截图"), "save_screenshot should save PNG in 霜铃截图 folder");
            string shotDir = Path.Combine(tempDir, "霜铃截图");
            var pngs = Directory.GetFiles(shotDir, "unit_test_*.png");
            Assert(pngs.Length == 1, "exactly one PNG screenshot should exist");
            byte[] header = File.ReadAllBytes(pngs[0]);
            Assert(header.Length > 100 && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47, "saved screenshot must have valid PNG header");

            // 运行内置只读工作流「电脑体检快照」
            var listed = actions.ExecuteAsync("list_workflows", null, false, CancellationToken.None).GetAwaiter().GetResult();
            Assert(listed.Success && listed.Summary.Contains("电脑体检快照"), "list_workflows should show built-in playbooks");

            var runBuiltIn = actions.ExecuteAsync("run_workflow", new Dictionary<string, object> { { "name", "电脑体检快照" } }, false, CancellationToken.None).GetAwaiter().GetResult();
            Assert(runBuiltIn.Success && runBuiltIn.Summary.Contains("物理内存") && runBuiltIn.Summary.Contains("PID"), "built-in health workflow should run all 3 steps offline");

            var stub = new StubActions();
            stub.SetWorkflows(store);
            var nested = store.SaveCustom("确认测试", "", new List<WorkflowStep> {
                new WorkflowStep("focus_window"), new WorkflowStep("press_keys", new Dictionary<string, object> { { "keys", "%{F4}" } })
            });
            int prompts = 0;
            var runner = new AgentLoopRunner(new DesktopPerception(new FakeWindowSystem()), stub,
                (ctx, ct) => Task.FromResult(new AgentStepPlan { Tool = "run_workflow",
                    Arguments = new Dictionary<string, object> { { "name", nested.Id } } }));
            var denied = runner.RunAsync("test", new AgentLoopOptions(), (i, risk, tool, args) => {
                prompts++;
                return Task.FromResult(risk != ActionRiskLevel.HighRisk);
            }, null, CancellationToken.None).GetAwaiter().GetResult();
            Assert(prompts == 3 && denied.StoppedReason == "user_denied" && stub.Executed.Count == 1, "nested denial must stop loop");
            var coding = store.FindByNameOrId("builtin-code");
            Assert(coding != null && coding.Steps.Count == 3, "coding workflow must be available");

            // 自定义工作流保存、持久化重载与防递归拦截
            var saved = store.SaveCustom("递归测试", "拦截测试", new List<WorkflowStep> {
                new WorkflowStep("run_workflow", new Dictionary<string, object> { { "name", "电脑体检快照" } })
            });
            var reloaded = new AgentWorkflowStore(tempDir);
            var found = reloaded.FindByNameOrId(saved.Id);
            Assert(found != null && found.Name == "递归测试", "custom workflow should persist across reloads");

            var recursive = AgentWorkflowStore.RunAsync(found, actions, true, null, null, CancellationToken.None).GetAwaiter().GetResult();
            Assert(!recursive.Completed && recursive.Summary.Contains("递归"), "recursive run_workflow must be blocked");

            Assert(reloaded.RemoveCustom(saved.Id), "custom workflow removal should succeed");
            Assert(!reloaded.RemoveCustom("builtin-health"), "built-in workflow must not be removable");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }
}
