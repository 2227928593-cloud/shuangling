using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal enum AgentAuditDecision { LocalIntent, Confirmed, Denied }
internal enum AgentAuditOutcome { Success, Failed, InterruptedUnknown }

internal sealed class AgentAudit
{
    private const int QueueLimit = 256;
    private static readonly Encoding Utf8 = new UTF8Encoding(false);
    private readonly object gate = new object();
    private readonly Queue<Entry> entries = new Queue<Entry>();
    private readonly string path;
    private readonly int maxBytes;
    private Task worker;
    internal Action OnFailure { get; set; }
    private int warned;

    private void ReportFailure()
    {
        if (OnFailure == null || System.Threading.Interlocked.Exchange(ref warned, 1) != 0) return;
        var notify = OnFailure;
        Task.Run(() => notify());
    }

    private sealed class Entry
    {
        public string time { get; set; }
        public string tool { get; set; }
        public string access { get; set; }
        public string decision { get; set; }
        public string result { get; set; }
        public string requestId { get; set; }
    }

    public AgentAudit(string directory, int maxBytes = 1024 * 1024)
    {
        path = Path.Combine(directory, "agent-audit.log");
        this.maxBytes = maxBytes;
    }

    public void Record(ToolMetadata tool, Guid requestId, AgentAuditDecision decision, AgentAuditOutcome result)
    {
        lock (gate)
        {
            if (entries.Count >= QueueLimit) { ReportFailure(); return; }
            entries.Enqueue(new Entry {
                time = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                tool = tool == null ? "unknown" : tool.Name,
                access = tool == null ? "unknown" : tool.Access == ToolAccess.ReadOnly ? "read_only" : "write",
                decision = decision == AgentAuditDecision.LocalIntent ? "approved_local_intent" :
                    decision == AgentAuditDecision.Confirmed ? "approved_confirmation" : "denied",
                result = result == AgentAuditOutcome.InterruptedUnknown ? "interrupted_unknown" :
                    result == AgentAuditOutcome.Success ? "success" : "failed",
                requestId = requestId.ToString("N").Substring(0, 8)
            });
            if (worker == null) worker = Task.Run((Action)WritePending);
        }
    }

    internal Task DrainAsync()
    {
        lock (gate) return worker ?? Task.FromResult(false);
    }

    private void WritePending()
    {
        var json = new JavaScriptSerializer();
        while (true)
        {
            Entry entry;
            lock (gate)
            {
                if (entries.Count == 0) { worker = null; return; }
                entry = entries.Dequeue();
            }
            try { Append(json.Serialize(entry) + "\n"); }
            catch (Exception) { ReportFailure(); }
        }
    }

    private void Append(string line)
    {
        int bytes = Utf8.GetByteCount(line);
        if (bytes > maxBytes) { ReportFailure(); return; }
        var current = new FileInfo(path);
        if (current.Exists && current.Length + bytes > maxBytes)
        {
            string previous = path + ".1";
            File.Delete(previous);
            if (current.Length <= maxBytes) File.Move(path, previous);
            else File.Delete(path);
        }
        File.AppendAllText(path, line, Utf8);
    }
}
