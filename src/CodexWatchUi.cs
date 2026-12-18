using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

internal sealed partial class ShuanglingDesktop
{
    private readonly WindowSystem watchWindows = new WindowSystem();
    private CodexWatch watch;
    private AppWindow watchWindow;
    private string watchTask, watchMessage = "未监测";
    private long watchNext;
    private CancellationTokenSource watchRead;
    private bool watchPaused, watchBusy, watchMissed;

    private bool WatchBlocked
    {
        get { return taskManager.Halted || CompanionQuiet || lifeSleeping || identities == null || identities.Data.Quiet; }
    }

    private void AddWatchMenu(MenuItem ai)
    {
        var menu = Entry(ai, "任务监测", null);
        Entry(menu, "监测本地 Codex 轮次…", ChooseTurnProject);
        Entry(menu, "开始监测 Codex · 4 秒后绑定前台", StartWatch);
        Entry(menu, "查看当前监测状态", () => Say(watchPaused ? "监测已暂停" : watchMessage, Inspect, false));
        Entry(menu, "返回目标窗口", ReturnToWatch);
        Entry(menu, "停止监测", () => EndWatch("已停止监测。", true));
    }

    private void StartWatch()
    {
        if (WatchBlocked) { Say("请先解除勿扰、专注、睡眠或急停。", Inspect, false); return; }
        if (watchBusy && watch == null) { Say("上次读取尚未退出，请稍后再试。", Inspect, false); return; }
        if (watch != null || turnWorker != null) { Say("已有监测，请先停止再重新绑定。", Inspect, false); return; }
        watch = new CodexWatch();
        watchWindow = null;
        watchTask = null;
        watchNext = clock.ElapsedMilliseconds + 4000;
        watchMessage = "请在 4 秒内切到正在执行任务的 Codex 窗口。";
        Say(watchMessage, Inspect, false);
    }

    private void EndWatch(string message, bool notify, bool keepWindow = false)
    {
        StopTurnWorker();
        if (watchRead != null) watchRead.Cancel();
        watch = null;
        watchMissed = false;
        watchPaused = false;
        watchTask = null;
        if (!keepWindow) watchWindow = null;
        watchMessage = message;
        if (notify) Say(message, Inspect, false);
    }

    private void ReturnToWatch()
    {
        var target = watchWindow;
        if (target == null || !target.Matches(watchWindows.Read(target.Handle)))
        {
            Say("目标窗口不可用，请先还原窗口或重新绑定。", Inspect, false);
            return;
        }
        if (!watchWindows.RequestForeground(target.Handle) || watchWindows.Foreground() != target.Handle ||
            !target.Matches(watchWindows.Read(target.Handle)))
            Say("未能确认切回目标窗口。", Inspect, false);
    }

    private static string WatchText(WatchState value)
    {
        switch (value)
        {
            case WatchState.Running: return "Codex 正在执行，我会继续留意。";
            case WatchState.Waiting: return "Codex 正在等待你确认操作。";
            case WatchState.Completed: return "Codex 显示任务已完成，请查看结果。";
            case WatchState.Reply: return "Codex 有了新回复，结果还需要你核对。";
            case WatchState.Error: return "Codex 报告了错误，请查看。";
            case WatchState.Stopped: return "Codex 任务已停止。";
            case WatchState.Interrupted: return "暂时读不到任务状态，正在重试。";
            default: return "Codex 状态未知，暂时无法确认结果。";
        }
    }

    private void WatchSample(WatchState sample)
    {
        bool notify = watch.Observe(sample);
        if (watch.Verifying) return;
        watchMessage = WatchText(watch.State);
        if (watch.Finished) EndWatch(watchMessage, notify, true);
        else if (notify) Say(watchMessage, Inspect, false);
    }

    private async void WatchTick(long now)
    {
        if (turnWorker != null) { TurnTick(now); return; }
        if (watch == null) return;
        if (WatchBlocked)
        {
            if (watchWindow == null) { EndWatch("绑定已取消，请重新开始。", false); return; }
            if (!watchPaused)
            {
                watchPaused = true;
                watchMissed = false;
                watch.SuspendIdentity(now);
                watch.Pause();
                if (watchRead != null) watchRead.Cancel();
            }
            return;
        }
        watchPaused = false;
        if (now < watchNext || watchBusy) return;
        watchNext = now + 2000;
        if (watchWindow == null)
        {
            watchWindow = watchWindows.Read(watchWindows.Foreground());
            if (!CodexWatchReader.Supported(watchWindow))
            {
                EndWatch("前台不是 Codex 或 ChatGPT，请重新开始。", true);
                return;
            }
        }
        var target = watchWindow;
        if (IsIconic(target.Handle))
        {
            watch.SuspendIdentity(now);
            if (watchTask == null) EndWatch("绑定已中断，请先还原窗口。", true);
            else WatchSample(WatchState.Interrupted);
            return;
        }
        if (!target.Matches(watchWindows.Read(target.Handle)))
        {
            EndWatch("目标窗口已关闭或身份变化，监测结束。", true);
            return;
        }
        var session = watch;
        watchBusy = true;
        using (var cts = watchRead = new CancellationTokenSource())
        {
            try
            {
                var read = Task.Run(() => {
                    try { return CodexWatchReader.Read(watchWindows, target, cts.Token); }
                    catch (Exception) { return null; }
                });
                if (await Task.WhenAny(read, Task.Delay(3000)) != read)
                {
                    if (session == watch && !WatchBlocked && !cts.IsCancellationRequested)
                    {
                        EndWatch("读取超时，监测已停止，请稍后重新绑定。", true);
                    }
                    cts.Cancel();
                    // Keep the single worker slot until a blocked provider really returns.
                    await read;
                    return;
                }
                var sample = await read;
                if (session != watch || WatchBlocked || cts.IsCancellationRequested) return;
                AcceptWatchSample(sample == null ? null : sample.TaskId, sample == null ? WatchState.Unknown : sample.State);
            }
            finally { watchRead = null; watchBusy = false; }
        }
    }

    private void AcceptWatchSample(string key, WatchState state)
    {
        if (watch == null || WatchBlocked) return;
        if (watchTask != null)
        {
            long now = clock.ElapsedMilliseconds;
            if (!watch.CheckIdentity(key == watchTask, now))
            {
                if (watch.Expired(now)) EndWatch("无法确认原任务，已停止监测，请重新绑定。", true);
                else watchMessage = "正在核对原任务，暂不提醒。";
                return;
            }
        }
        else if (String.IsNullOrEmpty(key))
        {
            if (watchMissed) EndWatch("无法确认任务标识，请打开执行中的会话并重新绑定。", true);
            else
            {
                watchMissed = true;
                watch.Pause();
                watchMessage = "正在重新核对任务标识。";
            }
            return;
        }
        watchMissed = false;
        if (watchTask == null)
        {
            if (state != WatchState.Running)
            {
                EndWatch("尚未识别到执行中的任务，请在执行时重新绑定。", true);
                return;
            }
            watchTask = key;
            Say("已绑定 Codex，我会留意这个任务。", Inspect, false);
        }
        WatchSample(state);
    }
}
