using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

internal sealed class AppWindow
{
    public readonly IntPtr Handle;
    public readonly uint ProcessId, ThreadId, SessionId;
    public readonly long StartedAt;
    public readonly string Path;

    public AppWindow(IntPtr handle, uint processId, uint threadId, uint sessionId, long startedAt, string path)
    {
        Handle = handle;
        ProcessId = processId;
        ThreadId = threadId;
        SessionId = sessionId;
        StartedAt = startedAt;
        Path = path;
    }

    public bool Matches(AppWindow current)
    {
        return current != null && Handle == current.Handle && ProcessId == current.ProcessId &&
            ThreadId == current.ThreadId && SessionId == current.SessionId && StartedAt == current.StartedAt &&
            String.Equals(Path, current.Path, StringComparison.OrdinalIgnoreCase);
    }
}

internal sealed class AppWindowSwitch
{
    private readonly WindowSystem windows;

    public AppWindowSwitch(WindowSystem windows) { this.windows = windows; }

    public sealed class Choice
    {
        public readonly LaunchPresets.Preset Preset;
        public readonly AppWindow Window;
        public string Label { get; private set; }

        public Choice(LaunchPresets.Preset preset, AppWindow window)
        {
            Preset = preset;
            Window = window;
            Label = preset.Name;
        }

        public void Distinguish(int number, string title)
        {
            Label += " · 窗口 " + number + (title.Length == 0 ? "" : "\n" + title);
        }
    }

    public IntPtr CurrentDesktop() { return windows.CurrentDesktop(); }

    public Choice[] List(LaunchPresets.Catalog catalog, IntPtr desktop = default(IntPtr))
    {
        var apps = catalog.Entries.Where(entry => entry.Tool == LaunchPresets.OpenApp).ToArray();
        var choices = new List<Choice>();
        if (apps.Length == 0) return choices.ToArray();
        foreach (IntPtr handle in desktop == IntPtr.Zero ? windows.TopLevel() : windows.OnDesktop(desktop))
        {
            AppWindow window = windows.Read(handle);
            if (window == null || (desktop != IntPtr.Zero && !windows.IsExternal(window))) continue;
            var preset = Array.Find(apps, app => String.Equals(app.Target, window.Path, StringComparison.OrdinalIgnoreCase));
            if (preset != null) choices.Add(new Choice(preset, window));
        }
        foreach (var group in choices.GroupBy(choice => choice.Preset.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Count() < 2) continue;
            int number = 0;
            foreach (Choice choice in group)
            {
                // Captions are read only for eligible windows that need disambiguation.
                string title = new string(windows.Caption(choice.Window).Where(ch => !Char.IsControl(ch) &&
                    Char.GetUnicodeCategory(ch) != UnicodeCategory.Format).ToArray()).Trim();
                choice.Distinguish(++number, title);
            }
        }
        return choices.ToArray();
    }

    public ToolResult Execute(Choice choice, Func<bool> approve)
    {
        IntPtr handle = choice.Window.Handle;
        if (!choice.Window.Matches(windows.Read(handle)) || !approve())
            return new ToolResult(ToolStatus.Denied, "窗口或确认已失效，请重新预览。");

        if (!windows.RequestForeground(handle))
            return new ToolResult(ToolStatus.Failed, "Windows 拒绝前置目标窗口，未确认切换。");
        if (windows.Foreground() == handle && choice.Window.Matches(windows.Read(handle)))
            return new ToolResult(ToolStatus.Success, "已确认目标窗口处于前台。");
        return new ToolResult(ToolStatus.ResultUnknown, "已请求切换，但无法确认目标窗口处于前台。");
    }
}

internal class WindowSystem
{
    private const uint QueryProcess = 0x1000, Synchronize = 0x00100000;
    private const uint WaitTimeout = 258;
    private const int Cloaked = 14, TokenStatistics = 10;
    private const uint TokenQuery = 8;

    private static readonly Lazy<long?> LocalLogon = new Lazy<long?>(delegate {
        using (var process = OpenProcess(QueryProcess, false, GetCurrentProcessId()))
            return process.IsInvalid ? null : ReadLogon(process);
    });

    internal virtual IntPtr[] TopLevel()
    {
        var windows = new List<IntPtr>();
        if (!EnumWindows((window, _) => { windows.Add(window); return true; }, IntPtr.Zero))
            return new IntPtr[0];
        return windows.ToArray();
    }

    internal virtual IntPtr CurrentDesktop() { return GetThreadDesktop(GetCurrentThreadId()); }

    internal virtual IntPtr[] OnDesktop(IntPtr desktop)
    {
        var windows = new List<IntPtr>();
        if (desktop == IntPtr.Zero || !EnumDesktopWindows(desktop, (window, _) => { windows.Add(window); return true; }, IntPtr.Zero))
            return new IntPtr[0];
        return windows.ToArray();
    }

    internal virtual bool IsExternal(AppWindow window) { return window.ProcessId != GetCurrentProcessId(); }

    internal virtual bool Maximized(IntPtr window) { return IsZoomed(window); }

    internal virtual AppWindow Read(IntPtr window)
    {
        uint pid, session, localSession;
        uint thread = GetWindowThreadProcessId(window, out pid);
        if (thread == 0 || !Eligible(window) || !ProcessIdToSessionId(pid, out session) ||
            !ProcessIdToSessionId(GetCurrentProcessId(), out localSession) || session != localSession)
            return null;

        using (var process = OpenProcess(QueryProcess | Synchronize, false, pid))
        {
            if (process.IsInvalid) return null;
            long? logon = ReadLogon(process);
            if (!logon.HasValue || logon != LocalLogon.Value) return null;
            long created, exited, kernel, user;
            var path = new StringBuilder(32768);
            int length = path.Capacity;
            if (!GetProcessTimes(process, out created, out exited, out kernel, out user) || created <= 0 ||
                !QueryFullProcessImageName(process, 0, path, ref length) || length <= 0 ||
                WaitForSingleObject(process, 0) != WaitTimeout)
                return null;
            uint owner;
            if (GetWindowThreadProcessId(window, out owner) != thread || owner != pid || !Eligible(window)) return null;
            return new AppWindow(window, pid, thread, session, created, path.ToString());
        }
    }

    private static long? ReadLogon(SafeProcessHandle process)
    {
        SafeAccessTokenHandle token;
        if (!OpenProcessToken(process, TokenQuery, out token)) return null;
        using (token)
        {
            TokenStats statistics;
            int length;
            return GetTokenInformation(token, TokenStatistics, out statistics, Marshal.SizeOf(typeof(TokenStats)),
                out length) ? (long?)statistics.AuthenticationId : null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenStats
    {
        public long TokenId, AuthenticationId, ExpirationTime;
        public int TokenType, ImpersonationLevel, DynamicCharged, DynamicAvailable, GroupCount, PrivilegeCount;
        public long ModifiedId;
    }

    private static bool Eligible(IntPtr window)
    {
        int cloaked;
        return GetAncestor(window, 2) == window && IsWindowVisible(window) && !IsIconic(window) &&
            DwmGetWindowAttribute(window, Cloaked, out cloaked, sizeof(int)) == 0 && cloaked == 0;
    }

    internal virtual string Caption(AppWindow window)
    {
        if (!window.Matches(Read(window.Handle))) return "";
        var label = new StringBuilder(121);
        GetWindowText(window.Handle, label, label.Capacity);
        return label.ToString();
    }

    internal virtual bool RequestForeground(IntPtr window) { return SetForegroundWindow(window); }
    internal virtual IntPtr Foreground() { return GetForegroundWindow(); }

    private delegate bool WindowCallback(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumDesktopWindows(IntPtr desktop, WindowCallback callback, IntPtr data);
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint threadId);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int capacity);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int kind, out int value, int bytes);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
    [DllImport("kernel32.dll")] private static extern bool ProcessIdToSessionId(uint processId, out uint session);
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint processId);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(SafeProcessHandle process, out long created,
        out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(
        SafeProcessHandle process, int flags, StringBuilder path, ref int length);
    [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(SafeProcessHandle process, uint access,
        out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll")] private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind,
        out TokenStats stats, int size, out int length);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);
}
