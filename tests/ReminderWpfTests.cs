using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

internal static class ReminderWpfProbe
{
    public static int Model, Gate, Http, Tool, Presentations;
    public static bool ThrowOnPresentation, ControlActivity;
    public static int[] Counts() { return new[] { Model, Gate, Http, Tool }; }
}

internal static partial class OutboundPolicy
{
    static partial void BeforeDispatch(OutboundUse use) { Interlocked.Increment(ref ReminderWpfProbe.Gate); }
}

public sealed class ReminderVoiceProbe
{
    public int Rate { get; set; }
    public string Words { get; private set; }
    public int Started, Canceled;

    public int Speak(string words, int flags)
    {
        if (words.Length == 0) Canceled++;
        else { Started++; Words = words; }
        return 1;
    }
}

internal sealed partial class ShuanglingDesktop
{
    private sealed class TestClock
    {
        private readonly object gate = new object();
        private ReminderTime sample;
        public TestClock(DateTime start) { sample = new ReminderTime(start, start.Ticks, start.Ticks, 0); }
        public ReminderTime Read() { lock (gate) return sample; }
        public void Set(DateTime utc, int sleepingSeconds = 0)
        {
            lock (gate)
            {
                long elapsed = (utc - sample.Utc).Ticks;
                sample = new ReminderTime(utc, sample.Interrupt + elapsed,
                    sample.Awake + elapsed - TimeSpan.FromSeconds(sleepingSeconds).Ticks, 0);
            }
        }
    }

    private enum WriteFault { None, NonFixed, Unwritable, Flush, Replace, Uncertain }

    private sealed class TestFiles : ReminderFiles
    {
        public WriteFault Fault;
        public int Stages, Flushes, Publishes, Checks;
        public readonly ManualResetEventSlim Entered = new ManualResetEventSlim(), Release = new ManualResetEventSlim();
        public readonly ManualResetEventSlim HeldWritePublished = new ManualResetEventSlim();
        public bool HoldFlush;
        public TestFiles(string directory) : base(directory) { }

        public override IDisposable OpenDirectory()
        {
            Checks++;
            if (Fault == WriteFault.NonFixed) throw new IOException("Non-fixed fixture volume.");
            return base.OpenDirectory();
        }
        public override FileStream CreateStage()
        {
            Stages++;
            if (Fault == WriteFault.Unwritable) throw new UnauthorizedAccessException();
            return base.CreateStage();
        }
        public override void Flush(FileStream stream)
        {
            Flushes++;
            if (HoldFlush)
            {
                Entered.Set();
                AssertReminder(Release.Wait(5000), "Timed out holding the fixture write.");
            }
            if (Fault == WriteFault.Flush) throw new IOException("Fixture flush error.");
            base.Flush(stream);
        }
        public override void Publish(bool replace)
        {
            Publishes++;
            if (Fault == WriteFault.Replace && replace) throw new IOException("Fixture replace error.");
            base.Publish(replace);
            if (HoldFlush) HeldWritePublished.Set();
            if (Fault == WriteFault.Uncertain) throw new IOException("Fixture publication result was lost.");
        }
    }

    private sealed class ReminderModelProbe : HttpMessageHandler
    {
        public string LastBody;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Interlocked.Increment(ref ReminderWpfProbe.Http);
            LastBody = request.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            var json = new JavaScriptSerializer();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(json.Serialize(new { choices = new[] {
                    new { message = new { content = "{\"name\":\"start_focus\",\"arguments\":{}}" } }
                } }))
            });
        }
    }

    private sealed class Fixture
    {
        public readonly ShuanglingDesktop Pet;
        public readonly TestClock Clock;
        public TestFiles Files;
        public readonly ReminderVoiceProbe Voice = new ReminderVoiceProbe();
        public readonly Button Start, Pause, End;
        public readonly string LedgerPath, Directory;

        public Fixture(ShuanglingDesktop pet)
        {
            Pet = pet;
            Directory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            LedgerPath = Path.Combine(Directory, "reminder-delivery.json");
            Clock = new TestClock(DateTime.UtcNow.Date.AddHours(1));
            pet.timer.Stop();
            pet.companion.Holiday = false;
            pet.companion.City = null;
            pet.companion.Voice = false;
            pet.companion.Quiet = false;
            pet.identities.Data.Proactive = false;
            pet.voice = Voice;
            pet.reminderClock = Clock.Read;
            pet.lastReminderPowerSample = Clock.Read();
            pet.OpenCompanion(0);
            var page = (StackPanel)((ScrollViewer)((TabItem)pet.companionTabs.Items[0]).Content).Content;
            var buttons = (WrapPanel)page.Children[1];
            Start = (Button)buttons.Children[0];
            Pause = (Button)buttons.Children[2];
            End = (Button)buttons.Children[3];
            Pump();
        }

        public void Reset()
        {
            Click(End);
            if (Pet.speechWindow != null) Pet.speechWindow.Hide();
            Pet.companion.Voice = false;
            Pet.companion.Quiet = false;
            Pet.identities.Data.Proactive = false;
            Pet.identities.Data.Quiet = false;
            Pet.identities.Data.Events = false;
            Pet.identities.Data.LastProactive = 0;
            Pet.focusDiarySaveFailed = false;
            Pet.SetReminderStorageStatus(true);
            Pet.focusClockConflict = false;
            ReminderWpfProbe.ThrowOnPresentation = false;
            if (File.Exists(LedgerPath)) File.Delete(LedgerPath);
            SetFiles();
        }

        public void SetFiles()
        {
            Files = new TestFiles(Directory);
            Pet.reminderLedger = new ReminderLedger(Files);
        }

        public void Tick()
        {
            Pet.nextCompanionTick = 0;
            Pet.CompanionTick(Pet.clock.ElapsedMilliseconds);
        }

        public void NewRound()
        {
            Click(Start);
            Pet.Play(Idle);
        }

        public void Due()
        {
            Clock.Set(Pet.focusUntil);
            Tick();
        }

        public Dictionary<string, object>[] Records()
        {
            if (!File.Exists(LedgerPath)) return new Dictionary<string, object>[0];
            var doc = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(File.ReadAllText(LedgerPath));
            AssertReminder(doc.Count == 2 && (int)doc["schemaVersion"] == 1, "Wrong file-level schema.");
            return ((object[])doc["records"]).Cast<Dictionary<string, object>>().ToArray();
        }

        public string Bubble()
        {
            return Pet.speechWindow != null && Pet.speechWindow.IsVisible ? Pet.speechText.Text : null;
        }

        public void Power(int action)
        {
            bool handled = false;
            Pet.KeepDesktopFocus(Pet.handle, PowerBroadcast, new IntPtr(action), IntPtr.Zero, ref handled);
        }

        public void WaitForNotice(string text)
        {
            WaitFor(() => Bubble() != null && Bubble().StartsWith(text, StringComparison.Ordinal), true, "Missing WPF bubble " + text);
        }
    }

    public static void RunReminderWpf(string name)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var pet = new ShuanglingDesktop();
        pet.Show();
        var fixture = new Fixture(pet);
        try
        {
            switch (name)
            {
                case "basic": VerifyBasic(fixture); break;
                case "cancel": VerifyCancellation(fixture); break;
                case "storage": VerifyStorage(fixture); break;
                case "power": VerifyPower(fixture); break;
                case "policy": VerifyPolicy(fixture); break;
                case "local": VerifyLocalOnly(fixture); break;
                default: throw new InvalidOperationException("Unknown reminder WPF case " + name);
            }
        }
        finally
        {
            if (pet.voice == fixture.Voice) pet.voice = null;
            pet.Close();
            app.Shutdown();
        }
    }

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    }

    private static void Pump() { Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(delegate { })); }

    private static void WaitFor(Func<bool> condition, bool pump, string description)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.ElapsedMilliseconds > 5000) throw new InvalidOperationException(description);
            Thread.Sleep(5);
            if (pump) Pump();
        }
    }

    private static void DrainReminder()
    {
        for (int i = 0; i < 12; i++) { Thread.Sleep(5); Pump(); }
    }

    private static void AssertReminder(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
    }

    private static void CheckRecord(Dictionary<string, object> record, Guid session, string phase, DateTime due)
    {
        AssertReminder(record.Count == 4 && Guid.Parse((string)record["sessionId"]) == session &&
            (string)record["phase"] == phase && (string)record["dueUtc"] == (string)record["deliveredAtUtc"],
            "Record fields or committed key are incorrect.");
        string stamp = (string)record["dueUtc"];
        DateTime actual;
        bool parsed = DateTime.TryParseExact(stamp, new[] { "yyyyMMdd'T'HHmm'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'" },
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal |
            System.Globalization.DateTimeStyles.AdjustToUniversal, out actual);
        AssertReminder(parsed && actual == due && actual.Kind == DateTimeKind.Utc, "Incorrect stored UTC deadline.");
    }

    private static void VerifyBasic(Fixture f)
    {
        f.Reset();
        int original = f.Pet.companion.Memories.Count;
        f.NewRound();
        Guid session = f.Pet.focusSessionId;
        DateTime due = f.Pet.focusUntil;
        f.Clock.Set(due.AddMilliseconds(-1));
        f.Tick();
        Pump();
        AssertReminder(f.Bubble() == null && f.Records().Length == 0, "Focus displayed before due.");
        f.Due();
        WaitFor(() => File.Exists(f.LedgerPath), false, "No focus commit before the WPF callback.");
        AssertReminder(f.Bubble() == null && f.Records().Length == 1, "Focus displayed before commit.");
        CheckRecord(f.Records().Single(), session, "focus", due);
        f.WaitForNotice("专注完成，休息五分钟。");
        AssertReminder(f.Pet.breakTime && f.Pet.focusUntil == due.AddMinutes(5) &&
            f.Pet.companion.Memories.Count == original + 1, "Focus did not retain the existing diary and break transition.");
        f.Tick();
        AssertReminder(f.Records().Length == 1 && f.Pet.companion.Memories.Count == original + 1, "Repeated focus tick duplicated output.");
        DateTime breakDue = f.Pet.focusUntil;
        f.Due();
        f.WaitForNotice("休息结束。");
        CheckRecord(f.Records()[1], session, "break", breakDue);
        AssertReminder(f.Records().Length == 2 && f.Pet.focusUntil == DateTime.MinValue, "Break did not finish once.");
        Console.WriteLine("PASS RB-084 WPF learning UI, both phases, durable-before-display and schema.");
    }

    private static void VerifyCancellation(Fixture f)
    {
        foreach (bool rest in new[] { false, true })
        {
            f.Reset();
            f.NewRound();
            if (rest)
            {
                f.Due();
                f.WaitForNotice("专注完成，休息五分钟。");
                f.Pet.speechWindow.Hide();
            }
            Guid session = f.Pet.focusSessionId;
            DateTime old = f.Pet.focusUntil;
            f.Clock.Set(old.AddSeconds(-5));
            Click(f.Pause);
            f.Clock.Set(old.AddSeconds(5));
            f.Tick();
            AssertReminder(f.Bubble() == null && f.Pet.focusUntil == DateTime.MinValue && f.Pet.pausedSeconds == 5,
                "The paused timer did not freeze across the old deadline.");
            Click(f.Pause);
            AssertReminder(f.Pet.focusUntil == old.AddSeconds(10) && f.Pet.focusSessionId == session, "Continue changed key or used the old deadline.");
            f.Clock.Set(f.Pet.focusUntil);
            var effective = f.Pet.focusUntil;
            Click(f.Pause);
            AssertReminder(f.Pet.focusUntil == effective && f.Pet.pausedSeconds == 0, "Zero-second pause created a new deadline.");
            f.Tick();
            f.WaitForNotice(rest ? "休息结束。" : "专注完成，休息五分钟。");
            CheckRecord(f.Records().Last(), session, rest ? "break" : "focus", effective);
        }
        foreach (string action in new[] { "end", "pause", "start" })
        foreach (bool afterCommit in new[] { false, true })
        {
            f.Reset();
            f.NewRound();
            f.Pet.companion.Voice = true;
            int before = f.Voice.Started;
            if (afterCommit)
            {
                f.Due();
                WaitFor(() => File.Exists(f.LedgerPath), false, "Expected durable mark before cancellation.");
            }
            else f.Clock.Set(f.Pet.focusUntil.AddMilliseconds(-1));
            if (action == "end") Click(f.End);
            else if (action == "pause") Click(f.Pause);
            else f.NewRound();
            byte[] committed = afterCommit ? File.ReadAllBytes(f.LedgerPath) : null;
            if (!afterCommit) { f.Clock.Set(f.Clock.Read().Utc.AddMilliseconds(1)); f.Tick(); }
            DrainReminder();
            AssertReminder(f.Bubble() == null && f.Voice.Started == before &&
                (afterCommit ? committed.SequenceEqual(File.ReadAllBytes(f.LedgerPath)) : !File.Exists(f.LedgerPath)),
                "Cancellation did not suppress the old callback: " + action);
            f.NewRound();
            f.Due();
            f.WaitForNotice("专注完成，休息五分钟。");
        }
        f.Reset();
        f.NewRound();
        int attempts = ReminderWpfProbe.Presentations;
        ReminderWpfProbe.ThrowOnPresentation = true;
        f.Due();
        WaitFor(() => ReminderWpfProbe.Presentations == attempts + 1, true, "Presentation exception fixture was not reached.");
        f.Tick();
        f.Power(ResumeAutomatic);
        f.Tick();
        DrainReminder();
        AssertReminder(f.Records().Length == 1 && f.Bubble() == null && ReminderWpfProbe.Presentations == attempts + 1,
            "A failing presentation retried or discarded its mark.");
        Console.WriteLine("PASS RB-085/086/087 WPF pause and continue, cancellation races and throw-without-retry.");
    }

    private static void VerifyStorage(Fixture f)
    {
        foreach (string bad in new[] { "", "{", "{\"schemaVersion\":2,\"records\":[]}", "unreadable" })
        {
            f.Reset();
            string content = bad == "unreadable" ? "{\"schemaVersion\":1,\"records\":[]}" : bad;
            File.WriteAllText(f.LedgerPath, content);
            FileStream held = bad == "unreadable" ? File.Open(f.LedgerPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null;
            try { CheckStorageSuppression(f, "bad ledger " + bad, 0, 0, 0); }
            finally { if (held != null) held.Dispose(); }
            AssertReminder(File.ReadAllText(f.LedgerPath) == content, "Invalid ledger was overwritten.");
        }
        foreach (WriteFault fault in new[] { WriteFault.Unwritable, WriteFault.NonFixed, WriteFault.Flush, WriteFault.Replace, WriteFault.Uncertain })
        {
            f.Reset();
            File.WriteAllText(f.LedgerPath, "{\"schemaVersion\":1,\"records\":[]}");
            f.Files.Fault = fault;
            int stage = fault == WriteFault.NonFixed ? 0 : 1;
            int flush = fault == WriteFault.NonFixed || fault == WriteFault.Unwritable ? 0 : 1;
            int publish = fault == WriteFault.Replace || fault == WriteFault.Uncertain ? 1 : 0;
            CheckStorageSuppression(f, fault.ToString(), stage, flush, publish);
            AssertReminder(f.Records().Length == (fault == WriteFault.Uncertain ? 1 : 0), "Incorrect persisted result for " + fault);
        }
        f.Reset();
        var json = new JavaScriptSerializer();
        f.NewRound();
        string stamp = f.Clock.Read().Utc.ToString("yyyyMMdd'T'HHmm'Z'");
        File.WriteAllText(f.LedgerPath, json.Serialize(new { schemaVersion = 1,
            records = Enumerable.Range(0, 256).Select(_ => new {
                sessionId = Guid.NewGuid().ToString("N"), phase = "break", dueUtc = stamp, deliveredAtUtc = stamp
            }).ToArray()
        }));
        byte[] full = File.ReadAllBytes(f.LedgerPath);
        CheckStorageSuppression(f, "full", 0, 0, 0);
        AssertReminder(full.SequenceEqual(File.ReadAllBytes(f.LedgerPath)), "Capacity failure evicted an unexpired mark.");
        f.Reset();
        f.Files.Fault = WriteFault.Unwritable;
        string blockedDiary = f.Pet.companionFile + ".pending";
        System.IO.Directory.CreateDirectory(blockedDiary);
        try
        {
            CheckStorageSuppression(f, "ledger and focus diary storage", 1, 0, 0);
            AssertReminder(f.Pet.reminderStorageStatus.Text.Contains("专注完成记录暂时无法保存") &&
                f.Pet.companionEffect.Text != "保存失败", "An expiry storage failure used the desktop effect.");
        }
        finally { System.IO.Directory.Delete(blockedDiary); }
        Console.WriteLine("PASS RB-088 WPF isolated bad files and all commit failures suppressed bubble, speech and retry.");
    }

    private static void CheckStorageSuppression(Fixture f, string label, int stages, int flushes, int publishes)
    {
        var counts = ReminderWpfProbe.Counts();
        int speech = f.Voice.Started, presentations = ReminderWpfProbe.Presentations;
        f.NewRound();
        f.Pet.companion.Voice = true;
        f.Due();
        WaitFor(() => f.Pet.reminderSaveFailed && f.Pet.reminderStorageStatus.Visibility == Visibility.Visible,
            true, "Missing static failure state: " + label);
        f.Tick();
        DrainReminder();
        AssertReminder(f.Pet.breakTime && f.Bubble() == null && f.Voice.Started == speech &&
            ReminderWpfProbe.Presentations == presentations && f.Files.Checks == 1 &&
            f.Files.Stages == stages && f.Files.Flushes == flushes && f.Files.Publishes == publishes &&
            ReminderWpfProbe.Counts().SequenceEqual(counts) && !File.Exists(f.LedgerPath + ".pending"),
            "A failing commit escaped isolation or retried: " + label);
    }

    private static void VerifyPower(Fixture f)
    {
        foreach (bool rest in new[] { false, true })
        foreach (int resumeDelay in new[] { -1, 0, 1 })
        foreach (bool preNotificationTick in new[] { false, true })
        {
            f.Reset();
            f.NewRound();
            if (rest)
            {
                f.Due();
                f.WaitForNotice("专注完成，休息五分钟。");
                f.Pet.speechWindow.Hide();
            }
            DateTime due = f.Pet.focusUntil;
            int marks = f.Records().Length, reminders = ReminderWpfProbe.Presentations;
            int diaries = f.Pet.companion.Memories.Count;
            f.Clock.Set(due.AddSeconds(-10));
            f.Tick();
            if (!preNotificationTick) f.Power(SuspendEvent);
            f.Clock.Set(due.AddMilliseconds(resumeDelay), preNotificationTick ? 4 : 2);
            f.Tick();
            AssertReminder(f.Pet.focusUntil == due && f.Records().Length == marks && f.Bubble() == null,
                "A pre-notification tick advanced a phase across suspend.");
            f.Power(ResumeAutomatic);
            f.Power(ResumeSuspend);
            if (resumeDelay < 0)
            {
                AssertReminder(f.Pet.focusUntil == due, "Early recovery lost the future deadline.");
                f.Due();
                f.WaitForNotice(rest ? "休息结束。" : "专注完成，休息五分钟。");
                AssertReminder(f.Records().Length == marks + 1 && ReminderWpfProbe.Presentations == reminders + 1,
                    "A future phase did not display exactly once after recovery.");
            }
            else
            {
                f.Tick();
                DrainReminder();
                AssertReminder(f.Pet.focusUntil == DateTime.MinValue && !f.Pet.breakTime && f.Bubble() == null &&
                    f.Records().Length == marks && f.Pet.companion.Memories.Count == diaries + (rest ? 0 : 1),
                    "A recovery-expired phase did not go idle with the correct diary state.");
            }
        }
        foreach (bool rest in new[] { false, true })
        foreach (bool suspend in new[] { false, true })
        {
            f.Reset();
            f.NewRound();
            if (rest)
            {
                f.Due();
                f.WaitForNotice("专注完成，休息五分钟。");
                f.Pet.speechWindow.Hide();
            }
            f.Pet.companion.Voice = true;
            int marks = f.Records().Length, voices = f.Voice.Started, notices = ReminderWpfProbe.Presentations;
            f.Files.HoldFlush = true;
            DateTime due = f.Pet.focusUntil;
            f.Due();
            try
            {
                AssertReminder(f.Files.Entered.Wait(5000), "Write did not start inside the window.");
                if (suspend) f.Power(SuspendEvent);
                f.Clock.Set(due.AddSeconds(2), suspend ? 1 : 0);
                if (suspend) f.Power(ResumeAutomatic);
            }
            finally { f.Files.Release.Set(); }
            AssertReminder(f.Files.HeldWritePublished.Wait(5000) && f.Records().Length == marks + 1,
                "Cross-boundary write did not publish a mark.");
            DrainReminder();
            AssertReminder(f.Bubble() == null && ReminderWpfProbe.Presentations == notices && f.Voice.Started == voices,
                "Slow write or suspend was followed by a stale presentation.");
        }
        foreach (bool rest in new[] { false, true })
        {
            f.Reset();
            f.NewRound();
            if (rest)
            {
                f.Due();
                f.WaitForNotice("专注完成，休息五分钟。");
                f.Pet.speechWindow.Hide();
            }
            f.Pet.companion.Voice = true;
            int started = f.Voice.Started, stopped = f.Voice.Canceled;
            f.Due();
            f.WaitForNotice(rest ? "休息结束。" : "专注完成，休息五分钟。");
            AssertReminder(f.Voice.Started == started + 1 && f.Pet.reminderVoice, "Reminder speech fixture did not start.");
            f.Power(SuspendEvent);
            AssertReminder(f.Bubble() == null && f.Voice.Canceled == stopped + 1, "Suspend did not clear bubble and stop speech.");
            f.Power(ResumeAutomatic);
        }
        Console.WriteLine("PASS RB-090/091 slow writes, both power phases at before/equal/after, delayed notification and speech stop.");
    }

    private static void VerifyPolicy(Fixture f)
    {
        foreach (string scenario in new[] { "allowed", "proactive", "events", "timer", "smart",
            "conversation-dnd", "companion-dnd", "pending", "cooldown", "voice-off" })
        {
            f.Reset();
            var settings = f.Pet.identities.Data;
            var memory = f.Pet.identities.MemoryFor(settings.Active);
            settings.Proactive = scenario != "proactive";
            settings.Events = scenario != "events";
            settings.Timer = scenario != "timer";
            settings.Smart = scenario != "smart";
            settings.Quiet = scenario == "conversation-dnd";
            f.Pet.companion.Quiet = scenario == "companion-dnd";
            f.Pet.companion.Voice = scenario != "voice-off";
            memory.AwaitingReply = scenario == "pending";
            ReminderWpfProbe.ControlActivity = true;
            f.Pet.proactivePolicy.Reset(f.Clock.Read().Utc.AddHours(-1), settings, f.Pet.identities.Active, new Random(1));
            f.NewRound();
            if (scenario == "cooldown") settings.LastProactive = f.Pet.focusUntil.Ticks;
            int voice = f.Voice.Started, notices = ReminderWpfProbe.Presentations;
            f.Due();
            f.WaitForNotice("专注完成，休息五分钟。");
            bool encouragement = new[] { "allowed", "timer", "smart", "voice-off" }.Contains(scenario);
            bool audible = scenario != "voice-off" && scenario != "companion-dnd";
            AssertReminder(f.Bubble().Contains("\n") == encouragement && f.Voice.Started == voice + (audible ? 1 : 0) &&
                (!audible || f.Voice.Words == f.Bubble()), "Wrong timer/encouragement/speech separation for " + scenario);
            settings.Proactive = settings.Events = true;
            settings.Quiet = f.Pet.companion.Quiet = memory.AwaitingReply = false;
            settings.LastProactive = 0;
            f.Clock.Set(f.Clock.Read().Utc.AddSeconds(3));
            f.Tick();
            DrainReminder();
            AssertReminder(ReminderWpfProbe.Presentations == notices + 1, "Clearing suppression replayed a reminder: " + scenario);
        }
        f.Reset();
        f.NewRound();
        f.Pet.identities.Data.Events = true;
        f.Pet.proactivePolicy.Reset(f.Clock.Read().Utc.AddHours(-1), f.Pet.identities.Data, f.Pet.identities.Active, new Random(1));
        f.Files.HoldFlush = true;
        f.Due();
        try
        {
            AssertReminder(f.Files.Entered.Wait(5000), "Suppression fixture did not reach the window.");
            f.Pet.identities.Data.Proactive = true;
            f.Clock.Set(f.Clock.Read().Utc.AddSeconds(1));
        }
        finally { f.Files.Release.Set(); }
        f.WaitForNotice("专注完成，休息五分钟。");
        AssertReminder(f.Bubble().Contains("\n"), "Suppression cleared before presentation inside the window was ignored.");
        File.WriteAllText(Path.Combine(f.Directory, "expected-cooldown.txt"),
            f.Pet.identities.Data.LastProactive.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Console.WriteLine("PASS RB-094 WPF switches, DND, pending reply, cooldown and no replay; voice entry verified, voice-unverified for actual audio.");
    }

    private static void VerifyLocalOnly(Fixture f)
    {
        f.Reset();
        var model = new ReminderModelProbe();
        typeof(ShuanglingDesktop).GetField("personaModel", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(f.Pet, new PersonaModel(new HttpClient(model)));
        var settings = f.Pet.identities.Data;
        settings.Endpoint = "https://reminder.invalid/v1/chat/completions";
        settings.Model = "synthetic-local-only";
        var memory = f.Pet.identities.MemoryFor(settings.Active);
        int turns = memory.Turns.Count;
        f.NewRound();
        VerifyTwoLocalExpiries(f, ReminderWpfProbe.Counts(), "learning");
        AssertReminder(memory.Turns.Count == turns && model.LastBody == null, "Learning reminder leaked to model or chat history.");

        f.Reset();
        f.Pet.OpenPersonality();
        var shell = (DockPanel)f.Pet.personalityWindow.Content;
        var tabs = (TabControl)shell.Children[1];
        tabs.SelectedIndex = 1;
        f.Pet.personalityWindow.UpdateLayout();
        var chat = (DockPanel)((TabItem)tabs.Items[1]).Content;
        var conversation = (StackPanel)((ScrollViewer)chat.Children[1]).Content;
        var memorySection = conversation.Children.OfType<Expander>().Single(e => (string)e.Header == "本地记忆与专注偏好");
        memorySection.IsExpanded = true;
        var controls = ((StackPanel)memorySection.Content).Children.OfType<WrapPanel>()
            .Single(p => p.Children.OfType<Button>().Any(b => (string)b.Content == "删除偏好"));
        VerifyFocusPreference(f, controls, settings.Active);
        conversation.Children.OfType<TextBox>().Single(t =>
            System.Windows.Automation.AutomationProperties.GetName(t) == "输入消息或指令").Text = "开始专注";
        Click(conversation.Children.OfType<WrapPanel>().SelectMany(p => p.Children.OfType<Button>())
            .Single(b => (string)b.Content == "发送"));
        Window preview = null;
        WaitFor(() => (preview = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.Title == "确认开始专注")) != null,
            true, "A valid synthetic model proposal did not open the WPF confirmation.");
        AssertReminder(ReminderWpfProbe.Counts().SequenceEqual(new[] { 1, 1, 1, 0 }) &&
            model.LastBody.Contains("start_focus") && !model.LastBody.Contains("专注完成"), "Incorrect startup proposal evidence.");
        Click((Button)((Panel)((StackPanel)preview.Content).Children[3]).Children[0]);
        WaitFor(() => f.Pet.focusUntil != DateTime.MinValue && !f.Pet.focusPreviewOpen, true, "Local confirmation did not start focus.");
        AssertReminder(ReminderWpfProbe.Counts().SequenceEqual(new[] { 1, 1, 1, 1 }), "Startup did not exercise all four counters.");
        turns = memory.Turns.Count;
        string outbound = model.LastBody;
        settings.Proactive = settings.Events = true;
        ReminderWpfProbe.ControlActivity = true;
        f.Pet.proactivePolicy.Reset(f.Clock.Read().Utc.AddHours(-1), settings, f.Pet.identities.Active, new Random(1));
        f.Pet.Play(Idle);
        VerifyTwoLocalExpiries(f, ReminderWpfProbe.Counts(), "confirmed tool",
            "这一轮坚持下来了！起来伸个懒腰吧。要记下下一步吗？");
        AssertReminder(memory.Turns.Count == turns && model.LastBody == outbound, "Tool-started expiry leaked to the model or chat history.");
        Console.WriteLine("RB-072 supplemental: approved tool and synthetic time rendered one real WPF bubble with encouragement; natural expiry remains unverified.");
        Console.WriteLine("PASS RB-095 learning and confirmed mock-tool entry: model/gate/HTTP/tool increments 0/0/0/0 at both expiries.");
    }

    private static void VerifyFocusPreference(Fixture f, WrapPanel controls, string profile)
    {
        var panel = f.Pet.personalityWindow;
        foreach (bool minimum in new[] { false, true })
        {
            if (minimum) { panel.Width = panel.MinWidth; panel.Height = panel.MinHeight; }
            panel.UpdateLayout();
            AssertReminder(f.Pet.focusPreferenceStatus.IsVisible && f.Pet.focusPreferenceStatus.ActualHeight > 0 &&
                controls.Children.OfType<Button>().Count(button => button.IsVisible && button.ActualHeight > 0) == 3,
                "The focus preference controls did not remain visible.");
        }
        Click((Button)controls.Children[0]);
        AssertReminder(new PersonalityStore(f.Directory).MemoryFor(profile).AskToRecordNextStep == true, "Ask preference was not saved.");
        Click((Button)controls.Children[1]);
        AssertReminder(new PersonalityStore(f.Directory).MemoryFor(profile).AskToRecordNextStep == false, "No-ask preference was not saved.");
        Click((Button)controls.Children[2]);
        AssertReminder(!new PersonalityStore(f.Directory).MemoryFor(profile).AskToRecordNextStep.HasValue, "Deleting preference did not restore default.");
        Click((Button)controls.Children[0]);
        Console.WriteLine("PASS RB-007 WPF preference controls at normal and minimum sizes, persistent choices and default restoration.");
    }

    private static void VerifyTwoLocalExpiries(Fixture f, int[] counts, string entry, string encouragement = null)
    {
        foreach (string notice in new[] { "专注完成，休息五分钟。", "休息结束。" })
        {
            f.Pet.companion.Voice = true;
            int voice = f.Voice.Started;
            f.Due();
            f.WaitForNotice(notice);
            string expected = encouragement != null && f.Pet.breakTime ? notice + "\n" + encouragement : notice;
            AssertReminder(ReminderWpfProbe.Counts().SequenceEqual(counts) && !f.Pet.focusPreviewOpen && f.Pet.socialRequest == null &&
                f.Bubble() == expected && f.Voice.Started == voice + 1 && f.Voice.Words == expected,
                "Expiry escaped its local path or speech differed: " + entry);
        }
    }

    private void PrepareReminderCrashTest()
    {
        string checkpoint = Environment.GetEnvironmentVariable("SHUANGLING_REMINDER_CRASH_FIXTURE");
        if (String.IsNullOrEmpty(checkpoint)) return;
        Loaded += delegate {
            try
            {
                var fixture = new Fixture(this);
                string ready = Path.Combine(fixture.Directory, "crash-fixture-ready.txt");
                if (checkpoint.StartsWith("restart-", StringComparison.Ordinal))
                {
                    int expected = checkpoint == "restart-before-commit" ? 0 : 1;
                    fixture.Tick();
                    DrainReminder();
                    AssertReminder(focusUntil == DateTime.MinValue && fixture.Bubble() == null && fixture.Records().Length == expected,
                        "Restart did not stay idle with the correct durable state.");
                    if (expected == 0) AssertReminder(!File.Exists(fixture.LedgerPath + ".pending"), "Startup did not remove abandoned temp.");
                    fixture.NewRound();
                    fixture.Due();
                    fixture.WaitForNotice("专注完成，休息五分钟。");
                    AssertReminder(fixture.Records().Length == expected + 1, "Restart did not allow a new key.");
                    File.WriteAllText(ready, "verified");
                    voice = null;
                    Close();
                    return;
                }
                fixture.SetFiles();
                fixture.Files.HoldFlush = checkpoint == "before-commit";
                fixture.NewRound();
                fixture.Due();
                if (checkpoint == "before-commit")
                {
                    AssertReminder(fixture.Files.Entered.Wait(5000) && !File.Exists(fixture.LedgerPath),
                        "Pre-commit fixture published unexpectedly.");
                }
                else if (checkpoint == "after-commit")
                {
                    WaitFor(() => File.Exists(fixture.LedgerPath), false, "Commit checkpoint did not publish.");
                    AssertReminder(fixture.Bubble() == null, "Display preceded the held callback checkpoint.");
                }
                else fixture.WaitForNotice("专注完成，休息五分钟。");
                File.WriteAllText(ready, checkpoint);
                Thread.Sleep(Timeout.Infinite);
            }
            catch (Exception failure)
            {
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(companionFile), "crash-fixture-error.txt"), failure.ToString());
                voice = null;
                Close();
            }
        };
    }
}