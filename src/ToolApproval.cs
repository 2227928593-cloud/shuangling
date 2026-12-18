using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Web.Script.Serialization;

internal sealed class ToolApproval
{
    private readonly object gate = new object();
    private string preview;
    private int revision;
    public readonly Guid RequestId;

    public ToolApproval() : this(Guid.NewGuid()) { }

    public ToolApproval(Guid requestId) { RequestId = requestId; }

    public void Update(AgentToolCall call)
    {
        lock (gate)
        {
            preview = call == null ? null : Snapshot(call);
            revision++;
        }
    }

    public Grant Confirm()
    {
        lock (gate)
            return preview == null ? null : new Grant(this, revision, preview);
    }

    public void Revoke()
    {
        lock (gate) revision++;
    }

    public sealed class Grant
    {
        private readonly ToolApproval approval;
        private readonly int revision;

        private readonly string snapshot;
        private readonly AgentToolCall approved;

        internal Grant(ToolApproval approval, int revision, string snapshot)
        {
            this.approval = approval;
            this.revision = revision;
            this.snapshot = snapshot;
            var parsed = AgentToolCall.Parse(snapshot);
            approved = new AgentToolCall(parsed.Name, new ReadOnlyDictionary<string, object>(parsed.Arguments));
        }

        public AgentToolCall Match(Guid requestId, AgentToolCall call)
        {
            lock (approval.gate)
                return requestId == approval.RequestId && revision == approval.revision &&
                    snapshot == Snapshot(call) ? approved : null;
        }

        // Consumption advances the revision once. Any subsequent edit or revoke invalidates publication.
        internal bool Publish(Action publish)
        {
            lock (approval.gate)
            {
                if (approval.revision != revision + 1) return false;
                publish();
                return true;
            }
        }

        public bool Consume()
        {
            lock (approval.gate)
            {
                if (revision != approval.revision) return false;
                approval.revision++;
                return true;
            }
        }
    }

    private static string Snapshot(AgentToolCall call)
    {
        var arguments = new SortedDictionary<string, object>(call.Arguments, StringComparer.Ordinal);
        return new JavaScriptSerializer().Serialize(new { name = call.Name, arguments });
    }
}
