using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

internal sealed partial class ShuanglingDesktop
{
    private const int MaximizeTimeoutMilliseconds = 3000;
    private readonly AppWindowSwitch appWindowSwitch = new AppWindowSwitch(new WindowSystem());
    private readonly AppWindowMaximize appWindowMaximize = new AppWindowMaximize(new WindowSystem(), new WindowAutomation());
    private Task<ToolResult> pendingMaximize;

    private void RequestAppWindowSwitch() { RequestAppWindowOperation(false); }

    private void RequestAppWindowMaximize() { RequestAppWindowOperation(true); }

    private async void RequestAppWindowOperation(bool maximize)
    {
        if (launchPreviewOpen || activeLocalApp != null || socialRequest != null)
        {
            SocialStatus("请先处理当前请求。");
            return;
        }
        var run = BeginLocalApp(maximize ? "最大化已打开的应用窗口" : "切到已打开的应用");
        bool opened = false;
        try
        {
            if (maximize && pendingMaximize != null && !pendingMaximize.IsCompleted)
            {
                PublishLocalApp(run, LocalAppState.NotExecuted, "上一次最大化的系统调用仍未返回。");
                return;
            }
            IntPtr desktop = maximize ? appWindowSwitch.CurrentDesktop() : IntPtr.Zero;
            if (maximize && desktop == IntPtr.Zero)
            {
                PublishLocalApp(run, LocalAppState.NotExecuted, "无法验证当前 Windows 桌面。");
                return;
            }
            var catalog = await launchPresets.LoadAsync();
            if (!IsCurrentLocalApp(run)) return;
            var choices = await Task.Run(() => appWindowSwitch.List(catalog, desktop));
            if (!IsCurrentLocalApp(run)) return;
            if (choices.Length == 0)
            {
                string notice = catalog.Version.Length == 0 && catalog.Notices.Length > 0 ? "\n" + catalog.Notices[0] : "";
                PublishLocalApp(run, LocalAppState.NotExecuted, "没有符合本地预设的已打开窗口。" + notice);
                return;
            }
            ShowAppWindowPreview(run, catalog.Version, choices, maximize, desktop);
            opened = true;
        }
        catch (Exception)
        {
            PublishLocalApp(run, LocalAppState.Failed, maximize ? "无法读取可最大化窗口。" : "无法读取可切换窗口。");
        }
        finally { if (!opened) ReleaseLocalApp(run); }
    }

    private void ShowAppWindowPreview(LocalAppRun run, string configVersion, AppWindowSwitch.Choice[] entries,
        bool maximize, IntPtr desktop)
    {
        var window = new Window {
            Title = maximize ? "确认最大化应用窗口" : "确认切到已打开的应用", Owner = run.Owner, Width = 540,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var panel = FormPanel();
        window.Content = panel;
        panel.Children.Add(Label(maximize
            ? "请选择一个窗口。确认后仅改变所选窗口的大小，不读取文档内容，也不另外切窗或启动应用。"
            : "请选择一个窗口。确认后仅尝试将它切到前台。"));
        var choices = new ListBox { MaxHeight = 220 };
        foreach (var entry in entries) choices.Items.Add(Label(entry.Label));
        panel.Children.Add(choices);
        var buttons = new WrapPanel();
        var confirm = new Button { Content = maximize ? "确认最大化" : "确认切换", IsEnabled = false };
        buttons.Children.Add(confirm);
        buttons.Children.Add(FormButton("取消", window.Close));
        panel.Children.Add(buttons);

        BindLocalAppPreview(run, window, panel, choices, confirm, new ToolApproval(),
            index => new AgentToolCall(maximize ? "maximize_local_window" : "switch_local_window",
                new Dictionary<string, object> { { "selection", index } }),
            (index, preview, grant) => maximize
                ? MaximizeAppWindow(run, entries[index], configVersion, desktop, grant)
                : launchPresets.WithCurrentAppAsync(entries[index].Preset, configVersion, () =>
                    appWindowSwitch.Execute(entries[index], () => {
                        if (!IsCurrentLocalApp(run) || !grant.Consume()) return false;
                        run.Started = true;
                        return true;
                    })));
    }

    private async Task<ToolResult> MaximizeAppWindow(LocalAppRun run, AppWindowSwitch.Choice choice,
        string version, IntPtr desktop, ToolApproval.Grant grant)
    {
        var timer = Stopwatch.StartNew();
        // UIA stays on an MTA worker. The existing preset lease covers the last
        // native identity check and grant consumption, not a potentially blocked UIA call.
        var task = Task.Run(() => appWindowMaximize.Execute(choice.Window, desktop, changing =>
            launchPresets.WithCurrentAppAsync(choice.Preset, version, () => {
                if (timer.ElapsedMilliseconds >= MaximizeTimeoutMilliseconds) return MaximizePreflightTimeout();
                if (!IsCurrentLocalApp(run) || appWindowSwitch.CurrentDesktop() != desktop ||
                    !appWindowMaximize.IsCurrent(choice.Window, desktop))
                    return new ToolResult(ToolStatus.Denied, "窗口、桌面或确认已失效，请重新预览。");
                // The final identity check can itself run past the deadline.
                if (timer.ElapsedMilliseconds >= MaximizeTimeoutMilliseconds) return MaximizePreflightTimeout();
                if (!grant.Consume())
                    return new ToolResult(ToolStatus.Denied, "窗口、桌面或确认已失效，请重新预览。");
                if (changing) run.Started = true;
                return new ToolResult(ToolStatus.Success, "");
            }).GetAwaiter().GetResult()));
        pendingMaximize = task;
        if (await Task.WhenAny(task, Task.Delay(MaximizeTimeoutMilliseconds)) == task)
            return await task;

        // Retain the outstanding task until it returns, including when the preview
        // closes. Observe an eventual exception without publishing a late result.
        ObserveMaximizeFault(task);
        return run.Started
            ? new ToolResult(ToolStatus.ResultUnknown, "最大化系统调用未及时返回，无法确认结果。")
            : MaximizePreflightTimeout();
    }

    private static ToolResult MaximizePreflightTimeout()
    {
        return new ToolResult(ToolStatus.Denied, "等待窗口验证超时，未调用最大化。");
    }

    private static void ObserveMaximizeFault(Task task)
    {
        task.ContinueWith(fault => { var ignored = fault.Exception; },
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
    }
}
