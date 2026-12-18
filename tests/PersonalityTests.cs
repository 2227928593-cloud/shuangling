using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal static class PersonalityTests
{
    private static readonly DateTime Epoch = new DateTime(2026, 1, 10, 10, 0, 0, DateTimeKind.Utc);

    private static void Check(bool test, string name)
    {
        if (!test) throw new InvalidOperationException(name);
    }

    public static int Main()
    {
        string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "personality-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            M4Tests.Run();
            Store(root);
            Policy();
            FocusCompletionEvents();
            FocusCooldownPersistence(root);
            FocusPreference(root);
            Emotion();
            TodayTasks().GetAwaiter().GetResult();
            Model(root).GetAwaiter().GetResult();
            ToolModel().GetAwaiter().GetResult();
            ReadQueryIntentsAndFocus();
            NewReadToolModel(root).GetAwaiter().GetResult();
            StartFocusModel().GetAwaiter().GetResult();
            UpdateTodoModel(root).GetAwaiter().GetResult();
            LaunchPresetTests.Run(root).GetAwaiter().GetResult();
            FileToolTests.Run(root).GetAwaiter().GetResult();
            MemoryGovernance(root).GetAwaiter().GetResult();
            Console.WriteLine("PASS: persona CRUD, JSON and isolation; policy guards and triggers; focus completion, persisted cooldown and isolated preferences; mood expiry; HTTP request and structured model responses; read-only tools and timeouts");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { foreach (var file in Directory.GetFiles(root)) File.Delete(file); Directory.Delete(root); }
    }

    private static void Store(string root)
    {
        var store = new PersonalityStore(root);
        Check(store.Profiles.Count() == 6 && !store.Data.Proactive, "default profiles");
        var first = store.SaveProfile(new PetPersona { Name = "A", Prompt = "one", Humor = 999 }, null);
        var second = store.SaveProfile(new PetPersona { Name = "B", Prompt = "two" }, null);
        store.Data.Active = first.Id;
        var memory = store.MemoryFor(first.Id);
        memory.AddNote("only A");
        memory.MarkProactive("app-Files", "Hi!", Epoch);
        Check(memory.Repeats("hi") && store.MemoryFor(second.Id).Turns.Count == 0, "private memory isolation");
        store.Save();
        store = new PersonalityStore(root);
        Check(store.Active.Id == first.Id && store.Active.Humor == 100 && store.MemoryFor(first.Id).AwaitingReply, "round trip");
        string file = Path.Combine(root, "profile.json");
        store.Export(file, store.Active);
        string exported = File.ReadAllText(file);
        Check(!exported.Contains(first.Id) && !exported.Contains("only A") && !exported.Contains("AwaitingReply"), "profile-only export");
        var imported = store.Import(file);
        Check(imported.Id != first.Id && imported.Prompt == "one", "fresh import id");
        Check(store.Delete(first.Id) && !store.Data.Memory.ContainsKey(first.Id) && store.Active.Id.StartsWith("preset-"), "delete and fallback");
    }

    private static void Policy()
    {
        var settings = new PersonalityData { Proactive = true, Frequency = 30, Cooldown = 15 };
        var profile = new PetPersona { Initiative = 100 };
        var memory = new PersonaMemory();
        var context = new InteractionContext { Available = true, Inactive = 2000, App = "Browsing", Hour = 10 };
        var policy = new ProactivePolicy();
        var rng = new Random(42);
        policy.Reset(Epoch, settings, profile, rng);
        Check(policy.Pick(Epoch, settings, profile, memory, context) == null, "startup delay");
        context.Event = "app-Browsing";
        Check(policy.Pick(Epoch.AddMinutes(1), settings, profile, memory, context) == context.Event, "stable event");
        Check(policy.Pick(Epoch.AddMinutes(2), settings, profile, memory, context) == null, "same event suppressed");
        memory.AwaitingReply = true;
        Check(policy.Pick(Epoch.AddHours(2), settings, profile, memory, context) == null, "unanswered message prevents follow-up");
        memory.AddTurn("user", "yes", Epoch);
        context.Quiet = true;
        Check(!policy.CanSpeak(Epoch.AddHours(2), settings, memory, context), "DND");
        context.Quiet = false; context.FullScreen = true;
        settings.LastProactive = Epoch.Ticks;
        Check(!policy.CanSpeak(Epoch.AddMinutes(25), settings, memory, context), "fullscreen cooldown");
        context.FullScreen = false; context.Focused = true; context.Event = null;
        Check(policy.Pick(Epoch.AddMinutes(32), settings, profile, memory, context) == null, "slower focus interval");
        context.Focused = false; memory.AddNote("my lesson");
        Check(policy.Pick(Epoch.AddHours(1), settings, profile, memory, context) == "smart-note", "intelligent note trigger");
        settings.Smart = false;
        memory.Topics.Add("timer-0");
        Check(policy.Pick(Epoch.AddHours(1), settings, profile, memory, context) != "timer-0", "recent topic not repeated");

        settings.Frequency = 0; settings.Cooldown = 0; settings.Normalize();
        Check(settings.Frequency == 2 && settings.Cooldown == 1, "short interval settings persist");
        memory = new PersonaMemory();
        policy.Reset(Epoch, settings, profile, rng);
        Check(!policy.CanSpeak(Epoch.AddSeconds(59), settings, memory, context), "short cooldown still applies");
        Check(policy.Pick(Epoch.AddMinutes(2), settings, profile, memory, context) != null, "short cadence actually triggers");
    }

    private static void FocusCompletionEvents()
    {
        var settings = new PersonalityData { Proactive = true };
        var profile = new PetPersona { Initiative = 100 };
        var memory = new PersonaMemory();
        var context = new InteractionContext { Available = true, Focused = true };
        var policy = new ProactivePolicy();
        var rng = new Random(42);
        DateTime now = Epoch.AddMinutes(25);
        policy.Reset(Epoch, settings, profile, rng);

        Guid sessionId = Guid.NewGuid();
        var completed = new SystemEvent(sessionId, SystemEventKind.FocusCompleted, now);
        Check(policy.TryConsumeEvent(completed, settings, profile, memory, context), "focus completion can prompt without a model");
        policy.Reset(now, settings, profile, rng);
        var duplicate = new SystemEvent(sessionId, SystemEventKind.FocusCompleted, now.AddMinutes(2));
        Check(!policy.TryConsumeEvent(duplicate, settings, profile, memory, context), "same focus session prompts once even after policy reset");

        var quiet = new SystemEvent(Guid.NewGuid(), SystemEventKind.FocusCompleted, now.AddMinutes(2));
        context.Quiet = true;
        Check(!policy.TryConsumeEvent(quiet, settings, profile, memory, context), "DND suppresses focus completion");
        context.Quiet = false;
        Check(!policy.TryConsumeEvent(quiet, settings, profile, memory, context), "suppressed focus completion is discarded");

        settings.Quiet = true;
        var personalityQuiet = new SystemEvent(Guid.NewGuid(), SystemEventKind.FocusCompleted, now.AddMinutes(2));
        Check(!policy.TryConsumeEvent(personalityQuiet, settings, profile, memory, context), "personality DND suppresses focus completion");
        settings.Quiet = false;
        settings.Proactive = false;
        var disabled = new SystemEvent(Guid.NewGuid(), SystemEventKind.FocusCompleted, now.AddMinutes(2));
        Check(!policy.TryConsumeEvent(disabled, settings, profile, memory, context), "disabled proactive speech suppresses focus completion");
        settings.Proactive = true;
        settings.Memory["other"] = new PersonaMemory { AwaitingReply = true };
        var awaiting = new SystemEvent(Guid.NewGuid(), SystemEventKind.FocusCompleted, now.AddMinutes(2));
        Check(!policy.TryConsumeEvent(awaiting, settings, profile, memory, context), "unanswered message in another persona suppresses focus completion");
        settings.Memory.Clear();
        settings.LastProactive = now.Ticks;
        var coolingDown = new SystemEvent(Guid.NewGuid(), SystemEventKind.FocusCompleted, now.AddMinutes(20));
        Check(!policy.TryConsumeEvent(coolingDown, settings, profile, memory, context), "focused activity extends cooldown for focus completion");
        var afterCooldown = new SystemEvent(Guid.NewGuid(), SystemEventKind.FocusCompleted, now.AddMinutes(31));
        Check(policy.TryConsumeEvent(afterCooldown, settings, profile, memory, context), "a new focus completion can prompt after cooldown");
    }

    private static void FocusCooldownPersistence(string root)
    {
        var store = new PersonalityStore(root);
        store.Data.Proactive = true;
        store.Data.Cooldown = 15;
        store.Data.Memory.Clear();
        DateTime completed = DateTime.UtcNow.AddMinutes(-2);
        store.SaveProactiveCooldownAsync(completed).GetAwaiter().GetResult();

        var restarted = new PersonalityStore(root);
        Check(restarted.Data.LastProactive == completed.Ticks, "focus cooldown survives reopening the store");
        var policy = new ProactivePolicy();
        var profile = restarted.Active;
        var context = new InteractionContext { Available = true };
        var memory = restarted.MemoryFor(profile.Id);
        Check(!memory.AwaitingReply, "focus prompt does not start a pending conversation");
        policy.Reset(completed.AddMinutes(1), restarted.Data, profile, new Random(42));
        Check(!policy.CanSpeak(completed.AddMinutes(2), restarted.Data, memory, context), "focus cooldown still blocks after restart");
        Check(policy.CanSpeak(completed.AddMinutes(15), restarted.Data, memory, context), "saved cooldown expires at the original time");

        var pending = restarted.SaveProactiveCooldownAsync(completed.AddMinutes(1));
        restarted.Data.Frequency = 20;
        restarted.Save();
        pending.GetAwaiter().GetResult();
        var latest = new PersonalityStore(root);
        Check(latest.Data.Frequency == 20 && latest.Data.LastProactive == completed.AddMinutes(1).Ticks,
            "background cooldown save preserves later settings");
    }

    private static void FocusPreference(string root)
    {
        const string cute = "preset-cute", energy = "preset-energy";
        File.WriteAllText(Path.Combine(root, "personality.json"),
            "{\"Active\":\"preset-cute\",\"Proactive\":true,\"Cooldown\":12,\"Memory\":{" +
            "\"preset-cute\":{\"Notes\":[\"old note\"],\"Turns\":[{\"Role\":\"assistant\",\"Text\":\"old reply\"}]}}}");
        var store = new PersonalityStore(root);
        var memory = store.MemoryFor(store.Active.Id);
        Check(memory.AskToRecordNextStep == null && store.Data.Proactive && store.Data.Cooldown == 12 &&
            memory.Notes.Single() == "old note" && memory.Turns.Single().Text == "old reply", "legacy settings, notes and dialogue load without a preference");

        memory.AskToRecordNextStep = true;
        memory.AddTurn("user", "不用记录下一步", Epoch);
        Check(memory.AskToRecordNextStep == true, "declining in dialogue does not alter an explicit preference");
        store.Data.Active = energy;
        var other = store.MemoryFor(store.Active.Id);
        other.AddTurn("user", "不用记录下一步", Epoch);
        Check(other.AskToRecordNextStep == null, "declining in dialogue does not create a preference");
        other.AskToRecordNextStep = false;
        store.Save();

        store = new PersonalityStore(root);
        Check(store.Active.Id == energy && store.MemoryFor(energy).AskToRecordNextStep == false, "explicit no survives restart for second persona");
        store.Data.Active = cute;
        memory = store.MemoryFor(store.Active.Id);
        Check(memory.AskToRecordNextStep == true, "switching back restores first persona preference");
        memory.AskToRecordNextStep = null;
        store.Save();

        store = new PersonalityStore(root);
        memory = store.MemoryFor(cute);
        Check(memory.AskToRecordNextStep == null && store.MemoryFor(energy).AskToRecordNextStep == false &&
            memory.Notes.Single() == "old note" && memory.Turns.Count == 2, "deletion restores default for only the selected persona");
    }

    private static void Emotion()
    {
        var mood = new PetEmotion();
        mood.Set("害羞", Epoch);
        Check(mood.At(Epoch.AddSeconds(20)) == "shy" && mood.At(Epoch.AddSeconds(40)) == "calm", "mood persists and resets");
        mood.Set("unknown", Epoch);
        Check(mood.At(Epoch) == "calm", "unsupported mood fallback");
    }

    private static async Task Model(string root)
    {
        var handler = new ModelProbe();
        var model = new PersonaModel(new HttpClient(handler));
        var store = new PersonalityStore(root);
        var data = store.Data;
        data.Endpoint = "https://localhost:9999/v1/chat/completions"; data.Model = "unit-test";
        var persona = store.SaveProfile(new PetPersona { Name = "A", Prompt = "be gentle" }, null);
        data.Active = persona.Id;
        data.Proactive = true;
        var memory = store.MemoryFor(persona.Id);
        memory.AddNote("SENTINEL_EXPIRED_NOTE");
        for (int i = 0; i < 4; i++) memory.AddNote("old-note-" + i);
        memory.AddTurn("user", "SENTINEL_EXPIRED_TURN", Epoch);
        for (int i = 0; i < 6; i++) memory.AddTurn("user", "old-turn-" + i, Epoch);
        memory.AddNote("pinned context");
        memory.AddTurn("user", "hello", Epoch);
        store.MemoryFor("other").AddNote("SENTINEL_OTHER");
        memory.Topics.Add("SENTINEL_TOPIC");
        memory.AddNote("SENTINEL_NOTE");
        memory.AddTurn("user", "SENTINEL_HISTORY", Epoch);
        memory.Turns.Add(new PersonaTurn { Role = "assistant", Text = "SENTINEL_LEGACY" });
        handler.Output = "{\"text\":\"Hi\",\"emotion\":\"happy\",\"action\":\"launch\",\"initiate\":true}";
        var reply = await model.ReplyAsync(store, "timer-1", true, CancellationToken.None);
        Check(reply.Text == "Hi" && reply.Emotion == "happy" && reply.Action == "" && reply.Initiate, "structured reply allowlist");
        Check(!handler.Body.Contains("pinned context") && !handler.Body.Contains("be gentle") && !handler.Body.Contains("hello") && handler.Body.Contains("timer-1"), "proactive uses only trigger");
        string originalBody = handler.Body;
        memory.AskToRecordNextStep = true;
        handler.Output = "{\"initiate\":false}";
        Check(!(await model.ReplyAsync(store, "timer-1", true, CancellationToken.None)).Initiate, "model can abstain");
        Check(handler.Body == originalBody, "local preference does not change proactive HTTP payload");
        memory.AskToRecordNextStep = false;
        await model.ReplyAsync(store, null, false, CancellationToken.None);
        Check(!handler.Body.Contains("SENTINEL_LEGACY"), "legacy history must stay local");
        Check(!handler.Body.Contains("SENTINEL_NOTE"), "no notes without chat consent");
        store.AllowChatNotes = true;
        await model.ReplyAsync(store, null, false, CancellationToken.None);
        Check(handler.Body.Contains("pinned context") && handler.Body.Contains("be gentle") && handler.Body.Contains("hello"), "chat source allowlist");
        Check(handler.Body.Contains("SENTINEL_NOTE") && handler.Body.Contains("SENTINEL_HISTORY") && !handler.Body.Contains("SENTINEL_OTHER") && !handler.Body.Contains("SENTINEL_TOPIC"), "chat source isolation");
        var chat = new JavaScriptSerializer().Deserialize<ToolModelRequest>(handler.Body);
        Check(chat.messages.Length == 10 && chat.messages[0].role == "system" && chat.messages[1].role == "system" &&
            chat.messages[1].content.Contains("SENTINEL_NOTE") && chat.messages[9].role == "user" &&
            chat.messages[9].content == "SENTINEL_HISTORY" && !handler.Body.Contains("SENTINEL_EXPIRED"), "approved chat windows and sources");
        string explicitNoBody = handler.Body;
        memory.AskToRecordNextStep = null;
        await model.ReplyAsync(store, null, false, CancellationToken.None);
        Check(handler.Body == explicitNoBody, "local preference does not change chat HTTP payload");
        await model.PreviewAsync(data, persona, CancellationToken.None);
        Check(handler.Body.Contains("be gentle") && !handler.Body.Contains("SENTINEL_"), "preview source isolation");
        var before = handler.Calls;
        try { await model.ReplyAsync(store, "SENTINEL_TOPIC", true, CancellationToken.None); } catch (OutboundDenied) { }
        Check(handler.Calls == before, "unknown proactive trigger denied");
        handler.Output = "{\"name\":\"Little Dragon\",\"description\":\"warm\",\"prompt\":\"a full prompt\",\"initiative\":71,\"closeness\":28,\"humor\":55}";
        Check((await model.GenerateAsync(data, "friendly dragon", CancellationToken.None)).Initiative == 71, "profile generation");
        Check(handler.Body.Contains("friendly dragon") && !handler.Body.Contains("be gentle") && !handler.Body.Contains("SENTINEL_"), "generation source isolation");
        var registry = new AgentTools(() => data.Active, () => 0);
        foreach (var field in typeof(ToolMetadata).GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic))
        {
            if (field.FieldType != typeof(ToolMetadata)) continue;
            var metadata = (ToolMetadata)field.GetValue(null);
            if (metadata.Access == ToolAccess.ReadOnly)
                registry.RegisterRead(metadata, args => true, args => new ToolResult(ToolStatus.Success, "SENTINEL_FILE_RESULT"));
            else registry.RegisterWrite(metadata, args => true, (id, args, begin) => Task.FromResult(new ToolResult(ToolStatus.Success, "SENTINEL_TODO_RESULT")));
        }
        var staleProposal = registry.BeginRequest(ToolIntent.TodayTasks, true);
        int beforeDisable = handler.Calls;
        OutboundPolicy.ChangeBeforeTestSend = () => registry.SetEnabled(staleProposal.ToolName, false);
        try { await model.ProposeToolAsync(data, staleProposal, CancellationToken.None); } catch (OutboundDenied) { }
        Check(handler.Calls == beforeDisable, "tool disabled before dispatch must stop");
        registry.SetEnabled(staleProposal.ToolName, true);
        foreach (ToolIntent intent in Enum.GetValues(typeof(ToolIntent)))
        {
            var operation = registry.BeginRequest(intent, true);
            handler.Output = new JavaScriptSerializer().Serialize(new { name = operation.ToolName, arguments = new object() });
            int calls = handler.Calls;
            await model.ProposeToolAsync(data, operation, CancellationToken.None);
            var wire = new JavaScriptSerializer().Deserialize<ToolModelRequest>(handler.Body);
            Check(handler.Calls == calls + 1 && wire.messages.Length == 2 && wire.messages[1].content == operation.IntentText &&
                wire.messages[0].content.Contains(operation.ToolName) && !handler.Body.Contains("SENTINEL_") &&
                !handler.Body.Contains(operation.RequestId.ToString()), "all tool proposal source boundaries");
        }
        foreach (string url in new[] { "http://example.com/v1/chat/completions", "http://localhost:9999/v1/chat/completions", "https://user:pass@example.com/v1/chat/completions" })
        {
            bool rejected = false;
            try { PersonaModel.Endpoint(url); } catch (ArgumentException) { rejected = true; }
            Check(rejected, "unsafe endpoint accepted");
        }
        foreach (Action change in new Action[] {
            () => data.Endpoint = "https://synthetic.invalid/v1/chat/completions",
            () => data.Active = "other",
            () => { OutboundPolicy.Invalidate(); },
            () => { var previous = data.Active; data.Active = "other"; OutboundPolicy.Invalidate(); data.Active = previous; OutboundPolicy.Invalidate(); }
        })
        {
            data.Endpoint = "https://localhost:9999/v1/chat/completions"; data.Active = persona.Id;
            int count = handler.Calls;
            OutboundPolicy.ChangeBeforeTestSend = change;
            try { await model.GenerateAsync(data, "synthetic", CancellationToken.None); } catch (OutboundDenied) { }
            Check(handler.Calls == count, "configuration changed before dispatch");
        }
        handler.Output = "garbage";
        bool invalid = false;
        try { await model.ReplyAsync(store, null, false, CancellationToken.None); }
        catch (FormatException) { invalid = true; }
        Check(invalid, "malformed output accepted");
    }

    private static async Task TodayTasks()
    {
        var tools = new AgentTools(() => "test-persona", () => 0);
        var done = new DayTask { Text = "completed-local", Done = true };
        var remaining = new DayTask { Text = "pending-local" };
        var tasks = new[] { done, remaining };
        string savedDay = Epoch.ToString("yyyy-MM-dd");
        int reads = 0;
        TodayTaskQuery.Register(tools, delegate { reads++; return TodayTaskQuery.Read(Epoch, savedDay, tasks); });
        var request = tools.BeginRequest(ToolIntent.TodayTasks);
        var offline = TodayTaskQuery.LocalCall();
        Check(TodayTaskQuery.Matches("今天还有哪些学习任务没完成？") &&
            TodayTaskQuery.Matches("帮我看看今天有哪些没完成的任务") &&
            !TodayTaskQuery.Matches("明天有哪些任务没完成") &&
            !TodayTaskQuery.Matches("不要查询今天还有哪些任务没完成"), "only explicit local query intent");
        Check((await tools.ExecuteAsync(null, offline)).Status == ToolStatus.Denied, "no tool permission for unsolicited interactions");
        Check((await tools.ExecuteAsync(new AgentTools(() => "test-persona", () => 0).BeginRequest(ToolIntent.TodayTasks), offline)).Status == ToolStatus.Denied, "local authorization is bound to one tool");
        var unknown = AgentToolCall.Parse("{\"name\":\"unregistered\",\"arguments\":{}}");
        Check((await tools.ExecuteAsync(request, unknown)).Status == ToolStatus.UnknownTool, "unregistered tool rejected");
        var extra = AgentToolCall.Parse("{\"name\":\"get_today_tasks\",\"arguments\":{\"date\":\"yesterday\"}}");
        Check((await tools.ExecuteAsync(request, extra)).Status == ToolStatus.InvalidArguments && reads == 0,
            "invalid arguments rejected before invoking reader");
        foreach (string invalid in new[] { "not JSON", "{\"name\":\"get_today_tasks\",\"arguments\":[]}",
            "{\"name\":\"get_today_tasks\",\"arguments\":null}", "{name:\"get_today_tasks\",arguments:{}}",
            "{\"name\":\"get_today_tasks\",\"name\":\"get_today_tasks\"}", "{\"name\":\"get_today_tasks\",\"arguments\":{}}x",
            "{\"name\":\"get_today_tasks\",\"arguments\":{},\"result\":\"fabricated\"}" })
        {
            bool rejected = false;
            try { AgentToolCall.Parse(invalid); } catch (FormatException) { rejected = true; }
            Check(rejected, "malformed or unexpected tool response rejected: " + invalid);
        }

        var result = await tools.ExecuteAsync(request, offline);
        Check(result.Status == ToolStatus.Success && result.Text.Contains(remaining.Text) && !result.Text.Contains(done.Text),
            "offline query shows only unchecked tasks");
        Check(done.Done && !remaining.Done && tasks.Length == 2 && reads == 1, "query preserves source data");
        remaining.Done = true;
        Check((await tools.ExecuteAsync(request, offline)).Text.Contains("已全部完成"), "all checked tasks");
        savedDay = Epoch.AddDays(-1).ToString("yyyy-MM-dd");
        Check((await tools.ExecuteAsync(request, offline)).Text.Contains("还没有"), "old task list is not today's data");
        Check(TodayTaskQuery.Read(Epoch, Epoch.ToString("yyyy-MM-dd"), new DayTask[0]).Text.Contains("还没有"),
            "empty today list has no task data");
    }

    private static async Task ToolModel()
    {
        var handler = new ModelProbe { Output = "{\"name\":\"get_today_tasks\",\"arguments\":{}}" };
        var model = new PersonaModel(new HttpClient(handler));
        var data = new PersonalityData { Endpoint = "https://localhost:9999/v1/chat/completions", Model = "unit-test" };
        data.Memory["preset-cute"] = new PersonaMemory { AskToRecordNextStep = true };
        data.Memory["preset-cute"].AddNote("PRIVATE_NOTE");
        data.Memory["preset-cute"].AddTurn("user", @"C:\PRIVATE_PATH\clip.txt", Epoch);
        int reads = 0, writes = 0, personalityVersion = 0;
        var tools = new AgentTools(() => "test-persona", () => personalityVersion);
        TodayTaskQuery.Register(tools, () => {
            reads++;
            return new ToolResult(ToolStatus.Success, "PRIVATE_TODO_RESULT");
        });
        tools.RegisterWrite(ToolMetadata.CreateTodo, args => true,
            (id, args, begin) => {
                writes++;
                return Task.FromResult(new ToolResult(ToolStatus.Success, "PRIVATE_TODO_RESULT"));
            });
        bool duplicate = false;
        try { TodayTaskQuery.Register(tools, () => null); }
        catch (ArgumentException) { duplicate = true; }
        Check(duplicate, "duplicate tool registration rejected");

        var query = tools.BeginRequest(ToolIntent.TodayTasks, true);
        var todo = tools.BeginRequest(ToolIntent.CreateTodo, true);
        Check(query.Catalog.Count == 1 && query.Catalog[0].Name == TodayTaskQuery.ToolName &&
            query.Catalog[0].Access == ToolAccess.ReadOnly && !query.Catalog[0].CanReturnResultToModel &&
            todo.Catalog.Count == 1 && todo.Catalog[0].Name == TodoTool.Name &&
            todo.Catalog[0].Access == ToolAccess.Write && !todo.Catalog[0].CanReturnResultToModel,
            "registry projects only tools allowed by each intent");
        var proposed = await model.ProposeToolAsync(data, query, CancellationToken.None);
        string queryBody = handler.Body;
        var request = new JavaScriptSerializer().Deserialize<ToolModelRequest>(queryBody);
        Check(request.messages.Length == 2 && request.messages[0].role == "system" &&
            request.messages[1].role == "user" && request.messages[1].content == TodayTaskQuery.UserQuestion &&
            queryBody.Contains(TodayTaskQuery.ToolName) && !queryBody.Contains(TodoTool.Name) &&
            !queryBody.Contains("PRIVATE") && !queryBody.Contains("AskToRecordNextStep"), "query request uses its catalog and fixed intent");
        int requestsBeforeExecution = handler.Calls;
        Check(tools.ValidateProposal(query, proposed) == null &&
            (await tools.ExecuteAsync(query, proposed)).Status == ToolStatus.Success &&
            handler.Calls == requestsBeforeExecution, "approved read result is not sent to the model");

        data.Active = "preset-energy";
        data.Memory["preset-cute"].AddNote("PRIVATE_CLIPBOARD_DIARY");
        await model.ProposeToolAsync(data, query, CancellationToken.None);
        Check(handler.Body == queryBody, "local data changes do not affect the proposal body");

        handler.Output = "{\"name\":\"create_todo\",\"arguments\":{}}";
        var crossIntent = tools.BeginRequest(ToolIntent.TodayTasks, true);
        var crossTool = await model.ProposeToolAsync(data, crossIntent, CancellationToken.None);
        Check(tools.ValidateProposal(crossIntent, crossTool).Status == ToolStatus.Denied &&
            (await tools.ExecuteAsync(crossIntent, crossTool)).Status == ToolStatus.Denied &&
            (await tools.ExecuteAsync(crossIntent, TodayTaskQuery.LocalCall())).Status == ToolStatus.Denied &&
            reads == 1 && writes == 0, "registered tool outside the sent intent is rejected and neither handler runs");

        var todoProposal = await model.ProposeToolAsync(data, todo, CancellationToken.None);
        request = new JavaScriptSerializer().Deserialize<ToolModelRequest>(handler.Body);
        Check(todoProposal.Name == TodoTool.Name && todoProposal.Arguments.Count == 0 &&
            request.messages.Length == 2 && request.messages[1].content == "添加一条明日待办" &&
            !handler.Body.Contains(TodayTaskQuery.ToolName) && !handler.Body.Contains("PRIVATE") &&
            !handler.Body.Contains("AskToRecordNextStep"), "model todo proposal uses no local title or approval data");
        Check(tools.ValidateProposal(todo, todoProposal) == null &&
            (await tools.ExecuteAsync(todo, TodoTool.Preview("local only", Epoch))).Status == ToolStatus.Denied &&
            writes == 0, "proposal alone never authorizes a write");

        var taintedRequest = tools.BeginRequest(ToolIntent.CreateTodo, true);
        handler.Output = "{\"name\":\"create_todo\",\"arguments\":{\"title\":\"model supplied\"}}";
        var tainted = await model.ProposeToolAsync(data, taintedRequest, CancellationToken.None);
        var localCall = TodoTool.Preview("local only", Epoch);
        var approval = new ToolApproval(taintedRequest.RequestId);
        approval.Update(localCall);
        Check(tools.ValidateProposal(taintedRequest, tainted).Status == ToolStatus.InvalidArguments &&
            (await tools.ExecuteAsync(taintedRequest, localCall, approval.Confirm())).Status == ToolStatus.Denied &&
            writes == 0, "parameters in an otherwise allowed proposal cannot be dropped and then executed");

        handler.Output = "{\"name\":\"get_today_tasks\",\"arguments\":{}}";
        var stale = tools.BeginRequest(ToolIntent.TodayTasks, true);
        var response = await model.ProposeToolAsync(data, stale, CancellationToken.None);
        tools.ChangePersonaVersion(() => personalityVersion++);
        Check(tools.ValidateProposal(stale, response).Status == ToolStatus.Denied && reads == 1,
            "model response cannot rebind to the new personality version");
        Check(tools.SetEnabled(TodayTaskQuery.ToolName, false) &&
            tools.BeginRequest(ToolIntent.TodayTasks, true).Catalog.Count == 0, "disabled tool is omitted from catalog");
        tools.SetEnabled(TodayTaskQuery.ToolName, true);

        handler.Output = "{ malformed }";
        bool invalid = false;
        try { await model.ProposeToolAsync(data, tools.BeginRequest(ToolIntent.TodayTasks, true), CancellationToken.None); }
        catch (FormatException) { invalid = true; }
        Check(invalid, "malformed model tool proposal fails without data");
        handler.BlockUntilCancelled = true;
        bool timedOut = false;
        using (var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(30)))
        {
            try { await model.ProposeToolAsync(data, tools.BeginRequest(ToolIntent.TodayTasks, true), deadline.Token); }
            catch (OperationCanceledException) { timedOut = true; }
        }
        Check(timedOut, "model tool proposal honors query deadline");
    }

    private static void ReadQueryIntentsAndFocus()
    {
        Check(new[] { " 查看今日待办？ ", "今天有哪些待办", "今天有几条待办。" }.All(TodoListQuery.Matches) &&
            new[] { "查看专注状态", "现在是什么专注状态？", " 番茄钟还剩多久? " }.All(FocusStatusQuery.Matches),
            "both new tools accept their explicit whole-sentence intents");
        foreach (string text in new[] { "别查看今日待办", "「查看专注状态」", "查看今日待办并查看专注状态",
            "看看待办", "明天有哪些待办", "今天还有哪些学习任务没完成", "把复习加入明日待办" })
            Check(!TodoListQuery.Matches(text) && !FocusStatusQuery.Matches(text), "no new tool authorization for " + text);

        var samples = new[] {
            FocusStatusQuery.Read(Epoch, DateTime.MinValue, 0, false),
            FocusStatusQuery.Read(Epoch, Epoch.AddMilliseconds(1100), 0, false),
            FocusStatusQuery.Read(Epoch, Epoch.AddSeconds(90), 0, true),
            FocusStatusQuery.Read(Epoch, DateTime.MinValue, 71, false),
            FocusStatusQuery.Read(Epoch.AddHours(1), DateTime.MinValue, 32, true),
            FocusStatusQuery.Read(Epoch, Epoch, 0, false),
            FocusStatusQuery.Read(Epoch, Epoch.AddSeconds(-1), 0, true)
        };
        Check(samples.Select(x => x.State).SequenceEqual(new[] { FocusState.Idle, FocusState.Focusing, FocusState.Break,
            FocusState.PausedFocus, FocusState.PausedBreak, FocusState.Focusing, FocusState.Break }) &&
            samples.Select(x => x.RemainingSeconds).SequenceEqual(new[] { 0, 2, 90, 71, 32, 0, 0 }),
            "focus snapshot covers idle, running, both pauses and timer boundaries");
    }

    private static async Task NewReadToolModel(string root)
    {
        var handler = new ModelProbe();
        var model = new PersonaModel(new HttpClient(handler));
        var data = new PersonalityData { Endpoint = "https://localhost:9999/v1/chat/completions", Model = "unit-test" };
        var tools = new AgentTools(() => "test-persona", () => 0);
        var store = new TodoStore(root);
        string file = Path.Combine(root, "todos.json");
        var json = new JavaScriptSerializer();
        Action<string, string> setTodo = (title, date) => File.WriteAllText(file,
            json.Serialize(new[] { new TodoItem { RequestId = Guid.NewGuid(), Title = title, Date = date } }));
        setTodo("PRIVATE_TODO_TITLE", "2026-01-10");
        CompleteTodoTool.Register(tools, store);
        var completion = tools.BeginRequest(ToolIntent.CompleteTodo, true);
        var metadata = completion.Catalog.Single();
        Check(metadata.Name == CompleteTodoTool.Name && metadata.Access == ToolAccess.Write && !metadata.CanReturnResultToModel &&
            CompleteTodoTool.Matches(" 完成待办。") && !new[] { "不要完成待办", "完成待办并开始专注", "「完成待办」" }.Any(CompleteTodoTool.Matches),
            "completion directory and whole sentence gate");
        handler.Output = "{\"name\":\"complete_todo\",\"arguments\":{}}";
        var proposed = await model.ProposeToolAsync(data, completion, CancellationToken.None);
        string completionBody = handler.Body;
        Check(tools.ValidateProposal(completion, proposed) == null && !completionBody.Contains("PRIVATE") &&
            !completionBody.Contains("2026-01-10") && json.Deserialize<ToolModelRequest>(completionBody).messages[1].content == "完成待办",
            "fixed intent and private local selection");
        var pendingCall = CompleteTodoTool.Preview((await store.ListAsync()).Single());
        Check((await tools.ExecuteAsync(completion, pendingCall)).Status == ToolStatus.Denied, "model proposal is not confirmation");
        var confirmation = new ToolApproval(completion.RequestId);
        confirmation.Update(pendingCall);
        int beforeConfirm = handler.Calls;
        Check((await tools.ExecuteAsync(completion, pendingCall, confirmation.Confirm())).Status == ToolStatus.Success &&
            handler.Calls == beforeConfirm, "confirmed completion ends locally");
        setTodo("PRIVATE_TODO_TITLE", "2026-01-10");
        Check(tools.ValidateProposal(completion, pendingCall).Status == ToolStatus.InvalidArguments &&
            tools.ValidateProposal(completion, TodayTaskQuery.LocalCall()) != null, "reject model params and out-of-directory tool");
        handler.BlockUntilCancelled = true;
        var expired = tools.BeginRequest(ToolIntent.CompleteTodo, true);
        bool cancelled = false;
        using (var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(30)))
        {
            try { await model.ProposeToolAsync(data, expired, timeout.Token); }
            catch (OperationCanceledException) { cancelled = true; }
        }
        handler.BlockUntilCancelled = false;
        Check(cancelled && (await tools.ExecuteAsync(expired, pendingCall)).Status == ToolStatus.Denied &&
            !(await store.ListAsync()).Single().Completed, "expired completion proposal cannot change the target");
        int paused = 82, focusReads = 0, todoReads = 0, writes = 0;
        TodoListQuery.Register(tools, store, () => { todoReads++; return Epoch; });
        FocusStatusQuery.Register(tools, () => {
            focusReads++;
            return FocusStatusQuery.Read(Epoch, DateTime.MinValue, paused, false).ToLocalResult();
        });
        tools.RegisterWrite(ToolMetadata.CreateTodo, args => true,
            (id, args, begin) => { writes++; return Task.FromResult(AgentTools.Denied()); });

        foreach (var intent in new[] { ToolIntent.ListTodos, ToolIntent.GetFocusStatus })
        {
            bool listing = intent == ToolIntent.ListTodos;
            string name = listing ? "list_todos" : "get_focus_status";
            string other = listing ? "get_focus_status" : "list_todos";
            string question = listing ? "查看今日待办" : "查看专注状态";
            var operation = tools.BeginRequest(intent, true);
            var entry = operation.Catalog.Single();
            Check(operation.IntentText == question && entry.Name == name &&
                entry.Access == ToolAccess.ReadOnly && !entry.CanReturnResultToModel, "single local-only read in " + name);

            string valid = "{\"name\":\"" + name + "\",\"arguments\":{}}";
            handler.Output = valid;
            int calls = handler.Calls;
            var call = await model.ProposeToolAsync(data, operation, CancellationToken.None);
            string body = handler.Body;
            Check(calls + 1 == handler.Calls && body.Contains(name) && !body.Contains(other) &&
                !body.Contains(TodoTool.Name) && !body.Contains("PRIVATE") && !body.Contains("2026-01-10") &&
                json.Deserialize<ToolModelRequest>(body).messages[1].content == question,
                "proposal contains only the fixed protocol, intent and its own tool");
            Check(tools.ValidateProposal(operation, call) == null, "empty model proposal accepted");
            var result = await tools.ExecuteAsync(operation, call);
            Check(result.Status == ToolStatus.Success && result.Text.Contains(listing ? "PRIVATE_TODO_TITLE" : "82 秒") &&
                handler.Calls == calls + 1, "successful local result makes no second HTTP call");

            setTodo("PRIVATE_CHANGED", "2026-01-11");
            paused = 173;
            await model.ProposeToolAsync(data, tools.BeginRequest(intent, true), CancellationToken.None);
            Check(handler.Body == body, "local changes never alter the proposal");
            setTodo("PRIVATE_TODO_TITLE", "2026-01-10");
            paused = 82;

            int reads = todoReads + focusReads;
            foreach (var response in new[] {
                "{\"name\":\"" + other + "\",\"arguments\":{}}",
                "{\"name\":\"create_todo\",\"arguments\":{}}",
                "{\"name\":\"" + name + "\",\"arguments\":{\"date\":\"2026-01-11\"}}" })
            {
                handler.Output = response;
                var rejected = tools.BeginRequest(intent, true);
                var proposal = await model.ProposeToolAsync(data, rejected, CancellationToken.None);
                Check(tools.ValidateProposal(rejected, proposal) != null &&
                    (await tools.ExecuteAsync(rejected, call)).Status == ToolStatus.Denied &&
                    todoReads + focusReads == reads && writes == 0, "out-of-directory, write and parameter proposals stop before execution");
            }

            handler.BlockUntilCancelled = true;
            bool timedOut = false;
            var timeoutRequest = tools.BeginRequest(intent, true);
            using (var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(30)))
            {
                try { await model.ProposeToolAsync(data, timeoutRequest, deadline.Token); }
                catch (OperationCanceledException) { timedOut = true; }
            }
            handler.BlockUntilCancelled = false;
            Check(timedOut && (await tools.ExecuteAsync(timeoutRequest, call)).Status == ToolStatus.Denied &&
                todoReads + focusReads == reads, "timed-out proposal cannot execute");

            tools.SetEnabled(name, false);
            Check(tools.BeginRequest(intent, true).Catalog.Count == 0, "disabled new tool is omitted");
            tools.SetEnabled(name, true);
            calls = handler.Calls;
            Check((await tools.ExecuteAsync(tools.BeginRequest(intent), call)).Status == ToolStatus.Success &&
                handler.Calls == calls, "offline read uses the same executor without HTTP");
        }
    }

    public sealed class ToolModelRequest
    {
        public OutboundPolicy.Message[] messages { get; set; }
    }


    private static async Task StartFocusModel()
    {
        var tools = new AgentTools(() => "persona", () => 0);
        int starts = 0;
        TodayTaskQuery.Register(tools, () => new ToolResult(ToolStatus.Success, "today"));
        StartFocusTool.Register(tools, (minutes, stateVersion, begin) => {
            Check(minutes == 25 && stateVersion == 173, "handler uses the local approved snapshot");
            if (!begin()) return Task.FromResult(AgentTools.Denied());
            starts++;
            return Task.FromResult(new ToolResult(ToolStatus.Success, "started"));
        });
        Check(StartFocusTool.Matches(" 开始专注？ ") &&
            !new[] { "不要开始专注", "「开始专注」", "开始专注 25 分钟" }.Any(StartFocusTool.Matches), "explicit focus intent");
        var handler = new ModelProbe { Output = "{\"name\":\"start_focus\",\"arguments\":{}}" };
        var model = new PersonaModel(new HttpClient(handler));
        var data = new PersonalityData { Endpoint = "https://localhost:9999/v1/chat/completions", Model = "unit-test" };
        var operation = tools.BeginRequest(ToolIntent.StartFocus, true);
        var entry = operation.Catalog.Single();
        Check(entry.Name == StartFocusTool.Name && entry.Access == ToolAccess.Write && !entry.CanReturnResultToModel &&
            operation.IntentText == "开始专注", "single fixed focus proposal");
        var proposed = await model.ProposeToolAsync(data, operation, CancellationToken.None);
        Check(tools.ValidateProposal(operation, proposed) == null && !handler.Body.Contains("stateVersion") &&
            !handler.Body.Contains("minutes"), "model sees no local state version or minutes");
        var preview = StartFocusTool.Preview(25, 173);
        var approval = new ToolApproval(operation.RequestId);
        Check((await tools.ExecuteAsync(operation, preview)).Status == ToolStatus.Denied, "proposal cannot start a session");
        approval.Update(StartFocusTool.Preview(15, 173));
        var previousChoice = approval.Confirm();
        approval.Update(preview);
        Check((await tools.ExecuteAsync(operation, preview, previousChoice)).Status == ToolStatus.Denied, "editing duration revokes previous grant");
        var grant = approval.Confirm();
        Check((await tools.ExecuteAsync(operation, StartFocusTool.Preview(25, 174), grant)).Status == ToolStatus.Denied,
            "state version is bound to the approval");
        Check((await tools.ExecuteAsync(operation, preview, grant)).Status == ToolStatus.Success &&
            (await tools.ExecuteAsync(operation, preview, grant)).Status == ToolStatus.Denied &&
            starts == 1 && handler.Calls == 1, "one grant starts once and no result goes to the model");

        var invalid = StartFocusTool.Preview(20, 173);
        approval.Update(invalid);
        Check((await tools.ExecuteAsync(operation, invalid, approval.Confirm())).Status == ToolStatus.InvalidArguments &&
            tools.ValidateProposal(operation, preview).Status == ToolStatus.InvalidArguments &&
            tools.ValidateProposal(operation, TodayTaskQuery.LocalCall()).Status == ToolStatus.Denied && starts == 1,
            "reject unsupported approved durations, model parameters and a registered tool outside the directory");

        handler.BlockUntilCancelled = true;
        var expired = tools.BeginRequest(ToolIntent.StartFocus, true);
        bool cancelled = false;
        using (var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(30)))
        {
            try { await model.ProposeToolAsync(data, expired, timeout.Token); }
            catch (OperationCanceledException) { cancelled = true; }
        }
        var expiredApproval = new ToolApproval(expired.RequestId);
        expiredApproval.Update(preview);
        Check(cancelled && (await tools.ExecuteAsync(expired, preview, expiredApproval.Confirm())).Status == ToolStatus.Denied &&
            starts == 1, "timed-out focus proposal cannot start a session");
    }

    private static async Task UpdateTodoModel(string root)
    {
        var tools = new AgentTools(() => "persona", () => 0);
        var store = new TodoStore(root);
        UpdateTodoTool.Register(tools, store);
        CompleteTodoTool.Register(tools, store);
        Check(UpdateTodoTool.Matches(" 修改待办标题？ ") &&
            !new[] { "不要修改待办标题", "「修改待办标题」", "修改待办标题并完成待办" }.Any(UpdateTodoTool.Matches),
            "explicit rename intent");
        var target = new TodoItem { RequestId = Guid.NewGuid(), Title = "PRIVATE_CURRENT", Date = "2026-12-04",
            TitleRevision = 19, CreatedTitle = "PRIVATE_CREATION" };
        var json = new JavaScriptSerializer();
        File.WriteAllText(Path.Combine(root, "todos.json"), json.Serialize(new[] { target }));
        var handler = new ModelProbe { Output = "{\"name\":\"update_todo\",\"arguments\":{}}" };
        var model = new PersonaModel(new HttpClient(handler));
        var data = new PersonalityData { Endpoint = "https://localhost:9999/v1/chat/completions", Model = "unit-test" };
        var request = tools.BeginRequest(ToolIntent.UpdateTodo, true);
        var entry = request.Catalog.Single();
        Check(entry.Name == UpdateTodoTool.Name && entry.Access == ToolAccess.Write && !entry.CanReturnResultToModel &&
            request.IntentText == "修改待办标题", "directory contains only update_todo");
        var proposal = await model.ProposeToolAsync(data, request, CancellationToken.None);
        Check(tools.ValidateProposal(request, proposal) == null && !handler.Body.Contains("PRIVATE") &&
            !handler.Body.Contains("titleRevision") && !handler.Body.Contains(target.RequestId.ToString("D")) &&
            !handler.Body.Contains(target.Date) && !handler.Body.Contains(CompleteTodoTool.Name),
            "no local snapshots in model request");
        var preview = UpdateTodoTool.Preview(target, "PRIVATE_NEW");
        var approval = new ToolApproval(request.RequestId);
        approval.Update(preview);
        Check((await tools.ExecuteAsync(request, preview)).Status == ToolStatus.Denied &&
            (await tools.ExecuteAsync(request, preview, approval.Confirm())).Status == ToolStatus.Success &&
            handler.Calls == 1, "one proposal followed by local confirmation with no second request");
        Check(tools.ValidateProposal(request, preview).Status == ToolStatus.InvalidArguments &&
            tools.ValidateProposal(request, CompleteTodoTool.Preview(target)).Status == ToolStatus.Denied,
            "reject model-supplied params and tool outside rename directory");

        var expired = tools.BeginRequest(ToolIntent.UpdateTodo, true);
        handler.BlockUntilCancelled = true;
        bool cancelled = false;
        using (var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(30)))
        {
            try { await model.ProposeToolAsync(data, expired, timeout.Token); }
            catch (OperationCanceledException) { cancelled = true; }
        }
        var expiredPreview = UpdateTodoTool.Preview((await store.ListAsync()).Single(), "超时不保存");
        var expiredApproval = new ToolApproval(expired.RequestId);
        expiredApproval.Update(expiredPreview);
        Check(cancelled && (await tools.ExecuteAsync(expired, expiredPreview, expiredApproval.Confirm())).Status == ToolStatus.Denied &&
            (await store.ListAsync()).Single().Title == "PRIVATE_NEW", "timed-out rename proposal cannot write");
    }

    private static async Task MemoryGovernance(string root)
    {
        var dir = Path.Combine(root, "m5-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new PersonalityStore(dir);
            var profileA = store.SaveProfile(new PetPersona { Name = "PersonaA", Prompt = "PromptA" }, null);
            var profileB = store.SaveProfile(new PetPersona { Name = "PersonaB", Prompt = "PromptB" }, null);
            store.Data.Endpoint = "https://localhost:9999/v1/chat/completions";
            store.Data.Model = "unit-test";
            store.MemoryFor(profileA.Id).AddNote("M5_NOTE_A");
            store.MemoryFor(profileA.Id).AddTurn("user", "M5_TURN_A", Epoch);
            store.MemoryFor(profileB.Id).AddNote("M5_NOTE_B");
            store.MemoryFor(profileB.Id).AddTurn("user", "M5_TURN_B", Epoch);
            store.Save();

            var handler = new ModelProbe { Output = "{\"reply\":\"ok\",\"emotion\":\"calm\",\"action\":\"none\",\"initiate\":false}" };
            var model = new PersonaModel(new HttpClient(handler));

            // M5-01 & M5-03: cross-persona isolation & AllowChatNotes toggle
            store.Data.Active = profileA.Id;
            store.AllowChatNotes = true;
            await model.ReplyAsync(store, null, false, CancellationToken.None);
            Check(handler.Body.Contains("M5_NOTE_A") && handler.Body.Contains("M5_TURN_A") &&
                !handler.Body.Contains("M5_NOTE_B") && !handler.Body.Contains("M5_TURN_B"),
                "M5-01: Persona A chat outbound must isolate Persona B");

            store.AllowChatNotes = false;
            await model.ReplyAsync(store, null, false, CancellationToken.None);
            Check(!handler.Body.Contains("M5_NOTE_A") && handler.Body.Contains("M5_TURN_A"),
                "M5-03: revoking AllowChatNotes stops sending notes");

            store.Data.Active = profileB.Id;
            store.AllowChatNotes = true;
            await model.ReplyAsync(store, null, false, CancellationToken.None);
            Check(handler.Body.Contains("M5_NOTE_B") && handler.Body.Contains("M5_TURN_B") &&
                !handler.Body.Contains("M5_NOTE_A") && !handler.Body.Contains("M5_TURN_A"),
                "M5-01: Persona B chat outbound must isolate Persona A");

            // M5-02: deleted note never reappears after reload
            store.MemoryFor(profileA.Id).Notes.Remove("M5_NOTE_A");
            store.Save();
            var reloaded = new PersonalityStore(dir);
            Check(!reloaded.MemoryFor(profileA.Id).Notes.Contains("M5_NOTE_A"),
                "M5-02: deleted note stays absent after store reload");

            // M5-06: deleting custom persona removes Data.Memory[id] across restarts
            Check(reloaded.Delete(profileB.Id), "delete custom persona B");
            reloaded.Save();
            var afterDelete = new PersonalityStore(dir);
            Check(!afterDelete.Data.Memory.ContainsKey(profileB.Id),
                "M5-06: deleted persona memory does not survive reload");
        }
        finally
        {
            foreach (var file in Directory.GetFiles(dir)) File.Delete(file);
            Directory.Delete(dir);
        }
    }

    private sealed class ModelProbe : HttpMessageHandler
    {
        public string Output, Body;
        public bool BlockUntilCancelled;
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            if (BlockUntilCancelled) await Task.Delay(Timeout.Infinite, cancellationToken);
            Body = await request.Content.ReadAsStringAsync();
            string body = new JavaScriptSerializer().Serialize(new { choices = new[] { new { message = new { content = Output } } } });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        }
    }
}

internal static partial class OutboundPolicy
{
    internal static Action ChangeBeforeTestSend;
    static partial void BeforeDispatch(OutboundUse use)
    {
        var change = ChangeBeforeTestSend;
        ChangeBeforeTestSend = null;
        if (change != null) change();
    }
}
