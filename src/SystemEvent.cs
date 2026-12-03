using System;

internal enum SystemEventKind
{
    FocusCompleted
}

internal sealed class SystemEvent
{
    public readonly Guid Id;
    public readonly SystemEventKind Kind;
    public readonly DateTime OccurredAtUtc;

    public SystemEvent(Guid id, SystemEventKind kind, DateTime occurredAtUtc)
    {
        Id = id;
        Kind = kind;
        OccurredAtUtc = occurredAtUtc;
    }
}
