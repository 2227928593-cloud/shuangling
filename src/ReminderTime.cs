using System;
using System.Runtime.InteropServices;

// UTC and both interrupt clocks are sampled together. The bracket bounds the
// uncertainty in the difference between the two interrupt clocks.
internal struct ReminderTime
{
    public readonly DateTime Utc;
    public readonly long Interrupt, Awake, Bracket;
    public readonly bool Valid;

    public ReminderTime(DateTime utc, long interrupt, long awake, long bracket)
    {
        Utc = utc;
        Interrupt = interrupt;
        Awake = awake;
        Bracket = bracket;
        Valid = interrupt >= awake && awake >= 0 && bracket >= 0 && bracket <= TimeSpan.TicksPerMillisecond;
    }

    public bool SamePowerInterval(ReminderTime other)
    {
        if (!Valid || !other.Valid || Interrupt < other.Interrupt || Awake < other.Awake) return false;
        long offsetChange = (Interrupt - Awake) - (other.Interrupt - other.Awake);
        return Math.Abs(offsetChange) <= Bracket + other.Bracket;
    }

    public bool AgreesWithUtc(ReminderTime anchor)
    {
        if (!Valid || !anchor.Valid || Interrupt < anchor.Interrupt) return false;
        // Bound sampling and ordinary RTC drift without relaxing either
        // endpoint of the presentation window.
        long elapsed = Interrupt - anchor.Interrupt;
        long tolerance = 16 * TimeSpan.TicksPerMillisecond + elapsed / 10000;
        return Math.Abs((Utc - anchor.Utc).Ticks - elapsed) <= tolerance;
    }

    public static ReminderTime Read()
    {
        try
        {
            long first, awake, utc, last;
            QueryInterruptTimePrecise(out first);
            QueryUnbiasedInterruptTimePrecise(out awake);
            GetSystemTimePreciseAsFileTime(out utc);
            QueryInterruptTimePrecise(out last);
            return new ReminderTime(DateTime.FromFileTimeUtc(utc), last, awake, last - first);
        }
        catch (EntryPointNotFoundException) { }
        catch (DllNotFoundException) { }
        return new ReminderTime(DateTime.UtcNow, -1, -1, -1);
    }

    [DllImport("api-ms-win-core-realtime-l1-1-1.dll", ExactSpelling = true)]
    private static extern void QueryInterruptTimePrecise(out long ticks);
    [DllImport("api-ms-win-core-realtime-l1-1-1.dll", ExactSpelling = true)]
    private static extern void QueryUnbiasedInterruptTimePrecise(out long ticks);
    [DllImport("kernel32.dll")]
    private static extern void GetSystemTimePreciseAsFileTime(out long ticks);
}

internal struct ReminderDeadline
{
    private static readonly long WindowTicks = TimeSpan.FromSeconds(2).Ticks;
    public readonly DateTime DueUtc;
    public readonly ReminderTime Anchor;

    public ReminderDeadline(DateTime dueUtc, ReminderTime anchor)
    {
        DueUtc = dueUtc;
        Anchor = anchor;
    }

    public bool IsOpen(ReminderTime now)
    {
        if (now.Utc < DueUtc || now.Utc.Ticks - DueUtc.Ticks >= WindowTicks ||
            !now.SamePowerInterval(Anchor) || !now.AgreesWithUtc(Anchor)) return false;
        long elapsedAfterDue = (now.Interrupt - Anchor.Interrupt) - (DueUtc - Anchor.Utc).Ticks;
        return elapsedAfterDue >= 0 && elapsedAfterDue < WindowTicks;
    }
}
