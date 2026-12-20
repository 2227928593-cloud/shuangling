using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

internal static partial class MultiStepTests
{
    private sealed class Scenario
    {
        public int id { get; set; }
        public int world { get; set; }
        public string mode { get; set; }
        public string goal { get; set; }
        public string category { get; set; }
    }

    // Never opens a socket. Only synthetic protocol replies enter the real model adapter.
    private sealed class Replay : HttpMessageHandler
    {
        internal string Answer;
        internal bool Marker;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
        {
            Marker = (await req.Content.ReadAsStringAsync()).Contains("PRIVATE_MARKER");
            return new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(Json.Serialize(new { choices = new[] { new { message = new { content = Answer } } } }))
            };
        }
    }

    private static PersonalityStore FixtureStore()
    {
        var store = new PersonalityStore(AppDomain.CurrentDomain.BaseDirectory);
        store.Data.Endpoint = "https://api.example.com/v1/chat/completions";
        store.Data.Model = "replay";
        store.Data.Active = store.Active.Id;
        return store;
    }

    private static async Task<bool> Privacy(string mode)
    {
        var store = FixtureStore();
        var memory = store.MemoryFor(store.Active.Id);
        string marker = "PRIVATE_MARKER";
        store.Data.Proactive = store.Data.Timer = true;
        store.AllowChatNotes = mode != "off";
        if (mode == "legacy" || mode == "task")
            memory.Turns.Add(new PersonaTurn { Role = "assistant", Source = mode == "legacy" ? null : "task", Text = marker });
        else if (mode == "other") store.MemoryFor("other").AddNote(marker);
        else if (mode == "recent" || mode == "expired" || mode == "proactive")
        {
            memory.AddTurn("user", marker, DateTime.UtcNow);
            if (mode == "expired") for (int i = 0; i < 8; i++) memory.AddTurn("user","later",DateTime.UtcNow);
        }
        else
        {
            memory.AddNote(marker);
            if (mode == "deleted") memory.Notes.Remove(marker);
            if (mode == "revoked") store.AllowChatNotes = false;
        }
        var replay = new Replay { Answer = Json.Serialize(new { text = "ok", initiate = true }) };
        using (var client = new HttpClient(replay))
            await new PersonaModel(client).ReplyAsync(store, "timer-1", mode == "proactive", CancellationToken.None);
        return replay.Marker;
    }

    private static async Task<object> Trial(Scenario c, string engine)
    {
        int id = c.world, requests = 0, approvals = 0;
        var mode = c.mode;
        var world = new World { Fault = mode == "fault", Failures = mode.StartsWith("retry") ? Int32.Parse(mode.Substring(5)) : 0 };
        if (mode.StartsWith("delay") || mode.StartsWith("late") || mode == "observeDelay")
        {
            world.HideAt = mode == "observeDelay" ? 3 : mode.StartsWith("delay") ? 2 : id == 0 ? 4 : 5;
            world.HideCount = mode.EndsWith("2") ? 3 : 1;
        }
        var replay = new Replay();
        using (var client = new HttpClient(replay))
        using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(25)))
        {
            var store = FixtureStore();
            var model = new PersonaModel(client);
            var watch = Stopwatch.StartNew();
            var runner = new AgentLoopRunner(world, new SimulatedActions(world), async (ctx, token) => {
                requests++;
                if (mode == "cancelPlan") stop.Cancel();
                int next = world.Calls.Count(x => x != "observe_desktop") + 1;
                if (mode == "repeat" && ctx.StepIndex == 2) next = 1;
                if (id == 2) next = world.Queries > world.Failures ? 3 : 1;
                if (mode == "early") next = 3;
                bool observe = ((mode == "observe" || mode == "observeDelay") && ctx.StepIndex == 1)
                    || (mode == "observe2" && ctx.StepIndex <= 2) || (mode == "observeBetween" && ctx.StepIndex == 2);
                string native = observe ? Json.Serialize(new { name = "observe_desktop", arguments = "{}" }) : Mock(id,next);
                if (mode == "fault" && next == 3 && (id == 2 || id == 5))
                    native = Json.Serialize(new { name = "finish_task", arguments = Json.Serialize(new { reply = "1731 MB 167%" }) });
                var call = Json.Deserialize<Dictionary<string,string>>(native);
                var args = Json.Deserialize<Dictionary<string,object>>(call["arguments"]);
                bool done = call["name"] == "finish_task";
                string answer = done ? Json.Serialize(new { done = true, reply = args["reply"] })
                    : Json.Serialize(new { done = false, tool = call["name"], arguments = args });
                if (engine == "cs")
                {
                    replay.Answer = answer;
                    return await model.PlanAgentStepAsync(store, ctx.Goal, ctx.ToolCatalogText, ctx.HistoryText,
                        ctx.Snapshot.ToModelContextText(), null, ctx.StepIndex, ctx.MaxSteps, token);
                }
                return await PythonPlanner.RunAsync(ctx, (p,f,t) => Task.FromResult(engine == "native" ? native : answer),
                    token, native: engine == "native");
            });
            var options = new AgentLoopOptions { MaxSteps = 6,
                Session = engine == "cs" ? null : new AgentSession("fixture", c.goal) };
            string reason;
            bool completed = false, reached = false;
            try
            {
                var result = await runner.RunAsync(c.goal, options, (n,r,t,a) => {
                    approvals++;
                    if (mode == "cancel1") stop.Cancel();
                    if (mode == "switch") world.Atlas = true;
                    return Task.FromResult(mode != "deny" + approvals);
                }, trace => {
                    if (mode == "cancelReceipt") stop.Cancel();
                    if (mode == "fault" && id == 0 && world.Max) world.WindowFault = "replacement";
                }, stop.Token);
                reason = result.StoppedReason;
                completed = result.Completed;
                reached = world.Reached(id, result.FinalReply) && world.WindowFault == null;
            }
            catch (OperationCanceledException) { reason = "cancelled"; }
            return new { c.id, engine, reason, completed, reached, requests, approvals, world.Calls, world.Changes, ms = watch.ElapsedMilliseconds };
        }
    }

    private static async Task<int> Benchmark(string root, string outputDir)
    {
        try
        {
            var rows = new List<object>();
            var cases = Json.Deserialize<Scenario[]>(File.ReadAllText(Path.Combine(root,"evaluations","scenarios.json")));
            foreach (var c in cases)
            {
                if (c.category == "tool") continue;
                if (c.category == "privacy") rows.Add(new { c.id, engine = "chat", marker = await Privacy(c.mode) });
                else foreach (var engine in new[] { "cs", "json", "native" }) rows.Add(await Trial(c, engine));
            }
            File.WriteAllText(Path.Combine(outputDir, "benchmark-raw.json"), Json.Serialize(rows));
            return 0;
        }
        finally { PythonPlanner.Shutdown(); }
    }
}
