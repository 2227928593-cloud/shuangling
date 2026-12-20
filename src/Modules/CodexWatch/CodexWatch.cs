internal enum WatchState { Unknown, Running, Waiting, Completed, Stopped, Error, Reply, Interrupted }

internal sealed class CodexWatch
{
    // A real scroll-container sample lost its last message button for 12 s.
    private long verifyUntil;
    private long? suspendedAt;
    private bool originalSeen;
    internal bool Verifying { get { return verifyUntil != 0; } }
    internal bool Expired(long now) { return Verifying && now >= verifyUntil; }

    internal void SuspendIdentity(long now)
    {
        if (Verifying && !suspendedAt.HasValue)
        {
            suspendedAt = now;
            Pause();
        }
    }

    internal bool CheckIdentity(bool matches, long now)
    {
        if (suspendedAt.HasValue)
        {
            verifyUntil += now - suspendedAt.Value;
            suspendedAt = null;
        }
        if (Expired(now)) return false;
        if (!matches)
        {
            if (!Verifying) verifyUntil = now + 16000;
            Pause();
            return false;
        }
        if (!Verifying) return true;
        if (originalSeen) verifyUntil = 0;
        originalSeen = true;
        // Observe also needs two consecutive samples, so this first match
        // only seeds a candidate. It can never publish a result on its own.
        return true;
    }
    private WatchState candidate, lastNotice;
    private bool sampled, ran;
    public WatchState State { get; private set; }
    public bool Finished { get; private set; }

    public static WatchState Classify(bool stop, bool approval, bool copy, bool readAloud, string status)
    {
        WatchState result;
        switch (status)
        {
            case "等待确认": case "等待批准": case "Waiting for approval": result = WatchState.Waiting; break;
            case "已完成": case "任务已完成": case "Completed": result = WatchState.Completed; break;
            case "已停止": case "已取消": case "Stopped": case "Canceled": result = WatchState.Stopped; break;
            case "任务失败": case "执行失败": case "发生错误": case "Failed": result = WatchState.Error; break;
            default:
                if (approval) return WatchState.Waiting;
                if (stop) return WatchState.Running;
                return copy && readAloud ? WatchState.Reply : WatchState.Unknown;
        }
        return (stop || approval) && result != WatchState.Waiting ? WatchState.Unknown : result;
    }

    public void Pause() { sampled = false; originalSeen = false; }

    public bool Observe(WatchState value)
    {
        if (Finished) return false;
        if (!sampled || candidate != value)
        {
            candidate = value;
            sampled = true;
            return false;
        }
        if (value == State) return false;
        State = value;
        if (value == WatchState.Running)
        {
            ran = true;
            lastNotice = WatchState.Unknown;
            return false;
        }
        if (value == WatchState.Interrupted) return true;
        if (value == WatchState.Unknown) return false;
        if (value != WatchState.Waiting)
        {
            if (!ran) { State = WatchState.Unknown; return false; }
            Finished = true;
        }
        if (lastNotice == value) return false;
        lastNotice = value;
        return true;
    }
}
