using System;
using System.Collections.Generic;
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
            return preview == null ? null : new Grant(this, revision);
    }

    public sealed class Grant
    {
        private readonly ToolApproval approval;
        private readonly int revision;

        internal Grant(ToolApproval approval, int revision)
        {
            this.approval = approval;
            this.revision = revision;
        }

        public AgentToolCall Consume(Guid requestId, AgentToolCall call)
        {
            lock (approval.gate)
            {
                if (requestId != approval.RequestId || revision != approval.revision ||
                    approval.preview == null || approval.preview != Snapshot(call)) return null;
                approval.revision++;
                return AgentToolCall.Parse(approval.preview);
            }
        }
    }

    private static string Snapshot(AgentToolCall call)
    {
        var arguments = new SortedDictionary<string, object>(call.Arguments, StringComparer.Ordinal);
        return new JavaScriptSerializer().Serialize(new { name = call.Name, arguments });
    }
}
