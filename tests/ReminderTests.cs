using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal static class ReminderTests
{
    private static readonly DateTime Now = new DateTime(2030, 1, 2, 3, 4, 0, DateTimeKind.Utc);
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    private static string root;

    private enum Fault { None, NonFixed, Unwritable, Flush, Replace, Uncertain }

    private sealed class Probe : ReminderFiles
    {
        public Fault FaultMode;
        public int StageCalls, FlushCalls, PublishCalls;
        public ManualResetEventSlim FlushEntered, ReleaseFlush;

        public Probe(string directory) : base(directory) { }

        public override IDisposable OpenDirectory()
        {
            if (FaultMode == Fault.NonFixed) throw new IOException("Non-fixed fixture volume.");
            return base.OpenDirectory();
        }

        public override FileStream CreateStage()
        {
            StageCalls++;
            if (FaultMode == Fault.Unwritable) throw new UnauthorizedAccessException();
            return base.CreateStage();
        }

        public override void Flush(FileStream stream)
        {
            FlushCalls++;
            if (FlushEntered != null)
            {
                FlushEntered.Set();
                if (!ReleaseFlush.Wait(5000)) throw new TimeoutException("Slow-write test timed out.");
            }
            if (FaultMode == Fault.Flush) throw new IOException("Fixture flush failure.");
            base.Flush(stream);
        }

        public override void Publish(bool replace)
        {
            PublishCalls++;
            if (FaultMode == Fault.Replace && replace) throw new IOException("Fixture replacement failure.");
            base.Publish(replace);
            if (FaultMode == Fault.Uncertain) throw new IOException("Fixture lost commit result.");
        }
    }

    public static int Main(string[] args)
    {
        try
        {
            root = args[0];
            CheckClocks();
            CheckLedger();
            CheckFailures();
            CheckCapacity();
            Console.WriteLine("PASS RB-087/088/090/096 storage and timing assertions.");
            return 0;
        }
        catch (Exception failure) { Console.Error.WriteLine(failure); return 1; }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static string DirectoryFor(string test)
    {
        string path = Path.Combine(root, test);
        Directory.CreateDirectory(path);
        return path;
    }

    private static ReminderKey Key()
    {
        return new ReminderKey(Guid.NewGuid(), ReminderPhase.Focus);
    }

    private static ReminderTime Sample(DateTime utc)
    {
        return new ReminderTime(utc, utc.Ticks, utc.Ticks, 0);
    }

    private static void CheckClocks()
    {
        var system = ReminderTime.Read();
        Check(system.Valid && Math.Abs((system.Utc - DateTime.UtcNow).TotalMilliseconds) < 50, "Windows precise clocks are unavailable.");
        Check(ReminderTime.Read().SamePowerInterval(system), "Windows awake counters failed to agree.");
        var anchor = Sample(Now.AddMinutes(-25));
        var deadline = new ReminderDeadline(Now, anchor);
        Check(!deadline.IsOpen(Sample(Now.AddMilliseconds(-1))), "Before due was accepted.");
        Check(deadline.IsOpen(Sample(Now)), "Exact due was rejected.");
        Check(deadline.IsOpen(Sample(Now.AddMilliseconds(1999))), "1999 ms was rejected.");
        Check(!deadline.IsOpen(Sample(Now.AddMilliseconds(2000))), "2000 ms was accepted.");
        Check(!deadline.IsOpen(new ReminderTime(Now, Now.Ticks - 1, Now.Ticks - 1, 0)), "Forward jump allowed an early reminder.");
        Check(!deadline.IsOpen(new ReminderTime(Now, Now.AddSeconds(2).Ticks, Now.AddSeconds(2).Ticks, 0)), "Backward jump extended the window.");
        Check(!deadline.IsOpen(new ReminderTime(Now, Now.AddSeconds(1).Ticks, Now.AddSeconds(1).Ticks, 0)), "Conflicting clocks were accepted.");
        Check(!deadline.IsOpen(new ReminderTime(Now, Now.Ticks, Now.AddMinutes(-1).Ticks, 0)), "Sleep offset was ignored.");
        Console.WriteLine("RB-090 exact UTC/monotonic boundaries, jumps, conflict and sleep offsets.");
    }

    private static void CheckLedger()
    {
        string path = DirectoryFor("dedup");
        var probe = new Probe(path) { FlushEntered = new ManualResetEventSlim(), ReleaseFlush = new ManualResetEventSlim() };
        var ledger = new ReminderLedger(probe);
        var key = Key();
        var write = Task.Run(() => ledger.Commit(key, Now, () => Sample(Now)));
        try
        {
            Check(probe.FlushEntered.Wait(5000), "First writer did not reach flush.");
            Check(ledger.Commit(key, Now.AddSeconds(1), () => Sample(Now.AddSeconds(1))) == ReminderCommit.Duplicate,
                "A concurrent same-key commit was accepted.");
            Check(!File.Exists(LedgerPath(path)), "The mark appeared before publication.");
        }
        finally { probe.ReleaseFlush.Set(); }
        Check(write.GetAwaiter().GetResult() == ReminderCommit.Committed, "First write did not commit.");
        byte[] first = File.ReadAllBytes(LedgerPath(path));
        Check(ledger.Commit(key, Now.AddSeconds(1), () => Sample(Now.AddSeconds(1))) == ReminderCommit.Duplicate &&
            first.SequenceEqual(File.ReadAllBytes(LedgerPath(path))), "Continuing rewrote a committed key or timestamp.");
        Check(ledger.Commit(new ReminderKey(key.SessionId, ReminderPhase.Break), Now, () => Sample(Now)) == ReminderCommit.Committed,
            "The second phase did not get its own key.");
        Check(probe.StageCalls == 2 && probe.FlushCalls == 2 && probe.PublishCalls == 2, "Duplicate write reached the filesystem.");
        Console.WriteLine("RB-087 same-process concurrent threads, publication ordering and durable same-key dedup.");
    }

    private static string LedgerPath(string directory) { return Path.Combine(directory, "reminder-delivery.json"); }

    private static void CheckFailures()
    {
        foreach (string contents in new[] { "", "{", "{\"schemaVersion\":2,\"records\":[]}",
            "{\"schemaVersion\":1,\"schemaVersion\":1,\"records\":[]}",
            "{\"schemaVersion\":1,\"records\":[],}" })
        {
            string path = DirectoryFor(Guid.NewGuid().ToString("N"));
            File.WriteAllText(LedgerPath(path), contents);
            var probe = new Probe(path);
            var ledger = new ReminderLedger(probe);
            Check(!ledger.Load(Now), "Invalid ledger passed startup.");
            Check(ledger.Commit(Key(), Now, () => Sample(Now)) == ReminderCommit.Failed, "Invalid ledger permitted submission.");
            Check(File.ReadAllText(LedgerPath(path)) == contents && probe.StageCalls == 0, "Invalid ledger was replaced.");
        }
        string locked = DirectoryFor("unreadable");
        File.WriteAllText(LedgerPath(locked), "{\"schemaVersion\":1,\"records\":[]}");
        using (File.Open(LedgerPath(locked), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var ledger = new ReminderLedger(new ReminderFiles(locked));
            Check(!ledger.Load(Now) && ledger.Commit(Key(), Now, () => Sample(Now)) == ReminderCommit.Failed, "Unreadable ledger was accepted.");
        }
        foreach (Fault fault in new[] { Fault.NonFixed, Fault.Unwritable, Fault.Flush, Fault.Replace, Fault.Uncertain })
        {
            string path = DirectoryFor(fault.ToString());
            var baseline = new ReminderLedger(new ReminderFiles(path));
            Check(baseline.Commit(Key(), Now, () => Sample(Now)) == ReminderCommit.Committed, "Cannot arrange valid ledger.");
            byte[] previous = File.ReadAllBytes(LedgerPath(path));
            var probe = new Probe(path) { FaultMode = fault };
            var ledger = new ReminderLedger(probe);
            var key = Key();
            Check(ledger.Commit(key, Now, () => Sample(Now)) == ReminderCommit.Failed, "Wrong result for " + fault);
            int stage = fault == Fault.NonFixed ? 0 : 1;
            int flush = fault == Fault.NonFixed || fault == Fault.Unwritable ? 0 : 1;
            int publish = fault == Fault.Uncertain || fault == Fault.Replace ? 1 : 0;
            Check(probe.StageCalls == stage && probe.FlushCalls == flush && probe.PublishCalls == publish, "Unexpected retries for " + fault);
            Check((fault == Fault.Uncertain) != previous.SequenceEqual(File.ReadAllBytes(LedgerPath(path))), "Wrong durable state for " + fault);
            Check(!File.Exists(LedgerPath(path) + ".pending"), "Stale temporary file for " + fault);
            if (fault == Fault.Uncertain)
                Check(baseline.Commit(key, Now, () => Sample(Now)) == ReminderCommit.Duplicate, "Uncertain published mark was lost.");
        }
        Console.WriteLine("RB-088 unreadable, malformed, version, zero-byte, non-fixed, unwritable, flush, replace and uncertain results.");
    }

    private sealed class SeedRecord
    {
        public string sessionId { get; set; }
        public string phase { get; set; }
        public string dueUtc { get; set; }
        public string deliveredAtUtc { get; set; }
    }

    private static SeedRecord Seed(ReminderKey key, DateTime due, DateTime deliveredAt)
    {
        return new SeedRecord { sessionId = key.SessionId.ToString("N"), phase = "focus",
            dueUtc = due.ToString("yyyyMMdd'T'HHmm'Z'"), deliveredAtUtc = deliveredAt.ToString("yyyyMMdd'T'HHmm'Z'") };
    }

    private static string Encode(SeedRecord[] records)
    {
        return Json.Serialize(new { schemaVersion = 1, records = records });
    }

    private static string AddPrecision(string basic, int gain)
    {
        if (gain == 0) return basic;
        const string precise = "2030-01-02T03:02:01";
        return precise + (gain == 6 ? "" : "." + new String('1', gain - 7)) + "Z";
    }

    private static void CheckCapacity()
    {
        string counts = DirectoryFor("count-limit");
        var records = Enumerable.Range(0, 255).Select(_ => Seed(Key(), Now, Now)).ToArray();
        File.WriteAllText(LedgerPath(counts), Encode(records));
        var probe = new Probe(counts);
        var ledger = new ReminderLedger(probe);
        Check(ledger.Commit(Key(), Now, () => Sample(Now)) == ReminderCommit.Committed, "Exactly 256 records must fit.");
        byte[] maximum = File.ReadAllBytes(LedgerPath(counts));
        Check(maximum.Length < 32768 && ledger.Commit(Key(), Now, () => Sample(Now)) == ReminderCommit.Failed &&
            probe.PublishCalls == 1 && maximum.SequenceEqual(File.ReadAllBytes(LedgerPath(counts))), "257 records must fail without eviction.");

        foreach (int target in new[] { 32768, 32769 })
        {
            string bytes = DirectoryFor("bytes-" + target);
            var candidate = Key();
            var fixture = Enumerable.Range(0, 249).Select(_ => Seed(Key(), Now.AddMinutes(-2), Now.AddMinutes(-2))).ToArray();
            var full = fixture.Concat(new[] { Seed(candidate, Now, Now) }).ToArray();
            int remaining = target - Encoding.UTF8.GetByteCount(Encode(full));
            int index = 0;
            while (remaining > 27)
            {
                fixture[index].dueUtc = AddPrecision(fixture[index].dueUtc, 14);
                remaining -= 14;
                index++;
            }
            var gains = new[] { 0, 6, 8, 9, 10, 11, 12, 13, 14 };
            int gain = gains.First(x => gains.Contains(remaining - x));
            fixture[index].dueUtc = AddPrecision(fixture[index].dueUtc, gain);
            fixture[index].deliveredAtUtc = AddPrecision(fixture[index].deliveredAtUtc, remaining - gain);
            Check(Encoding.UTF8.GetByteCount(Encode(full)) == target, "Wrong byte-count fixture.");
            File.WriteAllText(LedgerPath(bytes), Encode(fixture));
            var writer = new Probe(bytes);
            var result = new ReminderLedger(writer).Commit(candidate, Now, () => Sample(Now));
            if (target == 32768)
                Check(result == ReminderCommit.Committed && new FileInfo(LedgerPath(bytes)).Length == target, "Exactly 32 KiB must fit.");
            else
                Check(result == ReminderCommit.Failed && writer.StageCalls == 0, "A 32769-byte update must be rejected.");
        }
        string retention = DirectoryFor("retention");
        var expired = Key();
        var edge = Key();
        var active = Key();
        var inFlight = Key();
        File.WriteAllText(LedgerPath(retention), Encode(new[] {
            Seed(expired, Now, Now.AddHours(-24).AddMinutes(-1)),
            Seed(edge, Now.AddHours(-48), Now.AddHours(-24)),
            Seed(active, Now, Now.AddDays(-2)),
            Seed(inFlight, Now, Now.AddDays(-2))
        }));
        var cleanup = new ReminderLedger(new ReminderFiles(retention));
        cleanup.SetActive(active);
        // The key registered by this call is in flight during cleanup.
        Check(cleanup.Commit(inFlight, Now, () => Sample(Now)) == ReminderCommit.Duplicate, "An in-flight mark was removed.");
        Check(cleanup.Load(Now), "Startup pruning failed.");
        string after = File.ReadAllText(LedgerPath(retention));
        Check(!after.Contains(expired.SessionId.ToString("N")) && !after.Contains(inFlight.SessionId.ToString("N")) &&
            after.Contains(active.SessionId.ToString("N")) && after.Contains(edge.SessionId.ToString("N")), "Incorrect 24-hour cleanup.");
        var oldDeadline = new ReminderDeadline(Now.AddHours(-25), Sample(Now.AddHours(-26)));
        Check(cleanup.Commit(expired, oldDeadline.DueUtc, () => oldDeadline.IsOpen(Sample(Now)) ?
            Sample(Now) : default(ReminderTime)) == ReminderCommit.Ineligible &&
            File.ReadAllText(LedgerPath(retention)) == after, "An expired candidate was revived after cleanup.");
        Check(cleanup.Commit(Key(), Now, () => Sample(Now)) == ReminderCommit.Committed, "A new key was blocked after cleanup.");
        Console.WriteLine("RB-096 exact 256/257 and 32768/32769 edges, full rejection, retention by deliveredAtUtc, active and in-flight protection.");
    }
}
