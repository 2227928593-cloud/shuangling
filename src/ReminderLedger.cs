using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

internal enum ReminderPhase { Focus, Break }
internal enum ReminderCommit { Committed, Duplicate, Ineligible, Failed }

internal sealed class ReminderKey : IEquatable<ReminderKey>
{
    public readonly Guid SessionId;
    public readonly ReminderPhase Phase;

    public ReminderKey(Guid sessionId, ReminderPhase phase)
    {
        SessionId = sessionId;
        Phase = phase;
    }

    public bool Equals(ReminderKey other)
    {
        return other != null && SessionId == other.SessionId && Phase == other.Phase;
    }

    public override bool Equals(object other) { return Equals(other as ReminderKey); }
    public override int GetHashCode() { return SessionId.GetHashCode() ^ (int)Phase; }
}

internal class ReminderFiles
{
    private readonly string directory, path, stage;

    public ReminderFiles(string directory)
    {
        this.directory = directory;
        path = Path.Combine(directory, "reminder-delivery.json");
        stage = path + ".pending";
    }

    public virtual IDisposable OpenDirectory() { return LocalFileHandles.OpenRoot(directory, false); }

    public virtual Stream OpenLedger()
    {
        try
        {
            RequireRegularFile(path);
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (FileNotFoundException) { return null; }
    }

    public virtual FileStream CreateStage()
    {
        return new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    }

    public virtual void Flush(FileStream stream) { stream.Flush(true); }

    public virtual void Publish(bool replace)
    {
        if (replace) File.Replace(stage, path, null);
        else File.Move(stage, path);
    }

    public void RemoveStage()
    {
        try
        {
            RequireRegularFile(stage);
            File.Delete(stage);
        }
        catch (FileNotFoundException) { }
    }

    private static void RequireRegularFile(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("Reminder ledger is not a regular file.");
    }
}

internal sealed class ReminderLedger
{
    private const int RecordLimit = 256, FileLimit = 32768;
    private static readonly TimeSpan Retention = TimeSpan.FromHours(24);
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
    private const string JsonSpace = @"[ \t\r\n]*";
    private const string JsonString = @"""(?:[^""\\\x00-\x1f]|\\(?:[""\\/bfnrt]|u[0-9a-fA-F]{4}))*""";
    private const string Field = JsonString + JsonSpace + ":" + JsonSpace;
    private const string Pair = Field + JsonString;
    private const string Next = JsonSpace + "," + JsonSpace;
    private const string Item = "{" + JsonSpace + Pair + Next + Pair + Next + Pair + Next + Pair + JsonSpace + "}";
    private const string Items = @"\[" + JsonSpace + "(?:" + Item + "(?:" + Next + Item + ")*)?" + JsonSpace + @"\]";
    private const string TopField = Field + "(?:1|" + Items + ")";
    // The framework JSON decoder accepts trailing commas and collapses duplicate
    // members. Check the frozen shape and exact arities before decoding.
    private static readonly Regex LedgerSyntax = new Regex(
        @"\A" + JsonSpace + "{" + JsonSpace + TopField + Next + TopField + JsonSpace + "}" + JsonSpace + @"\z",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly string[] UtcFormats = {
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", "yyyy-MM-dd'T'HH:mm:ssK",
        "yyyyMMdd'T'HHmm'Z'"
    };

    private sealed class Record
    {
        public readonly ReminderKey Key;
        public readonly DateTime DueUtc, DeliveredAtUtc;

        public Record(ReminderKey key, DateTime dueUtc, DateTime deliveredAtUtc)
        {
            Key = key;
            DueUtc = dueUtc;
            DeliveredAtUtc = deliveredAtUtc;
        }
    }

    private readonly object storage = new object(), submissions = new object();
    private readonly HashSet<ReminderKey> inFlight = new HashSet<ReminderKey>();
    private readonly ReminderFiles files;
    private ReminderKey active;

    public ReminderLedger(ReminderFiles files) { this.files = files; }

    public void SetActive(ReminderKey key) { Volatile.Write(ref active, key); }

    public bool Load(DateTime utc)
    {
        lock (storage)
        {
            try
            {
                using (files.OpenDirectory())
                {
                    // The existing process Mutex and this lock exclude writers here.
                    files.RemoveStage();
                    var records = Read();
                    if (records == null || !Prune(records, utc)) return true;
                    return Save(records, true);
                }
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (Win32Exception) { return false; }
            catch (SecurityException) { return false; }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (RegexMatchTimeoutException) { return false; }
        }
    }

    public ReminderCommit Commit(ReminderKey key, DateTime dueUtc, Func<ReminderTime> eligibleTime)
    {
        lock (submissions)
            if (!inFlight.Add(key)) return ReminderCommit.Duplicate;
        try
        {
            lock (storage)
            {
                using (files.OpenDirectory())
                {
                    var now = eligibleTime();
                    if (!now.Valid) return ReminderCommit.Ineligible;
                    var previous = Read();
                    var records = previous ?? new List<Record>();
                    // A slow read also uses up time from the presentation window.
                    now = eligibleTime();
                    if (!now.Valid) return ReminderCommit.Ineligible;
                    Prune(records, now.Utc);
                    if (records.Any(record => record.Key.Equals(key))) return ReminderCommit.Duplicate;
                    records.Add(new Record(key, dueUtc, now.Utc));
                    return Save(records, previous != null) ? ReminderCommit.Committed : ReminderCommit.Failed;
                }
            }
        }
        catch (IOException) { return ReminderCommit.Failed; }
        catch (UnauthorizedAccessException) { return ReminderCommit.Failed; }
        catch (Win32Exception) { return ReminderCommit.Failed; }
        catch (SecurityException) { return ReminderCommit.Failed; }
        catch (ArgumentException) { return ReminderCommit.Failed; }
        catch (InvalidOperationException) { return ReminderCommit.Failed; }
        catch (RegexMatchTimeoutException) { return ReminderCommit.Failed; }
        finally
        {
            lock (submissions) inFlight.Remove(key);
        }
    }

    private bool Prune(List<Record> records, DateTime now)
    {
        lock (submissions)
            return records.RemoveAll(record => now - record.DeliveredAtUtc > Retention &&
                !record.Key.Equals(Volatile.Read(ref active)) && !inFlight.Contains(record.Key)) != 0;
    }

    private bool Save(List<Record> records, bool replace)
    {
        if (records.Count > RecordLimit) return false;
        var bytes = Utf8.GetBytes(new JavaScriptSerializer().Serialize(new {
            schemaVersion = 1,
            records = records.Select(record => new {
                sessionId = record.Key.SessionId.ToString("N"),
                phase = record.Key.Phase == ReminderPhase.Focus ? "focus" : "break",
                dueUtc = FormatUtc(record.DueUtc),
                deliveredAtUtc = FormatUtc(record.DeliveredAtUtc)
            }).ToArray()
        }));
        if (bytes.Length > FileLimit) return false;

        bool staged = false;
        try
        {
            using (var stream = files.CreateStage())
            {
                staged = true;
                stream.Write(bytes, 0, bytes.Length);
                files.Flush(stream);
            }
            files.Publish(replace);
            staged = false;
            return true;
        }
        finally
        {
            if (staged) RemoveOwnedStage();
        }
    }

    private List<Record> Read()
    {
        using (var stream = files.OpenLedger())
        {
            if (stream == null) return null;
            if (stream.Length < 1 || stream.Length > FileLimit)
                throw new IOException("Invalid reminder ledger size.");
            var bytes = new byte[checked((int)stream.Length)];
            for (int offset = 0; offset < bytes.Length;)
            {
                int read = stream.Read(bytes, offset, bytes.Length - offset);
                if (read == 0) throw new EndOfStreamException();
                offset += read;
            }
            if (stream.ReadByte() != -1) throw new IOException("Reminder ledger changed while reading.");

            string text = Utf8.GetString(bytes);
            if (!LedgerSyntax.IsMatch(text)) throw new IOException("Invalid reminder JSON.");
            var root = new JavaScriptSerializer().DeserializeObject(text) as Dictionary<string, object>;
            object version, items;
            if (root == null || root.Count != 2 || !root.TryGetValue("schemaVersion", out version) ||
                !(version is int) || (int)version != 1 || !root.TryGetValue("records", out items) || !(items is object[]))
                throw new IOException("Unknown reminder ledger schema.");
            var records = new List<Record>();
            var keys = new HashSet<ReminderKey>();
            foreach (var row in (object[])items)
            {
                var item = row as Dictionary<string, object>;
                if (item == null || item.Count != 4) throw new IOException("Invalid reminder record.");
                string phase = RequireField(item, "phase");
                Guid session;
                string id = RequireField(item, "sessionId");
                if ((!Guid.TryParseExact(id, "N", out session) && !Guid.TryParseExact(id, "D", out session)) ||
                    session == Guid.Empty || (phase != "focus" && phase != "break"))
                    throw new IOException("Invalid reminder key.");
                var key = new ReminderKey(session, phase == "focus" ? ReminderPhase.Focus : ReminderPhase.Break);
                if (!keys.Add(key)) throw new IOException("Duplicate reminder key.");
                records.Add(new Record(key, ParseUtc(RequireField(item, "dueUtc")),
                    ParseUtc(RequireField(item, "deliveredAtUtc"))));
            }
            return records;
        }
    }

    private static string RequireField(Dictionary<string, object> item, string name)
    {
        object value;
        if (!item.TryGetValue(name, out value) || !(value is string)) throw new IOException("Invalid reminder field.");
        return (string)value;
    }

    private static string FormatUtc(DateTime utc)
    {
        // ISO 8601 basic format at whole minutes is lossless and leaves room
        // for the record limit to be reached independently of the byte limit.
        return utc.ToString(utc.Ticks % TimeSpan.TicksPerMinute == 0 ?
            "yyyyMMdd'T'HHmm'Z'" : "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);
    }

    private static DateTime ParseUtc(string value)
    {
        DateTime utc;
        if (!(value.EndsWith("Z", StringComparison.Ordinal) || value.EndsWith("+00:00", StringComparison.Ordinal)) ||
            !DateTime.TryParseExact(value, UtcFormats, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out utc))
            throw new IOException("Invalid reminder UTC timestamp.");
        return utc;
    }

    private void RemoveOwnedStage()
    {
        try { files.RemoveStage(); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (SecurityException) { }
    }
}
