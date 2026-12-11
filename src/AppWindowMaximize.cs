using System;
using System.Linq;
using System.Threading;
using System.Windows.Automation;

internal sealed class AppWindowMaximize
{
    private readonly WindowSystem windows;
    private readonly WindowAutomation automation;

    public AppWindowMaximize(WindowSystem windows, WindowAutomation automation)
    {
        this.windows = windows;
        this.automation = automation;
    }

    public bool IsCurrent(AppWindow expected, IntPtr desktop)
    {
        return desktop != IntPtr.Zero && windows.IsExternal(expected) &&
            windows.OnDesktop(desktop).Contains(expected.Handle) && expected.Matches(windows.Read(expected.Handle));
    }

    public ToolResult Execute(AppWindow expected, IntPtr desktop, Func<bool, ToolResult> authorize)
    {
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.MTA)
            return Unavailable();
        AutomationWindow target;
        try
        {
            if (!IsCurrent(expected, desktop)) return Stale();
            target = automation.Inspect(expected);
            if (target == null || !IsCurrent(expected, desktop)) return Stale();
        }
        catch (Exception) { return Unavailable(); }

        if (!target.Maximized && target.Maximize == null)
            return new ToolResult(ToolStatus.Denied, "所选窗口不支持最大化。");

        var permission = authorize(!target.Maximized);
        if (permission.Status != ToolStatus.Success) return permission;
        if (target.Maximized)
            return ObserveMaximized(expected, desktop, target)
                ? new ToolResult(ToolStatus.NoChange, "所选窗口已经最大化，无需操作。") : Unavailable();

        // The worker can resume later than the dispatcher grant. Re-check the
        // same native target immediately before invoking its bound UIA pattern.
        try { if (!IsCurrent(expected, desktop)) return Stale(); }
        catch (Exception) { return Unavailable(); }

        try { target.Maximize(); }
        catch (InvalidOperationException)
        { return new ToolResult(ToolStatus.Failed, "Windows UI Automation 拒绝了最大化请求。"); }
        catch (UnauthorizedAccessException)
        { return new ToolResult(ToolStatus.Failed, "Windows 不允许最大化所选窗口。"); }
        catch (Exception) { return Unknown(); }

        return ObserveMaximized(expected, desktop, target)
            ? new ToolResult(ToolStatus.Success, "已确认所选窗口处于最大化状态。") : Unknown();
    }

    private bool ObserveMaximized(AppWindow expected, IntPtr desktop, AutomationWindow target)
    {
        try
        {
            if (IsCurrent(expected, desktop))
            {
                var observed = automation.Inspect(expected);
                if (observed != null && observed.Maximized && observed.RuntimeId.SequenceEqual(target.RuntimeId) &&
                    IsCurrent(expected, desktop) && windows.Maximized(expected.Handle))
                    return true;
            }
        }
        catch (Exception) { }
        return false;
    }

    private static ToolResult Stale()
    { return new ToolResult(ToolStatus.Denied, "窗口已关闭、身份已变化或无法核对，请重新预览。"); }

    private static ToolResult Unavailable()
    { return new ToolResult(ToolStatus.Denied, "无法验证所选窗口的 UI Automation 状态。"); }

    private static ToolResult Unknown()
    { return new ToolResult(ToolStatus.ResultUnknown, "已调用最大化，但无法确认原窗口处于最大化状态。"); }
}

internal sealed class AutomationWindow
{
    public readonly int[] RuntimeId;
    public readonly bool Maximized;
    public readonly Action Maximize;

    public AutomationWindow(int[] runtimeId, bool maximized, Action maximize)
    {
        RuntimeId = runtimeId;
        Maximized = maximized;
        Maximize = maximize;
    }
}

internal class WindowAutomation
{
    internal virtual AutomationWindow Inspect(AppWindow window)
    {
        var element = AutomationElement.FromHandle(window.Handle);
        if (element == null) return null;

        var identity = element.Current;
        if (new IntPtr(identity.NativeWindowHandle) != window.Handle || identity.ProcessId != window.ProcessId ||
            identity.ControlType != ControlType.Window) return null;

        int[] runtimeId = element.GetRuntimeId();
        if (runtimeId == null || runtimeId.Length == 0) return null;

        object value;
        if (!element.TryGetCurrentPattern(WindowPattern.Pattern, out value))
            return new AutomationWindow(runtimeId, false, null);
        var pattern = (WindowPattern)value;
        var state = pattern.Current;
        Action maximize = state.CanMaximize ? (Action)(() => pattern.SetWindowVisualState(WindowVisualState.Maximized)) : null;
        return new AutomationWindow(runtimeId, state.WindowVisualState == WindowVisualState.Maximized, maximize);
    }
}
