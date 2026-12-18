using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal partial class DesktopActions
{
    private const uint MOUSEEVENTF_WHEEL = 0x0800;
    private const int SW_MINIMIZE = 6;
    private const int SW_RESTORE = 9;
    private const uint WM_CLOSE = 0x0010;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    protected virtual DesktopActionOutcome ExecuteReadClipboard()
    {
        if (!Clipboard.ContainsText())
            return new DesktopActionOutcome(true, "当前剪贴板中没有文本内容。");
        string text = Clipboard.GetText() ?? "";
        if (text.Length == 0)
            return new DesktopActionOutcome(true, "当前剪贴板文本为空。");
        bool truncated = text.Length > 4000;
        string body = truncated ? text.Substring(0, 4000) + "\n…（已截断，共 " + text.Length + " 字符）" : text;
        return new DesktopActionOutcome(true, "剪贴板文本（" + text.Length + " 字符）：\n" + body, facts: truncated ? null : new[] { text });
    }

    protected virtual DesktopActionOutcome ExecuteWriteClipboard(string text)
    {
        if (text == null) text = "";
        if (text.Length > 20000)
            return new DesktopActionOutcome(false, "写入剪贴板的文本超过 20000 字符上限。");
        Clipboard.SetText(text);
        return new DesktopActionOutcome(true, "已将 " + text.Length + " 个字符写入剪贴板。");
    }

    protected virtual DesktopActionOutcome ExecuteMouseScroll(int lines, int x, int y)
    {
        if (lines == 0)
            return new DesktopActionOutcome(false, "mouse_scroll 的滚动行数 lines 不能为 0（正数向上，负数向下）。");
        int clamped = Math.Max(-20, Math.Min(20, lines));
        if (x >= 0 && y >= 0)
        {
            var virtualBounds = SystemInformation.VirtualScreen;
            if (x < virtualBounds.Left || y < virtualBounds.Top || x >= virtualBounds.Right || y >= virtualBounds.Bottom)
                return new DesktopActionOutcome(false, "滚轮目标坐标 (" + x + "," + y + ") 超出屏幕范围。");
            SetCursorPos(x, y);
            Thread.Sleep(25);
        }

        int wheelDelta = clamped * 120;
        var inputs = new INPUT[1];
        inputs[0].type = INPUT_MOUSE;
        inputs[0].u.mi.dwFlags = MOUSEEVENTF_WHEEL;
        inputs[0].u.mi.mouseData = unchecked((uint)wheelDelta);
        SendInput(1, inputs, Marshal.SizeOf(typeof(INPUT)));
        return new DesktopActionOutcome(true, "已向" + (clamped > 0 ? "上" : "下") + "滚动 " + Math.Abs(clamped) + " 格。");
    }

    protected virtual DesktopActionOutcome ExecuteWindowState(string query, string state)
    {
        string mode = (state ?? "").Trim().ToLowerInvariant();
        if (mode != "minimize" && mode != "restore" && mode != "snap_left" && mode != "snap_right" && mode != "close")
            return new DesktopActionOutcome(false, "不支持的窗口状态：" + state + "（支持 minimize/restore/snap_left/snap_right/close）。");

        var matched = FindExternalWindow(query);
        if (matched == null)
            return new DesktopActionOutcome(false, "未找到匹配「" + query + "」的外部可见窗口。");

        string caption = DesktopPerception.CleanText(windows.Caption(matched), 80);
        if (mode == "minimize")
        {
            ShowWindow(matched.Handle, SW_MINIMIZE);
            return new DesktopActionOutcome(true, "已最小化窗口：" + caption);
        }
        if (mode == "restore")
        {
            ShowWindow(matched.Handle, SW_RESTORE);
            return new DesktopActionOutcome(true, "已还原窗口：" + caption);
        }
        if (mode == "close")
        {
            PostMessage(matched.Handle, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            return new DesktopActionOutcome(true, "已向窗口发送温和关闭请求：" + caption);
        }

        // snap_left / snap_right
        ShowWindow(matched.Handle, SW_RESTORE);
        Thread.Sleep(60);
        RECT rect;
        Rectangle workArea = Screen.PrimaryScreen != null ? Screen.PrimaryScreen.WorkingArea : new Rectangle(0, 0, 1280, 720);
        if (GetWindowRect(matched.Handle, out rect))
        {
            var winRect = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            var screen = Screen.FromRectangle(winRect);
            if (screen != null && screen.WorkingArea.Width > 0)
                workArea = screen.WorkingArea;
        }

        int halfW = Math.Max(300, workArea.Width / 2);
        int targetX = mode == "snap_left" ? workArea.Left : workArea.Left + halfW;
        int targetW = mode == "snap_left" ? halfW : (workArea.Width - halfW);
        bool moved = SetWindowPos(matched.Handle, IntPtr.Zero, targetX, workArea.Top, targetW, workArea.Height, SWP_NOZORDER | SWP_NOACTIVATE);
        return new DesktopActionOutcome(moved, moved
            ? "已将窗口「" + caption + "」贴靠到" + (mode == "snap_left" ? "左半屏" : "右半屏") + "。"
            : "无法调整窗口「" + caption + "」的位置与尺寸。");
    }

    private static Task<T> RunOnStaAsync<T>(Func<T> work, CancellationToken cancel)
    {
        var tcs = new TaskCompletionSource<T>();
        var thread = new Thread((ThreadStart)delegate {
            try
            {
                cancel.ThrowIfCancellationRequested();
                tcs.TrySetResult(work());
            }
            catch (OperationCanceledException) { tcs.TrySetCanceled(); }
            catch (Exception error) { tcs.TrySetException(error); }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}
