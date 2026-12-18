using System;
using System.Threading;
using System.Threading.Tasks;

internal interface IPlanner
{
    Task<AgentStepPlan> PlanAsync(AgentPlanContext context, CancellationToken token);
}

// Both adapters still go through OutboundPolicy. No transport credentials cross the worker boundary.
internal sealed class PlanningGateway : IPlanner
{
    private readonly PersonaModel model;
    private readonly PersonalityStore store;
    private readonly bool python, native, screenshot;
    private readonly Func<string[]> readNotes;
    internal int Calls, Tokens, Reported;

    internal PlanningGateway(PersonaModel model, PersonalityStore store, bool python, bool native, bool screenshot, string[] notes)
        : this(model, store, python, native, screenshot, () => notes ?? new string[0]) { }

    internal PlanningGateway(PersonaModel model, PersonalityStore store, bool python, bool native, bool screenshot, Func<string[]> readNotes)
    {
        this.model = model;
        this.store = store;
        this.python = python;
        this.native = native;
        this.screenshot = screenshot;
        this.readNotes = readNotes;
    }

    public async Task<AgentStepPlan> PlanAsync(AgentPlanContext ctx, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Calls++;
        string[] currentNotes = python && readNotes != null ? (readNotes() ?? new string[0]) : new string[0];
        var decision = python
            ? await model.PlanWithPythonAsync(store, ctx, screenshot, token, native, currentNotes).ConfigureAwait(false)
            : await model.PlanAgentStepAsync(store, ctx.Goal, ctx.ToolCatalogText, ctx.HistoryText,
                ctx.Snapshot == null ? "" : ctx.Snapshot.ToModelContextText(),
                screenshot && ctx.Snapshot != null ? ctx.Snapshot.ScreenshotJpegBase64 : null,
                ctx.StepIndex, ctx.MaxSteps, token, n => ctx.Tokens = n).ConfigureAwait(false);
        if (ctx.Tokens.HasValue) { Tokens += ctx.Tokens.Value; Reported++; }
        return decision;
    }
}

internal enum RunSource { Manual, Scheduled, Suggestion, Workflow, LocalQuery, Recovery, Observation }
internal enum RunPhase { Pending, Recovering, Planning, WaitingApproval, Running, Submitted, Verifying,
    Completed, Failed, Cancelled, Denied, Partial, Unknown, Paused }

internal sealed class TaskRun
{
    internal readonly string Id, Goal, PersonaId, PermissionScope;
    internal readonly RunSource Source;
    internal readonly int Budget;
    internal readonly CancellationTokenSource Cancellation;
    internal volatile RunPhase Phase;
    internal int Step, Checkpoint;
    internal bool Wrote;
    private int requests;
    private int actions;

    internal bool ReserveActions(int count)
    {
        if (count < 1 || count > Budget - actions || Cancellation.IsCancellationRequested) return false;
        actions += count;
        return true;
    }

    internal TaskRun(RunSource source, string goal, string persona, CancellationTokenSource cancel,
        int budget, string id, int checkpoint)
    {
        Source = source;
        Id = id ?? Guid.NewGuid().ToString("N");
        Goal = goal;
        PersonaId = persona;
        Cancellation = cancel;
        Budget = budget;
        Checkpoint = checkpoint;
        PermissionScope = source == RunSource.LocalQuery || source == RunSource.Observation ? "read" : "per-action";
        Phase = source == RunSource.Recovery ? RunPhase.Recovering : RunPhase.Pending;
    }

    internal bool ReserveRequest()
    {
        return !Cancellation.IsCancellationRequested && Interlocked.Increment(ref requests) <= Budget;
    }

    internal string Finish(string reason)
    {
        if (Phase == RunPhase.Submitted) reason = "unknown";
        else if (Wrote && (reason == "failed" || reason == "cancelled" || reason == "max_steps_reached")) reason = "partial";
        RunPhase terminal;
        if (reason == "user_denied") terminal = RunPhase.Denied;
        else if (!Enum.TryParse(reason, true, out terminal) || terminal < RunPhase.Completed)
            terminal = RunPhase.Failed;
        Phase = terminal;
        return reason;
    }
}

// Admission and release run on the dispatcher. A late callback cannot release a newer run.
internal sealed class AgentTaskManager
{
    internal TaskRun Current { get; private set; }
    internal bool Halted { get; private set; }
    internal bool Busy { get { return Halted || Current != null; } }
    internal int Generation { get; private set; }

    internal TaskRun Begin(RunSource source, string goal, string persona, CancellationTokenSource request,
        int budget, string id = null, int checkpoint = 0)
    {
        if (Busy) return null;
        return Current = new TaskRun(source, goal, persona, request, budget, id, checkpoint);
    }

    internal string End(CancellationTokenSource request, string reason)
    {
        if (Current == null || Current.Cancellation != request) return reason;
        reason = Current.Finish(reason);
        Current = null;
        return reason;
    }

    internal void Halt()
    {
        Halted = true;
        Generation++;
        if (Current != null) Current.Cancellation.Cancel();
    }

    internal void Resume() { Halted = false; }
}

// Local dispatch only. Producers retain their own due-time, cooldown and consent checks.
internal enum TriggerKind { Schedule, Observation, Suggestion, Focus, Conversation }

internal sealed class LocalEventDispatcher
{
    internal int Suggestions, Reminders, Skipped;
    internal int Accepted { get; set; }
    internal int ModelRequests { get; set; }
    private DateTime lastSuggestion;
    private string lastKey;

    internal bool Publish(TriggerKind kind, bool allowed, Action deliver, string key = null)
    {
        var now = DateTime.UtcNow;
        if (!allowed || (kind == TriggerKind.Suggestion && lastKey == key && now - lastSuggestion < TimeSpan.FromSeconds(90)))
        {
            Skipped++;
            return false;
        }
        if (kind == TriggerKind.Suggestion)
        {
            lastKey = key;
            lastSuggestion = now;
            Suggestions++;
        }
        if (kind == TriggerKind.Focus || kind == TriggerKind.Schedule) Reminders++;
        deliver();
        return true;
    }

    internal string Summary()
    {
        return "本次会话 · 本地提醒 " + Reminders + " · 巡检建议 " + Suggestions + " · 接受 " +
            Accepted + " · 已过滤 " + Skipped + " · 主动对话模型请求 " + ModelRequests;
    }
}
