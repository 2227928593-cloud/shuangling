using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal sealed partial class ShuanglingDesktop
{
    private sealed class FireRequest
    {
        public string Path;
        public DateTime Created;
        public ScreenPoint Target;
        public BitmapSource Icon;
    }

    private readonly Queue<FireRequest> fireRequests = new Queue<FireRequest>();
    private FireRequest activeFire;
    private Window fireWindow;
    private FireArtwork fireArtwork;
    private long firePreparingSince, fireStarted, fireResultAt;
    private bool fireSubmitted, fireSucceeded, fireClosing;
    private double opacityBeforeFire;

    private bool QueueShellRecycle(string path)
    {
        string full;
        if (fireClosing || !TryRecyclePath(path, new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase), out full)
            || !File.Exists(full)) return false;
        ScreenPoint target;
        if (!GetCursorPos(out target)) return false;
        fireRequests.Enqueue(new FireRequest { Path = full, Created = File.GetCreationTimeUtc(full), Target = target });
        return true;
    }

    private bool TickShellRecycle(long now)
    {
        if (activeFire == null)
        {
            if (fireRequests.Count == 0 || recycleBusy || pressed || dragging || picture.ContextMenu.IsOpen) return false;
            SuspendAutonomy();
            ResetClickSequence();
            activeFire = fireRequests.Dequeue();
            recycleBusy = true;
            firePreparingSince = now;
            FireRequest request = activeFire;
            var preview = new FireRequest { Path = request.Path, Target = request.Target };
            var prepare = new Thread(delegate() {
                try { preview.Icon = LoadFireIcon(preview.Path); }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("File icon: " + ex.GetType().Name); }
                try { LocateDesktopIcon(preview); }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Desktop icon position: " + ex.GetType().Name); }
                if (!Dispatcher.HasShutdownStarted)
                    Dispatcher.BeginInvoke(new Action(delegate {
                        if (fireClosing || activeFire != request || fireArtwork != null) return;
                        request.Icon = preview.Icon;
                        request.Target = preview.Target;
                        OpenFireScene(request);
                    }));
            }) { IsBackground = true };
            prepare.SetApartmentState(ApartmentState.MTA);
            prepare.Start();
        }
        if (fireArtwork == null)
        {
            if (now - firePreparingSince >= 1100) OpenFireScene(activeFire);
            return true;
        }
        long elapsed = now - fireStarted;
        if (!fireSubmitted && elapsed >= 800)
        {
            fireSubmitted = true;
            FireRequest request = activeFire;
            var worker = new Thread(delegate() {
                bool recycled = false;
                try
                {
                    if (File.Exists(request.Path) && File.GetCreationTimeUtc(request.Path) == request.Created)
                        recycled = RecyclePaths(new[] { request.Path }, IntPtr.Zero).Recycled == 1;
                }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Shell recycle: " + ex.GetType().Name); }
                if (!Dispatcher.HasShutdownStarted)
                    Dispatcher.BeginInvoke(new Action(delegate {
                        fireSucceeded = recycled;
                        fireResultAt = clock.ElapsedMilliseconds;
                    }));
            }) { IsBackground = true };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }
        // Keep the icon intact while Windows decides whether the file can be recycled.
        long resultElapsed = fireResultAt == 0 ? -1 : now - Math.Max(fireResultAt, fireStarted + 1300);
        fireArtwork.Animate(elapsed, resultElapsed, fireSucceeded);
        if (resultElapsed >= (fireSucceeded ? 1300 : 400))
        {
            string name = Path.GetFileName(activeFire.Path);
            EndFireScene();
            ShowEffect(fireSucceeded ? "已送入回收站 · " + name : "未能回收 · " + name);
        }
        return true;
    }

    private static BitmapSource LoadFireIcon(string path)
    {
        using (var icon = System.Drawing.Icon.ExtractAssociatedIcon(path))
        {
            if (icon == null) return null;
            var image = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
    }

    private static void LocateDesktopIcon(FireRequest request)
    {
        string parent = Path.GetDirectoryName(request.Path);
        if (!String.Equals(parent, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), StringComparison.OrdinalIgnoreCase)
            && !String.Equals(parent, Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), StringComparison.OrdinalIgnoreCase)) return;
        IntPtr view = FindWindowEx(GetShellWindow(), IntPtr.Zero, "SHELLDLL_DefView", null);
        IntPtr worker = IntPtr.Zero;
        while (view == IntPtr.Zero && (worker = FindWindowEx(IntPtr.Zero, worker, "WorkerW", null)) != IntPtr.Zero)
            view = FindWindowEx(worker, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (view == IntPtr.Zero) return;
        IntPtr list = FindWindowEx(view, IntPtr.Zero, "SysListView32", null);
        if (list == IntPtr.Zero) return;
        var desktop = AutomationElement.FromHandle(list);
        object pattern;
        if (!desktop.TryGetCurrentPattern(SelectionPattern.Pattern, out pattern)) return;
        foreach (var selected in ((SelectionPattern)pattern).Current.GetSelection())
        {
            string name = selected.Current.Name;
            if (!String.Equals(name, Path.GetFileName(request.Path), StringComparison.OrdinalIgnoreCase) &&
                !String.Equals(name, Path.GetFileNameWithoutExtension(request.Path), StringComparison.OrdinalIgnoreCase)) continue;
            Rect box = selected.Current.BoundingRectangle;
            if (box.IsEmpty || box.Width <= 0 || box.Height <= 0) continue;
            request.Target = new ScreenPoint { X = (int)(box.Left + box.Width / 2), Y = (int)(box.Top + box.Height * 0.34) };
            return;
        }
    }

    private void OpenFireScene(FireRequest request)
    {
        var aim = new ScreenRect { Left = request.Target.X, Top = request.Target.Y, Right = request.Target.X + 1, Bottom = request.Target.Y + 1 };
        var monitor = new MonitorInfo { Size = (uint)Marshal.SizeOf(typeof(MonitorInfo)) };
        if (!GetMonitorInfo(MonitorFromRect(ref aim, 2), ref monitor)) { EndFireScene(); ShowEffect("无法定位文件"); return; }
        var visual = PresentationSource.FromVisual(this);
        Matrix scale = visual == null ? Matrix.Identity : visual.CompositionTarget.TransformToDevice;
        var area = monitor.Bounds;
        double dipX = scale.M11, dipY = scale.M22;
        const int sceneWidth = 300, sceneHeight = 180;
        bool faceLeft = request.Target.X - area.Left < 145 * dipX;
        int left = Clamp(request.Target.X - (int)((faceLeft ? 66 : 230) * dipX), area.Left, Math.Max(area.Left, area.Right - (int)(sceneWidth * dipX)));
        int top = Clamp(request.Target.Y - (int)(78 * dipY), area.Top, Math.Max(area.Top, area.Bottom - (int)(sceneHeight * dipY)));
        fireArtwork = new FireArtwork(recycleFrames, request.Icon, new Point((request.Target.X-left)/dipX, (request.Target.Y-top)/dipY), faceLeft);
        fireWindow = new Window {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            ShowInTaskbar = false, ShowActivated = false, Focusable = false, IsHitTestVisible = false,
            ResizeMode = ResizeMode.NoResize, Width = sceneWidth, Height = sceneHeight, Topmost = true,
            Left = left/dipX, Top = top/dipY, Content = fireArtwork
        };
        fireWindow.SourceInitialized += delegate {
            IntPtr h = new WindowInteropHelper(fireWindow).Handle;
            SetSpeechWindowStyle(h, -20, GetWindowLong(h, -20) | 0x08000000 | 0x80 | 0x20);
            SetWindowPos(h, new IntPtr(-1), left, top, 0, 0, 0x211);
        };
        opacityBeforeFire = Opacity;
        fireWindow.Show();
        Opacity = 0;
        fireStarted = clock.ElapsedMilliseconds;
    }

    private void EndFireScene()
    {
        if (fireWindow != null) { fireWindow.Close(); fireWindow = null; Opacity = opacityBeforeFire; }
        fireArtwork = null;
        activeFire = null;
        fireSubmitted = recycleBusy = false;
        fireResultAt = 0;
    }

    private void CloseFireScene()
    {
        fireClosing = true;
        fireRequests.Clear();
        EndFireScene();
    }
}
