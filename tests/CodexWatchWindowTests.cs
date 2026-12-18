using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;

// Exercise real UIA traversal against synthetic controls only, with no desktop input.
internal static class CodexWatchWindowTests
{
    private sealed class Group : GroupBox
    {
        internal string Css;
        protected override AutomationPeer OnCreateAutomationPeer() { return new Peer(this); }

        private sealed class Peer : GroupBoxAutomationPeer
        {
            public Peer(Group owner) : base(owner) { }
            protected override string GetClassNameCore() { return ((Group)Owner).Css; }
        }
    }

    private sealed class Bar : System.Windows.Controls.Primitives.StatusBar
    {
        protected override AutomationPeer OnCreateAutomationPeer() { return new Peer(this); }
        private sealed class Peer : StatusBarAutomationPeer
        {
            public Peer(Bar owner) : base(owner) { }
            protected override string GetClassNameCore() { return "line-test"; }
        }
    }

    internal sealed class FixtureWindows : WindowSystem
    {
        public AppWindow Target;
        public volatile bool Delay;
        public int WorkerReads;
        internal override IntPtr Foreground() { return Target.Handle; }
        internal override AppWindow Read(IntPtr handle)
        {
            if (Thread.CurrentThread.IsThreadPoolThread)
            {
                Interlocked.Increment(ref WorkerReads);
                if (Delay) Thread.Sleep(3500);
            }
            return Target.Handle == handle ? Target : null;
        }
        internal override bool RequestForeground(IntPtr handle) { throw new Exception("Unexpected focus request"); }
    }

    private static Button ActionButton(string label)
    {
        var item = new Button { Content = label };
        AutomationProperties.SetName(item, label);
        return item;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        var app = new Application();
        var children = new StackPanel();
        var bar = new Bar();
        var stop = ActionButton("停止");
        var permit = ActionButton("允许一次");
        var deny = ActionButton("拒绝");
        var copy = ActionButton("复制");
        var aloud = ActionButton("朗读");
        var oldActions = new StackPanel();
        oldActions.Children.Add(ActionButton("允许一次"));
        oldActions.Children.Add(ActionButton("拒绝"));
        children.Children.Add(oldActions);
        children.Children.Add(ActionButton("复制消息"));
        children.Children.Add(new TextBlock { Text = "任务失败" });
        children.Children.Add(bar);
        children.Children.Add(new Group { Css = "contents", Content = stop });
        var choices = new StackPanel();
        choices.Children.Add(permit);
        choices.Children.Add(deny);
        children.Children.Add(choices);
        children.Children.Add(copy);
        children.Children.Add(aloud);
        permit.Visibility = deny.Visibility = copy.Visibility = aloud.Visibility = Visibility.Collapsed;
        var window = new Window { Content = new Group { Css = "scrollContainer-test", Content = children },
            ShowActivated = false, ShowInTaskbar = false, Opacity = 0, Width = 400, Height = 420 };
        var windows = new FixtureWindows();
        int result = 1;
        window.ContentRendered += async delegate {
            var handle = new WindowInteropHelper(window).Handle;
            var target = new AppWindow(handle, (uint)Process.GetCurrentProcess().Id, 2, 3, 4, @"C:\fixture\ChatGPT.exe");
            windows.Target = target;
            try
            {
                var pet = new ShuanglingDesktop(windows);
                await pet.CheckWatchTick(windows);
                await pet.CheckIdentityRecovery(children, bar, stop);
                if (Array.IndexOf(args, "--soak") >= 0) await pet.CheckWatchDuration(windows);
                string key = null;
                foreach (var expected in new[] { WatchState.Running, WatchState.Waiting, WatchState.Unknown,
                    WatchState.Completed, WatchState.Stopped, WatchState.Error, WatchState.Reply })
                {
                    stop.Visibility = expected == WatchState.Running || expected == WatchState.Waiting ? Visibility.Visible : Visibility.Collapsed;
                    permit.Visibility = deny.Visibility = expected == WatchState.Waiting ? Visibility.Visible : Visibility.Collapsed;
                    copy.Visibility = aloud.Visibility = expected == WatchState.Reply ? Visibility.Visible : Visibility.Collapsed;
                    AutomationProperties.SetName(bar, expected == WatchState.Completed ? "已完成" :
                        expected == WatchState.Stopped ? "已停止" : expected == WatchState.Error ? "任务失败" : "");
                    window.UpdateLayout();
                    var sample = await Task.Run(() => CodexWatchReader.Read(windows, target, CancellationToken.None));
                    if (sample == null || sample.State != expected)
                        throw new Exception("Expected " + expected + ", got " + (sample == null ? "null" : sample.State.ToString()));
                    if (key != null && sample.TaskId != key) throw new Exception("Unstable turn");
                    key = sample.TaskId;
                }
                var original = new System.Collections.Generic.Dictionary<string, string>();
                var replaced = new System.Collections.Generic.Dictionary<string, string>();
                var added = new System.Collections.Generic.Dictionary<string, string>();
                await Task.Run(() => CodexWatchReader.Inspect(windows, target, CancellationToken.None, original));
                children.Children.RemoveAt(1);
                children.Children.Insert(1, ActionButton("复制消息"));
                window.UpdateLayout();
                var rebuilt = await Task.Run(() => CodexWatchReader.Inspect(windows, target, CancellationToken.None, replaced));
                if (rebuilt == null || rebuilt.TaskId == key || original["anchor"] == replaced["anchor"] ||
                    original["area"] != replaced["area"] || original["count"] != replaced["count"])
                    throw new Exception("Button replacement not isolated");
                children.Children.Add(ActionButton("复制消息"));
                window.UpdateLayout();
                var next = await Task.Run(() => CodexWatchReader.Inspect(windows, target, CancellationToken.None, added));
                if (next == null || next.TaskId == rebuilt.TaskId || next.State != WatchState.Unknown ||
                    added["count"] != "2" || !added["buttons"].StartsWith(replaced["anchor"] + "/"))
                    throw new Exception("Stale turn");
                Console.WriteLine("PASS trace distinguishes button replacement and append");
                windows.Target = new AppWindow(handle, target.ProcessId, 2, 3, 5, target.Path);
                if (CodexWatchReader.Read(windows, target, CancellationToken.None) != null) throw new Exception("Reused HWND");
                result = 0;
                Console.WriteLine("PASS synthetic UIA states, old approvals, body isolation, turn and process changes");
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally { app.Shutdown(); }
        };
        app.Run(window);
        return result;
    }
}

// Compiled only in this fixture. Keep the real dispatcher and UIA reader.
internal sealed partial class ShuanglingDesktop
{
    internal ShuanglingDesktop(WindowSystem windows) : this()
    {
        timer.Stop();
        watchWindows = windows;
    }

    private async Task AwaitWatchRead()
    {
        var elapsed = Stopwatch.StartNew();
        while (watchBusy && elapsed.ElapsedMilliseconds < 5000) await Task.Delay(20);
        if (watchBusy) throw new Exception("Worker did not drain");
    }

    internal async Task CheckWatchDuration(CodexWatchWindowTests.FixtureWindows windows)
    {
        StartWatch();
        var elapsed = Stopwatch.StartNew();
        long previous = 0, largestGap = 0;
        int initial = windows.WorkerReads;
        while (elapsed.Elapsed < TimeSpan.FromMinutes(30))
        {
            long now = elapsed.ElapsedMilliseconds;
            largestGap = Math.Max(largestGap, now - previous);
            previous = now;
            WatchTick(clock.ElapsedMilliseconds);
            if (watch == null || (now > 10000 && watch.State != WatchState.Running))
                throw new Exception("Unexpected state during soak");
            await Task.Delay(26);
        }
        await AwaitWatchRead();
        int reads = windows.WorkerReads - initial;
        if (reads < 1700 || reads > 1800 || largestGap > 1000) throw new Exception("Check cadence or responsiveness");
        EndWatch("", false);
        Console.WriteLine("PASS 30 min synthetic WPF, window checks " + reads + ", max dispatcher gap ms " + largestGap);
    }

    internal async Task CheckIdentityRecovery(System.Windows.Controls.StackPanel children,
        System.Windows.Controls.Primitives.StatusBar bar, System.Windows.Controls.Button stop)
    {
        StartWatch();
        WatchTick(watchNext);
        await AwaitWatchRead();
        WatchTick(watchNext);
        await AwaitWatchRead();
        string original = watchTask;
        if (original == null) throw new Exception("No baseline");
        var other = new System.Windows.Controls.Button { Content = "复制消息" };
        AutomationProperties.SetName(other, "复制消息");
        children.Children.Insert(2, other);
        stop.Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(bar, "已完成");
        children.UpdateLayout();
        for (int i = 0; i < 3; i++)
        {
            WatchTick(watchNext);
            await AwaitWatchRead();
            if (watchTask != original || !watch.Verifying || watch.Finished) throw new Exception("Foreign completion");
        }
        children.Children.Remove(other);
        children.UpdateLayout();
        WatchTick(watchNext);
        await AwaitWatchRead();
        if (watchTask != original || !watch.Verifying) throw new Exception("Early recovery");
        WatchTick(watchNext);
        await AwaitWatchRead();
        if (watch != null || !watchMessage.Contains("已完成")) throw new Exception("Recovery failed");
        stop.Visibility = Visibility.Visible;
        AutomationProperties.SetName(bar, "");
        children.UpdateLayout();
        Console.WriteLine("PASS WPF suppresses foreign results and recovers original after two reads");
    }

    internal async Task CheckWatchTick(CodexWatchWindowTests.FixtureWindows windows)
    {
        StartWatch();
        long due = watchNext;
        WatchTick(due - 1);
        if (watchBusy || watchWindow != null) throw new Exception("Bound too early");
        WatchTick(due);
        await AwaitWatchRead();
        WatchTick(due + 2000);
        await AwaitWatchRead();
        if (watch == null || watch.State != WatchState.Running) throw new Exception("Live UIA binding");
        int reads = windows.WorkerReads;
        companion.Quiet = true;
        WatchTick(due + 4000);
        companion.Quiet = false;
        lifeSleeping = true;
        WatchTick(due + 6000);
        lifeSleeping = false;
        if (!watchPaused || reads != windows.WorkerReads) throw new Exception("Pause failed");
        windows.Delay = true;
        WatchTick(due + 8000);
        WatchTick(due + 10000);
        await Task.Delay(3200);
        if (watch != null || windows.WorkerReads != reads + 1 || !watchMessage.Contains("超时"))
            throw new Exception("Timeout or overlapping read");
        windows.Delay = false;
        await AwaitWatchRead();
        if (watchTask != null || watchWindow != null) throw new Exception("Late result accepted");
        Console.WriteLine("PASS WPF binding, pause, single worker, timeout and late result");
    }
}
