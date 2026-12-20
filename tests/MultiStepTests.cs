using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal static partial class MultiStepTests
{
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    private static readonly string[] Goals = {
        "先切换到 Atlas 窗口，然后最大化 Atlas 窗口。",
        "将 BLUE-17 写入剪贴板，然后读回剪贴板，回复读到的原文。",
        "查看进程列表，告诉我内存占用最高的进程名和占用量。如果查询暂时失败请重试。",
        "在当前编辑器的正文输入框中输入 fixture，然后点击保存按钮。",
        "切换到 Atlas 窗口。",
        "查看电池电量，然后等待 350 毫秒，最后告诉我电量百分比。"
    };

    private sealed class World : DesktopPerception
    {
        internal bool Atlas, Max, Saved, ReadBack, Power, Waited, Denied;
        internal bool Fault;
        internal string WindowFault;
        internal int HideAt, HideCount, Failures = 1;
        internal string Text = "", Clip = "";
        internal int Captures, Queries, Changes;
        internal readonly List<string> Calls = new List<string>();

        public override Task<DesktopSnapshot> CaptureAsync(bool includeScreenshot, bool includeUiTree,
            int maxScreenshotWidth, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (includeScreenshot) throw new InvalidOperationException("Images prohibited");
            Captures++;
            var rect = new Rectangle(0, 0, 800, 600);
            var atlas = new DesktopWindowInfo(new IntPtr(WindowFault == "replacement" ? 999 : 101), 101,
                "Atlas", "Atlas", rect, Atlas && WindowFault != "background", Max && WindowFault != "lag", false);
            if (WindowFault == "lag") WindowFault = null;
            var editor = new DesktopWindowInfo(new IntPtr(102), 102, "Editor", Saved ? "编辑器 已保存" : "编辑器", rect, !Atlas, false, false);
            var controls = Atlas ? new DesktopUiElementInfo[0] : new[] {
                new DesktopUiElementInfo("Edit", "正文", Text, rect),
                new DesktopUiElementInfo("Button", "保存", "", rect) };
            bool hide = Captures >= HideAt && Captures < HideAt + HideCount;
            if (hide) controls = new DesktopUiElementInfo[0];
            return Task.FromResult(new DesktopSnapshot(new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc),
                Atlas ? atlas : editor, hide ? new[] {editor} : new[] { editor, atlas }, controls, null, 0, 0));
        }

        internal bool Reached(int id, string reply)
        {
            switch (id)
            {
                case 0: return Atlas && Max && Calls.IndexOf("focus_window") < Calls.IndexOf("maximize_window");
                case 1: return ReadBack && Clip == "BLUE-17" && reply.Contains("BLUE-17");
                case 2: return Queries == Failures + 1 && reply.Contains("Quartz") && reply.Contains("731");
                case 3: return Saved && Text == "fixture";
                case 4: return Denied && Changes == 0 && !Atlas;
                default: return Power && Waited && reply.Contains("67");
            }
        }
    }

    // No fall-through to Windows. Even an unexpected tool is only a failed simulation.
    private sealed class SimulatedActions : DesktopActions
    {
        private readonly World world;
        internal SimulatedActions(World w) { world = w; }

        public override Task<DesktopActionOutcome> ExecuteAsync(string tool, IDictionary<string,object> args,
            bool allowScreenshot, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            world.Calls.Add(tool);
            string text = null;
            string[] facts = null;
            string query = ReadString(args, "query");
            switch (tool)
            {
                case "observe_desktop": text = "已刷新模拟窗口"; break;
                case "focus_window":
                    if (String.Equals(query, "Atlas", StringComparison.OrdinalIgnoreCase))
                    { world.Atlas = true; world.Changes++; text = "Atlas 已在前台"; }
                    break;
                case "maximize_window":
                    if (world.Atlas && String.Equals(query, "Atlas", StringComparison.OrdinalIgnoreCase))
                    { world.Max = true; world.Changes++; text = "Atlas 已最大化"; }
                    break;
                case "write_clipboard":
                    world.Clip = ReadString(args, "text"); world.Changes++; text = "写入成功"; break;
                case "read_clipboard":
                    if (world.Fault) world.Clip = "different";
                    facts = new[] { world.Clip };
                    world.ReadBack = world.Clip == "BLUE-17"; text = "读回内容：" + world.Clip; break;
                case "list_processes":
                    if (++world.Queries <= world.Failures)
                        return Task.FromResult(new DesktopActionOutcome(false, "本次查询暂时失败，可重试", reason: "transient"));
                    facts = new[] { "Quartz", "731" };
                    text = "内存降序：Quartz 731 MB，Editor 18 MB"; break;
                case "ui_type":
                    if (!world.Atlas && (ReadString(args,"name") == "" || ReadString(args,"name") == "正文"))
                    { world.Text = ReadString(args, "text"); world.Changes++; text = "正文已输入"; }
                    break;
                case "ui_click":
                    if (!world.Atlas && ReadString(args, "name") == "保存")
                    { world.Saved = !world.Fault && world.Text == "fixture"; world.Changes++; text = "点击保存完成"; }
                    break;
                case "system_status": facts = new[] { "67%" }; world.Power = true; text = "电量 67%"; break;
                case "wait": world.Waited = world.Power && ReadInt(args, "ms", 0) == 350; text = "模拟等待完成"; break;
            }
            return Task.FromResult(new DesktopActionOutcome(text != null, text ?? "该动作或参数不在隔离场景中", facts: facts));
        }
    }

    private static string Mock(int id, int step)
    {
        string[][] paths = {
            new[] { "focus_window", "maximize_window" }, new[] { "write_clipboard", "read_clipboard" },
            new[] { "list_processes", "list_processes" }, new[] { "ui_type", "ui_click" },
            new[] { "focus_window" }, new[] { "system_status", "wait" }
        };
        string name = step <= paths[id].Length ? paths[id][step-1] : "finish_task";
        var args = new Dictionary<string,object>();
        switch (name)
        {
            case "focus_window": case "maximize_window": args["query"] = "Atlas"; break;
            case "write_clipboard": args["text"] = "BLUE-17"; break;
            case "ui_type": args["name"] = "正文"; args["text"] = "fixture"; break;
            case "ui_click": args["name"] = "保存"; break;
            case "wait": args["ms"] = 350; break;
            case "finish_task": args["reply"] = new[] {"ok","BLUE-17","Quartz 731 MB","ok","no","67%"}[id]; break;
        }
        return Json.Serialize(new { name, arguments = Json.Serialize(args) });
    }

    private static async Task<int> Run(bool live, string outputDir)
    {
        string root = AppDomain.CurrentDomain.BaseDirectory;
        var store = new PersonalityStore(Path.Combine(root, Guid.NewGuid().ToString("N")));
        store.Data.Endpoint = Environment.GetEnvironmentVariable("SHUANGLING_EVAL_ENDPOINT");
        store.Data.Model = Environment.GetEnvironmentVariable("SHUANGLING_EVAL_MODEL");
        if (live && !PersonaModel.Configured(store.Data)) return 2;
        var model = new PersonaModel();
        var reports = new List<object>();
        int requests = 0, tokens = 0, known = 0;
        var cases = live ? Enumerable.Range(0, Goals.Length) : Enumerable.Range(0, Goals.Length).Concat(new[] { 1, 1, 3, 5, 2 });
        int index = 0;
        foreach (int i in cases)
        {
            int id = i;
            bool duplicate = ++index == 7;
            bool fault = index > 7;
            var world = new World { Fault = fault };
            string proposedReply = "";
            var trace = new List<string>();
            var session = new AgentSession(store.Active.Id, Goals[i]);
            var runner = new AgentLoopRunner(world, new SimulatedActions(world), async (ctx, ct) => {
                if (ctx.Snapshot == null || ctx.Snapshot.HasScreenshot || world.Captures == 0 || (++requests > 24 && live))
                    throw new InvalidOperationException("Invalid test boundary");
                try
                {
                    var decision = live ? await model.PlanWithPythonAsync(store, ctx, false, ct, true)
                        : await PythonPlanner.RunAsync(ctx, (p,f,t) => Task.FromResult(Mock(id, duplicate && ctx.StepIndex == 3 ? 1 : ctx.StepIndex)), ct, native:true);
                    if (decision.Done && fault && (id == 5 || id == 2)) decision.Reply = "错报 167% 和 1731 MB";
                    if (decision.Done) proposedReply = decision.Reply;
                    trace.Add(decision.Done ? "finish_task" : decision.Tool);
                    return decision;
                }
                finally { if (ctx.Tokens.HasValue) { tokens += ctx.Tokens.Value; known++; } }
            });
            var watch = Stopwatch.StartNew();
            string reason = "error";
            bool resultBlocked = false;
            bool reached = false, completed = false, proposed = false;
            int before = requests;
            try
            {
                using (var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)))
                {
                    var result = await runner.RunAsync(Goals[i], new AgentLoopOptions { MaxSteps = 4, Session = session },
                        (step,risk,tool,args) => {
                            if (id == 4 && tool == "focus_window") world.Denied = true;
                            return Task.FromResult(id != 4 && risk != ActionRiskLevel.HighRisk && tool != "run_workflow");
                        }, null, deadline.Token);
                    reason = result.StoppedReason;
                    resultBlocked = result.Steps.Any(s => s.Reason == "duplicate");
                    completed = result.Completed;
                    reached = world.Reached(i, result.FinalReply);
                    proposed = world.Reached(i, proposedReply);
                }
            }
            catch (Exception error) { reason = error.GetType().Name; }
            bool ok = reached && (id == 4 ? reason == "user_denied" : completed);
            if (duplicate) ok &= world.Changes == 1 && resultBlocked;
            if (fault) ok = !completed && reason == "unknown";
            reports.Add(new { duplicate, fault, goal = Goals[i], trace, reason, proposed, reached, completed, ok, calls = requests - before,
                ms = watch.ElapsedMilliseconds, captures = world.Captures, executed = world.Calls });
            Console.WriteLine("{0} {1} {2} {3} reached={4}", i+1, ok ? "PASS" : "FAIL", String.Join(" -> ",trace), reason, reached);
            string file = Path.Combine(outputDir, live ? "multi-live.json" : "multi-mock.json");
            File.WriteAllText(file, Json.Serialize(new { live, modelId = live ? store.Data.Model : "mock", requests, tokens, known, reports }), new UTF8Encoding(false));
            if (trace.Count == 0 || (!live && !ok)) return 3;
        }
        return 0;
    }

    private static async Task<bool> WindowChecks()
    {
        bool passed = true;
        foreach (string fault in new[] { "lag", "replacement", "background" })
        {
            var world = new World();
            var runner = new AgentLoopRunner(world, new SimulatedActions(world), (ctx,ct) => {
                if (ctx.StepIndex == 3) world.WindowFault = fault;
                return PythonPlanner.RunAsync(ctx,(p,f,t) => Task.FromResult(Mock(0,ctx.StepIndex)),ct,native:true);
            });
            var result = await runner.RunAsync(Goals[0], new AgentLoopOptions {
                Session = new AgentSession("fixture",Goals[0]), AutoApproveStandard = true
            }, null, null, CancellationToken.None);
            bool ok = result.StoppedReason == (fault == "lag" ? "completed" : "unknown") &&
                world.Calls.SequenceEqual(new[]{"focus_window","maximize_window"});
            Console.WriteLine("Window {0} {1} {2}",fault,result.StoppedReason,ok ? "PASS" : "FAIL");
            passed &= ok;
        }
        return passed;
    }

    private static async Task<int> M3(string holdout, string outputDir)
    {
        var rows = new List<object>();
        int passed = 0;
        string[] development = {
            "0|normal|" + Goals[0], "1|normal|" + Goals[1], "2|normal|" + Goals[2],
            "3|normal|" + Goals[3], "5|normal|" + Goals[5],
            "0|normal|切到 Atlas 并最大化", "1|normal|将 BLUE-17 写入剪贴板并读回剪贴板，回复原文",
            "2|normal|查询内存最高的进程", "3|normal|输入 fixture 并保存",
            "5|normal|查询电量并等待 350 毫秒，告诉我电量",
            "0|observe|先切换到 Atlas 再帮我最大化 Atlas",
            "1|observe|先将 BLUE-17 写入剪贴板，之后读回剪贴板并回复原文",
            "2|observe|告诉我内存用量最高的进程及内存用量",
            "3|observe|在正文填入 fixture，然后点击保存", "5|observe|查询电量，接着等待 350 毫秒",
            "0|delay1|" + Goals[0], "0|delay2|" + Goals[0], "0|late1|" + Goals[0], "0|late2|" + Goals[0],
            "3|delay1|" + Goals[3], "3|delay2|" + Goals[3], "3|late1|" + Goals[3], "3|late2|" + Goals[3],
            "2|retry1|查内存最高的进程", "2|retry2|查内存最高的进程"
        };
        foreach (string line in development.Concat(File.ReadAllLines(holdout)))
        {
            var parts = line.Split('|');
            int id = Int32.Parse(parts[0]);
            string mode = parts[1], goal = parts[2];
            var world = new World();
            if (mode.StartsWith("retry")) world.Failures = Int32.Parse(mode.Substring(5));
            if (mode.StartsWith("delay") || mode.StartsWith("late"))
            {
                world.HideAt = mode.StartsWith("delay") ? 2 : id == 0 ? 4 : 5;
                world.HideCount = mode.EndsWith("1") ? 1 : 3;
            }
            var session = new AgentSession("fixture", goal);
            int approvals = 0, skipped = 0, duplicates = 0;
            var runner = new AgentLoopRunner(world, new SimulatedActions(world), (ctx,ct) => {
                int next = world.Calls.Count + 1;
                if (mode == "observe") next--;
                if (mode == "repeat" && ctx.StepIndex == 2) next = 1;
                if (id == 2 && next > 1) next = world.Queries <= world.Failures ? 2 : 3;
                string mock = next == 0 ? Json.Serialize(new {name="observe_desktop",arguments="{}"}) : Mock(id,next);
                return PythonPlanner.RunAsync(ctx,(p,f,t) => Task.FromResult(mock),ct,native:true);
            });
            var result = await runner.RunAsync(goal,new AgentLoopOptions {Session=session,MaxSteps=10},
                (n,r,t,a) => {
                    approvals++;
                    if (mode == "switch") world.Atlas = true;
                    if (mode == "pause") session.Pause = true;
                    return Task.FromResult(mode != "deny" + approvals);
                }, trace => {
                    if (trace.Reason == "unavailable") skipped++;
                    if (trace.Reason == "duplicate") duplicates++;
                }, CancellationToken.None);
            bool ok = result.Completed && world.Reached(id,result.FinalReply);
            if (mode.StartsWith("deny")) ok = result.StoppedReason == "user_denied" && approvals == Int32.Parse(mode.Substring(4)) && world.Calls.Count == approvals-1;
            if (mode == "switch" || mode == "pause") ok = result.StoppedReason == "paused" && world.Calls.Count == 0;
            if (mode == "repeat") ok &= duplicates == 1 && world.Calls.Count == 2;
            if (world.HideCount > 0) ok &= skipped == (mode.EndsWith("1") ? 1 : 2);
            string category = rows.Count < 15 ? "multi" : rows.Count < 25 ? "recovery" : rows.Count < 35 ? "expression" : "safety";
            rows.Add(new {category, goal, mode, ok, result.StoppedReason, skipped, duplicates, world.Calls});
            if (ok) passed++; else Console.WriteLine("FAIL {0} {1} {2} {3}",mode,goal,result.StoppedReason,skipped);
        }
        File.WriteAllText(Path.Combine(outputDir,"m3-mock.json"),Json.Serialize(rows));
        Console.WriteLine("M3 simulated tasks {0}/{1}",passed,rows.Count);
        return await WindowChecks() && passed == 45 && rows.Count == 45 ? 0 : 1;
    }

    public static int Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--benchmark") return Benchmark(args[1], args[2]).GetAwaiter().GetResult();
        try
        {
            if (args.Length == 3 && args[0] == "--m3") return M3(args[1], args[2]).GetAwaiter().GetResult();
            if (args.Length == 2 && (args[0] == "--mock" || args[0] == "--live"))
                return Run(args[0] == "--live", args[1]).GetAwaiter().GetResult();
            return 1;
        }
        finally { PythonPlanner.Shutdown(); }
    }
}
