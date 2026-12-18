using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Forms;

internal sealed class DesktopWindowInfo
{
    public readonly IntPtr Handle;
    public readonly uint ProcessId;
    public readonly string ProcessName;
    public readonly string Title;
    public readonly Rectangle Bounds;
    public readonly bool IsForeground;
    public readonly bool IsMaximized;
    public readonly bool IsSelf;

    public DesktopWindowInfo(IntPtr handle, uint processId, string processName, string title,
        Rectangle bounds, bool isForeground, bool isMaximized, bool isSelf)
    {
        Handle = handle;
        ProcessId = processId;
        ProcessName = processName ?? "";
        Title = title ?? "";
        Bounds = bounds;
        IsForeground = isForeground;
        IsMaximized = isMaximized;
        IsSelf = isSelf;
    }
}

internal sealed class DesktopUiElementInfo
{
    public readonly string ControlType;
    public readonly string Name;
    public readonly string Value;
    public readonly Rectangle Bounds;

    public DesktopUiElementInfo(string controlType, string name, string value, Rectangle bounds)
    {
        ControlType = controlType ?? "";
        Name = name ?? "";
        Value = value ?? "";
        Bounds = bounds;
    }
}

internal sealed class DesktopSnapshot
{
    public readonly DateTime CapturedAtUtc;
    public readonly DesktopWindowInfo Foreground;
    public readonly DesktopWindowInfo[] VisibleWindows;
    public readonly DesktopUiElementInfo[] ForegroundElements;
    public readonly string ScreenshotJpegBase64;
    public readonly int ScreenshotWidth;
    public readonly int ScreenshotHeight;
    public readonly string Note;

    public DesktopSnapshot(DateTime capturedAtUtc, DesktopWindowInfo foreground,
        DesktopWindowInfo[] visibleWindows, DesktopUiElementInfo[] foregroundElements,
        string screenshotJpegBase64, int screenshotWidth, int screenshotHeight, string note = null)
    {
        CapturedAtUtc = capturedAtUtc;
        Foreground = foreground;
        VisibleWindows = visibleWindows ?? new DesktopWindowInfo[0];
        ForegroundElements = foregroundElements ?? new DesktopUiElementInfo[0];
        ScreenshotJpegBase64 = screenshotJpegBase64;
        ScreenshotWidth = screenshotWidth;
        ScreenshotHeight = screenshotHeight;
        Note = note ?? "";
    }

    public bool HasScreenshot
    {
        get { return !String.IsNullOrEmpty(ScreenshotJpegBase64); }
    }

    public string ToSummaryText()
    {
        var sb = new StringBuilder();
        sb.Append("桌面快照（").Append(CapturedAtUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)).AppendLine("）");
        if (Foreground != null)
        {
            sb.Append("当前前台：").Append(FormatWindow(Foreground)).AppendLine();
        }
        else
        {
            sb.AppendLine("当前前台：未检测到外部前台窗口");
        }

        if (VisibleWindows.Length > 0)
        {
            sb.Append("可见窗口（").Append(VisibleWindows.Length).AppendLine(" 个）：");
            foreach (var win in VisibleWindows.Take(8))
            {
                sb.Append("  - ").Append(win.IsForeground ? "[前台] " : "").Append(FormatWindow(win)).AppendLine();
            }
            if (VisibleWindows.Length > 8)
            {
                sb.Append("  … 其余 ").Append(VisibleWindows.Length - 8).AppendLine(" 个窗口已省略");
            }
        }
        else
        {
            sb.AppendLine("可见窗口：无");
        }

        if (ForegroundElements.Length > 0)
        {
            sb.Append("前台界面元素（采样 ").Append(ForegroundElements.Length).AppendLine(" 项）：");
            foreach (var el in ForegroundElements.Take(10))
            {
                sb.Append("  · [").Append(el.ControlType).Append("] ").Append(el.Name);
                if (!String.IsNullOrEmpty(el.Value))
                    sb.Append(" = ").Append(el.Value);
                sb.AppendLine();
            }
            if (ForegroundElements.Length > 10)
            {
                sb.Append("  … 其余 ").Append(ForegroundElements.Length - 10).AppendLine(" 项已省略");
            }
        }

        if (HasScreenshot)
        {
            int approxKb = Math.Max(1, (ScreenshotJpegBase64.Length * 3 / 4) / 1024);
            sb.Append("屏幕截图：已采集 ").Append(ScreenshotWidth).Append("x").Append(ScreenshotHeight)
              .Append("（JPEG 约 ").Append(approxKb).Append(" KB）");
        }
        else
        {
            sb.Append("屏幕截图：未采集");
        }

        if (!String.IsNullOrEmpty(Note))
        {
            sb.AppendLine().Append("备注：").Append(Note);
        }
        return sb.ToString();
    }

    public string ToModelContextText()
    {
        var sb = new StringBuilder();
        sb.Append("本地时间：").Append(CapturedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).AppendLine();
        if (Foreground != null)
        {
            sb.Append("前台窗口：").Append(FormatWindow(Foreground))
              .Append(" 位置(").Append(Foreground.Bounds.Left).Append(",").Append(Foreground.Bounds.Top)
              .Append(",").Append(Foreground.Bounds.Width).Append("x").Append(Foreground.Bounds.Height).AppendLine(")");
        }
        else
        {
            sb.AppendLine("前台窗口：无");
        }

        sb.AppendLine("可见窗口列表：");
        foreach (var win in VisibleWindows.Take(12))
        {
            sb.Append("- ").Append(win.IsForeground ? "[前台] " : "")
              .Append(FormatWindow(win)).AppendLine();
        }

        if (ForegroundElements.Length > 0)
        {
            sb.AppendLine("前台窗口 UI 元素摘要：");
            foreach (var el in ForegroundElements.Take(35))
            {
                sb.Append("- [").Append(el.ControlType).Append("] ").Append(el.Name);
                if (!String.IsNullOrEmpty(el.Value))
                    sb.Append(" | 值: ").Append(el.Value);
                sb.AppendLine();
            }
        }
        return sb.ToString();
    }

    private static string FormatWindow(DesktopWindowInfo win)
    {
        string proc = String.IsNullOrEmpty(win.ProcessName) ? "未知进程" : win.ProcessName;
        string title = String.IsNullOrEmpty(win.Title) ? "（无标题）" : win.Title;
        string state = win.IsMaximized ? " [最大化]" : "";
        return proc + " — " + title + state;
    }
}

internal class DesktopPerception
{
    private const int MaxVisibleWindows = 15;
    private const int MaxUiElements = 40;
    private const int MaxUiTreeDepth = 5;
    private const int MaxUiVisitedNodes = 260;

    private readonly WindowSystem windows;

    public DesktopPerception(WindowSystem windows = null)
    {
        this.windows = windows ?? new WindowSystem();
    }

    public virtual Task<DesktopSnapshot> CaptureAsync(bool includeScreenshot, bool includeUiTree,
        int maxScreenshotWidth = 1280, CancellationToken cancel = default(CancellationToken))
    {
        var tcs = new TaskCompletionSource<DesktopSnapshot>();
        var thread = new Thread((ThreadStart)delegate {
            try
            {
                cancel.ThrowIfCancellationRequested();
                tcs.TrySetResult(CaptureSync(includeScreenshot, includeUiTree, maxScreenshotWidth, cancel));
            }
            catch (OperationCanceledException)
            {
                tcs.TrySetCanceled();
            }
            catch (Exception error)
            {
                tcs.TrySetException(error);
            }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        return tcs.Task;
    }

    public DesktopSnapshot CaptureSync(bool includeScreenshot, bool includeUiTree,
        int maxScreenshotWidth = 1280, CancellationToken cancel = default(CancellationToken))
    {
        DateTime now = DateTime.UtcNow;
        IntPtr foregroundHandle = windows.Foreground();
        var visible = new List<DesktopWindowInfo>();
        DesktopWindowInfo foreground = null;

        foreach (IntPtr handle in windows.TopLevel())
        {
            if (cancel.IsCancellationRequested) cancel.ThrowIfCancellationRequested();
            if (visible.Count >= MaxVisibleWindows) break;

            AppWindow appWindow = windows.Read(handle);
            if (appWindow == null) continue;

            bool isSelf = !windows.IsExternal(appWindow);
            string title = CleanText(windows.Caption(appWindow), 120);
            if (title.Length == 0 && isSelf) continue;

            string processName = ExtractProcessName(appWindow.Path);
            Rectangle bounds = ReadWindowBounds(handle);
            if (bounds.Width <= 0 || bounds.Height <= 0) continue;

            bool isFg = handle == foregroundHandle;
            bool isMax = windows.Maximized(handle);
            var info = new DesktopWindowInfo(handle, appWindow.ProcessId, processName, title, bounds, isFg, isMax, isSelf);

            if (!isSelf)
                visible.Add(info);
            if (isFg && !isSelf)
                foreground = info;
        }

        if (foreground == null && visible.Count > 0)
        {
            // 当霜铃自己的对话窗口在前台时，优先把 Z-order 最靠前的外部窗口作为观察焦点
            foreground = visible[0];
        }

        DesktopUiElementInfo[] elements = new DesktopUiElementInfo[0];
        var notes = new List<string>();
        if (includeUiTree && foreground != null)
        {
            try
            {
                elements = ReadUiElements(foreground.Handle, cancel);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception)
            {
                notes.Add("部分前台 UI 元素无法读取");
            }
        }

        string screenshotBase64 = null;
        int shotW = 0, shotH = 0;
        if (includeScreenshot)
        {
            try
            {
                cancel.ThrowIfCancellationRequested();
                Rectangle region = SelectCaptureRegion(foreground);
                screenshotBase64 = CaptureScreenJpegBase64(region, maxScreenshotWidth, 72L, out shotW, out shotH);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception)
            {
                notes.Add("屏幕截图采集失败");
            }
        }

        return new DesktopSnapshot(
            now,
            foreground,
            visible.ToArray(),
            elements,
            screenshotBase64,
            shotW,
            shotH,
            String.Join("；", notes));
    }

    protected virtual Rectangle ReadWindowBounds(IntPtr handle)
    {
        RECT rect;
        if (!GetWindowRect(handle, out rect)) return Rectangle.Empty;
        return Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
    }

    protected virtual Rectangle SelectCaptureRegion(DesktopWindowInfo foreground)
    {
        if (foreground != null && foreground.Bounds.Width > 0 && foreground.Bounds.Height > 0)
        {
            var screen = Screen.FromRectangle(foreground.Bounds);
            if (screen != null && screen.Bounds.Width > 0 && screen.Bounds.Height > 0)
                return screen.Bounds;
        }
        return Screen.PrimaryScreen != null ? Screen.PrimaryScreen.Bounds : new Rectangle(0, 0, 1280, 720);
    }

    protected virtual string CaptureScreenJpegBase64(Rectangle region, int maxWidth, long quality,
        out int outWidth, out int outHeight)
    {
        outWidth = 0;
        outHeight = 0;
        if (region.Width <= 0 || region.Height <= 0) return null;

        int targetW = region.Width;
        int targetH = region.Height;
        if (maxWidth > 0 && targetW > maxWidth)
        {
            double ratio = (double)maxWidth / targetW;
            targetW = maxWidth;
            targetH = Math.Max(1, (int)Math.Round(region.Height * ratio));
        }

        using (var raw = new Bitmap(region.Width, region.Height, PixelFormat.Format24bppRgb))
        {
            using (var g = Graphics.FromImage(raw))
            {
                g.CopyFromScreen(region.Left, region.Top, 0, 0, region.Size, CopyPixelOperation.SourceCopy);
            }

            Bitmap finalBitmap = raw;
            bool disposeFinal = false;
            if (targetW != region.Width || targetH != region.Height)
            {
                finalBitmap = new Bitmap(targetW, targetH, PixelFormat.Format24bppRgb);
                disposeFinal = true;
                using (var g = Graphics.FromImage(finalBitmap))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(raw, 0, 0, targetW, targetH);
                }
            }

            try
            {
                using (var ms = new MemoryStream())
                {
                    var codec = FindJpegCodec();
                    if (codec != null)
                    {
                        using (var parameters = new EncoderParameters(1))
                        {
                            parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                            finalBitmap.Save(ms, codec, parameters);
                        }
                    }
                    else
                    {
                        finalBitmap.Save(ms, ImageFormat.Jpeg);
                    }
                    outWidth = targetW;
                    outHeight = targetH;
                    return Convert.ToBase64String(ms.ToArray());
                }
            }
            finally
            {
                if (disposeFinal) finalBitmap.Dispose();
            }
        }
    }

    protected virtual DesktopUiElementInfo[] ReadUiElements(IntPtr windowHandle, CancellationToken cancel)
    {
        var results = new List<DesktopUiElementInfo>();
        if (windowHandle == IntPtr.Zero) return results.ToArray();

        AutomationElement root = AutomationElement.FromHandle(windowHandle);
        if (root == null) return results.ToArray();

        var walker = TreeWalker.ControlViewWalker;
        var queue = new Queue<Tuple<AutomationElement, int>>();
        queue.Enqueue(Tuple.Create(root, 0));
        int visited = 0;

        while (queue.Count > 0 && results.Count < MaxUiElements && visited < MaxUiVisitedNodes)
        {
            if (cancel.IsCancellationRequested) cancel.ThrowIfCancellationRequested();
            var current = queue.Dequeue();
            AutomationElement element = current.Item1;
            int depth = current.Item2;
            visited++;

            try
            {
                var info = element.Current;
                if (info.IsOffscreen || info.IsPassword) continue;

                string name = CleanText(info.Name, 80);
                string value = "";
                object patternObj;
                if (element.TryGetCurrentPattern(ValuePattern.Pattern, out patternObj))
                {
                    var vp = patternObj as ValuePattern;
                    if (vp != null) value = CleanText(vp.Current.Value, 80);
                }

                if (depth > 0 && (name.Length > 0 || value.Length > 0))
                {
                    string typeName = ShortControlType(info.ControlType);
                    var rect = info.BoundingRectangle;
                    Rectangle bounds = rect.IsEmpty || Double.IsInfinity(rect.Width) || Double.IsInfinity(rect.Height)
                        ? Rectangle.Empty
                        : new Rectangle((int)rect.Left, (int)rect.Top, Math.Max(0, (int)rect.Width), Math.Max(0, (int)rect.Height));
                    results.Add(new DesktopUiElementInfo(typeName, name, value, bounds));
                }

                if (depth < MaxUiTreeDepth)
                {
                    AutomationElement child = walker.GetFirstChild(element);
                    int siblingCount = 0;
                    while (child != null && siblingCount < 32)
                    {
                        queue.Enqueue(Tuple.Create(child, depth + 1));
                        child = walker.GetNextSibling(child);
                        siblingCount++;
                    }
                }
            }
            catch (ElementNotAvailableException) { }
            catch (InvalidOperationException) { }
            catch (COMException) { }
        }

        return results.ToArray();
    }

    private static ImageCodecInfo FindJpegCodec()
    {
        foreach (var codec in ImageCodecInfo.GetImageEncoders())
        {
            if (codec.FormatID == ImageFormat.Jpeg.Guid) return codec;
        }
        return null;
    }

    private static string ShortControlType(ControlType controlType)
    {
        if (controlType == null || String.IsNullOrEmpty(controlType.ProgrammaticName)) return "Control";
        string raw = controlType.ProgrammaticName;
        int dot = raw.LastIndexOf('.');
        return dot >= 0 && dot + 1 < raw.Length ? raw.Substring(dot + 1) : raw;
    }

    private static string ExtractProcessName(string path)
    {
        if (String.IsNullOrWhiteSpace(path)) return "";
        try { return Path.GetFileNameWithoutExtension(path); }
        catch (ArgumentException) { return path; }
    }

    internal static string CleanText(string text, int maxLength)
    {
        if (String.IsNullOrWhiteSpace(text)) return "";
        var sb = new StringBuilder(Math.Min(text.Length, maxLength));
        bool lastSpace = false;
        foreach (char ch in text.Trim())
        {
            if (Char.IsControl(ch) || Char.GetUnicodeCategory(ch) == UnicodeCategory.Format)
            {
                if (!lastSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    lastSpace = true;
                }
                continue;
            }
            if (Char.IsWhiteSpace(ch))
            {
                if (!lastSpace)
                {
                    sb.Append(' ');
                    lastSpace = true;
                }
            }
            else
            {
                sb.Append(ch);
                lastSpace = false;
            }
            if (sb.Length >= maxLength) break;
        }
        return sb.ToString().Trim();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
}
