using System;

internal static class CodexWatchTests
{
    static void Check(bool ok, string name) { if (!ok) throw new Exception(name); }

    static void Main()
    {
        var transient = new CodexWatch();
        transient.Observe(WatchState.Running);
        transient.Observe(WatchState.Running);
        transient.Observe(WatchState.Completed);
        for (int t = 0; t < 12000; t += 2000)
            Check(!transient.CheckIdentity(false, t), "foreign task must be ignored");
        Check(transient.CheckIdentity(true, 12045) && !transient.Observe(WatchState.Completed)
            && transient.Verifying, "single match cannot complete");
        Check(transient.CheckIdentity(true, 14060) && transient.Observe(WatchState.Completed)
            && !transient.Verifying, "recovered original task");
        var stale = new CodexWatch();
        stale.CheckIdentity(false, 500);
        stale.CheckIdentity(true, 2500);
        stale.CheckIdentity(false, 4500);
        stale.CheckIdentity(true, 14500);
        Check(stale.Verifying && !stale.CheckIdentity(true, 16500) && stale.Expired(16500), "fixed deadline");
        var minimized = new CodexWatch();
        minimized.CheckIdentity(false, 212770);
        minimized.SuspendIdentity(214777);
        minimized.SuspendIdentity(216777);
        Check(minimized.CheckIdentity(true, 341000) && minimized.Verifying, "minimized time used deadline");
        Check(minimized.CheckIdentity(true, 343000) && !minimized.Verifying, "restore with two matches");
        minimized.CheckIdentity(false, 350000);
        minimized.SuspendIdentity(364000);
        Check(!minimized.CheckIdentity(false, 480000) && minimized.Expired(482000), "pause reset remaining time");
        foreach (WatchState end in new[] { WatchState.Completed, WatchState.Error, WatchState.Stopped, WatchState.Reply })
        {
            var watch = new CodexWatch();
            Check(!watch.Observe(end) && !watch.Observe(end) && !watch.Finished, "no running baseline");
            Check(!watch.Observe(WatchState.Running) && !watch.Observe(end), "transient running");
            watch.Observe(WatchState.Running);
            watch.Observe(WatchState.Running);
            Check(!watch.Observe(WatchState.Waiting) && watch.Observe(WatchState.Waiting), "stable approval");
            Check(!watch.Observe(WatchState.Waiting), "repeat");
            watch.Observe(WatchState.Unknown);
            watch.Observe(WatchState.Unknown);
            watch.Observe(WatchState.Waiting);
            Check(!watch.Observe(WatchState.Waiting), "unreadable is not resumed");
            watch.Observe(WatchState.Running);
            watch.Observe(WatchState.Running);
            watch.Observe(WatchState.Waiting);
            Check(watch.Observe(WatchState.Waiting), "second approval");
            watch.Observe(end);
            watch.Pause();
            Check(!watch.Observe(end) && watch.Observe(end) && watch.Finished, "resume and verify");
            Check(!watch.Observe(end), "single notification");
        }
        var paused = new CodexWatch();
        for (int i = 0; i < 900; i++)
            Check(!paused.Observe(WatchState.Running) && !paused.Finished, "steady state");
        paused.Observe(WatchState.Running);
        paused.Observe(WatchState.Running);
        Check(!paused.Observe(WatchState.Interrupted) && paused.Observe(WatchState.Interrupted), "loss");
        Check(!paused.Finished && !paused.Observe(WatchState.Interrupted), "loss is not completion");
        Check(CodexWatch.Classify(false, false, false, false, null) == WatchState.Unknown, "missing stop");
        Check(CodexWatch.Classify(true, false, false, false, "已完成") == WatchState.Unknown, "conflict");
        Check(CodexWatch.Classify(true, true, false, false, null) == WatchState.Waiting, "approval");
        Check(CodexWatch.Classify(false, false, true, true, null) == WatchState.Reply, "reply is not success");
        Check(CodexWatch.Classify(false, false, false, false, "任务失败") == WatchState.Error, "error");
        Check(CodexWatch.Classify(false, false, false, false, "已停止") == WatchState.Stopped, "cancel");
        Check(CodexWatch.Classify(false, false, false, false, "已完成") == WatchState.Completed, "complete");
        Console.WriteLine("Codex watch state tests passed");
    }
}
