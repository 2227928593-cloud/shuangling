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
            Store(root);
            Policy();
            Emotion();
            Model().GetAwaiter().GetResult();
            Console.WriteLine("PASS: persona CRUD, JSON and isolation; policy guards and triggers; mood expiry; HTTP request and structured model responses");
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

    private static void Emotion()
    {
        var mood = new PetEmotion();
        mood.Set("害羞", Epoch);
        Check(mood.At(Epoch.AddSeconds(20)) == "shy" && mood.At(Epoch.AddSeconds(40)) == "calm", "mood persists and resets");
        mood.Set("unknown", Epoch);
        Check(mood.At(Epoch) == "calm", "unsupported mood fallback");
    }

    private static async Task Model()
    {
        var handler = new ModelProbe();
        var model = new PersonaModel(new HttpClient(handler));
        var data = new PersonalityData { Endpoint = "http://localhost:9999/v1/chat/completions", Model = "unit-test" };
        var persona = new PetPersona { Name = "A", Prompt = "be gentle" };
        var memory = new PersonaMemory();
        memory.AddNote("pinned context");
        memory.AddTurn("user", "hello", Epoch);
        var context = new InteractionContext { App = "Coding", Mood = "calm", Hour = 10 };
        handler.Output = "{\"text\":\"Hi\",\"emotion\":\"happy\",\"action\":\"launch\",\"initiate\":true}";
        var reply = await model.ReplyAsync(data, persona, memory, context, "timer-1", true, CancellationToken.None);
        Check(reply.Text == "Hi" && reply.Emotion == "happy" && reply.Action == "" && reply.Initiate, "structured reply allowlist");
        Check(handler.Body.Contains("pinned context") && handler.Body.Contains("be gentle") && handler.Body.Contains("hello"), "minimal request context");
        handler.Output = "{\"initiate\":false}";
        Check(!(await model.ReplyAsync(data, persona, memory, context, "timer-1", true, CancellationToken.None)).Initiate, "model can abstain");
        handler.Output = "{\"name\":\"Little Dragon\",\"description\":\"warm\",\"prompt\":\"a full prompt\",\"initiative\":71,\"closeness\":28,\"humor\":55}";
        Check((await model.GenerateAsync(data, "friendly dragon", CancellationToken.None)).Initiative == 71, "profile generation");
        foreach (string url in new[] { "http://example.com/v1/chat/completions", "https://user:pass@example.com/v1/chat/completions" })
        {
            bool rejected = false;
            try { PersonaModel.Endpoint(url); } catch (ArgumentException) { rejected = true; }
            Check(rejected, "unsafe endpoint accepted");
        }
        handler.Output = "garbage";
        bool invalid = false;
        try { await model.ReplyAsync(data, persona, memory, context, null, false, CancellationToken.None); }
        catch (FormatException) { invalid = true; }
        Check(invalid, "malformed output accepted");
    }

    private sealed class ModelProbe : HttpMessageHandler
    {
        public string Output, Body;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content.ReadAsStringAsync();
            string body = new JavaScriptSerializer().Serialize(new { choices = new[] { new { message = new { content = Output } } } });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        }
    }
}
