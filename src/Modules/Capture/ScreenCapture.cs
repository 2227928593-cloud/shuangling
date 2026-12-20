using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

internal enum CaptureAction
{
    Cancel,
    Pin,
    CopyText,
    CopyImage,
    SavePng
}

internal static class ScreenCapture
{
    public static Bitmap CaptureVirtualScreen(out Rectangle physicalBounds)
    {
        physicalBounds = Forms.SystemInformation.VirtualScreen;
        if (physicalBounds.Width <= 0 || physicalBounds.Height <= 0)
            physicalBounds = new Rectangle(0, 0, 1, 1);

        var bitmap = new Bitmap(physicalBounds.Width, physicalBounds.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.CopyFromScreen(physicalBounds.Left, physicalBounds.Top, 0, 0, physicalBounds.Size, CopyPixelOperation.SourceCopy);
        }
        return bitmap;
    }

    public static BitmapSource ToBitmapSource(Bitmap bitmap)
    {
        if (bitmap == null) throw new ArgumentNullException("bitmap");
        Bitmap normalized = null;
        Bitmap source = bitmap;
        if (bitmap.PixelFormat != System.Drawing.Imaging.PixelFormat.Format32bppRgb &&
            bitmap.PixelFormat != System.Drawing.Imaging.PixelFormat.Format32bppArgb &&
            bitmap.PixelFormat != System.Drawing.Imaging.PixelFormat.Format32bppPArgb)
        {
            normalized = CopyTo32BppArgb(bitmap);
            source = normalized;
        }
        try
        {
            var rect = new Rectangle(0, 0, source.Width, source.Height);
            var data = source.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            try
            {
                int stride = source.Width * 4;
                var buffer = new byte[stride * source.Height];
                for (int y = 0; y < source.Height; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), buffer, y * stride, stride);
                }
                var bmpSource = BitmapSource.Create(
                    source.Width,
                    source.Height,
                    96.0,
                    96.0,
                    PixelFormats.Bgr32,
                    null,
                    buffer,
                    stride);
                bmpSource.Freeze();
                return bmpSource;
            }
            finally
            {
                source.UnlockBits(data);
            }
        }
        finally
        {
            if (normalized != null) normalized.Dispose();
        }
    }

    public static Bitmap Crop(Bitmap source, Rectangle region)
    {
        if (source == null || source.Width <= 0 || source.Height <= 0) return null;
        var bounds = new Rectangle(0, 0, source.Width, source.Height);
        var clipped = Rectangle.Intersect(bounds, region);
        if (clipped.Width <= 0 || clipped.Height <= 0) return null;

        var copy = new Bitmap(clipped.Width, clipped.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(copy))
        {
            g.DrawImage(source, new Rectangle(0, 0, clipped.Width, clipped.Height), clipped, GraphicsUnit.Pixel);
        }
        return copy;
    }

    public static Bitmap ReadClipboardBitmap()
    {
        try
        {
            if (Clipboard.ContainsImage())
            {
                var image = Clipboard.GetImage();
                if (image != null)
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(image));
                    using (var ms = new MemoryStream())
                    {
                        encoder.Save(ms);
                        ms.Position = 0;
                        using (var decoded = new Bitmap(ms))
                        {
                            return CopyTo32BppArgb(decoded);
                        }
                    }
                }
            }
        }
        catch (ExternalException) { }
        catch (Exception) { }

        try
        {
            if (Forms.Clipboard.ContainsImage())
            {
                using (var img = Forms.Clipboard.GetImage())
                {
                    if (img != null) return CopyTo32BppArgb(img);
                }
            }
        }
        catch (ExternalException) { }
        catch (Exception) { }

        return null;
    }

    public static bool CopyBitmapToClipboard(Bitmap bitmap)
    {
        if (bitmap == null) return false;
        try
        {
            Clipboard.SetImage(ToBitmapSource(bitmap));
            return true;
        }
        catch (ExternalException) { return false; }
        catch (Exception) { return false; }
    }

    public static bool CopyTextToClipboard(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (ExternalException) { return false; }
        catch (Exception) { return false; }
    }

    private static Bitmap CopyTo32BppArgb(System.Drawing.Image img)
    {
        var copy = new Bitmap(img.Width, img.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(copy))
        {
            g.DrawImage(img, 0, 0, img.Width, img.Height);
        }
        return copy;
    }
}

internal sealed class ScreenCaptureOverlay : Window
{
    private static readonly IntPtr HwndTopmost = new IntPtr(-1);
    private const uint SwpNoActivate = 0x0010;

    private readonly Bitmap screenBitmap;
    private readonly Rectangle physicalBounds;
    private readonly Action<CaptureAction, Bitmap, System.Windows.Point?> onComplete;
    private readonly Canvas rootCanvas;
    private readonly System.Windows.Shapes.Path maskPath;
    private readonly Border selectionBorder;
    private readonly Border sizePill;
    private readonly TextBlock sizeText;
    private readonly StackPanel barStack;
    private readonly Border actionBar;

    private bool dragging;
    private bool hasSelection;
    private bool completed;
    private CaptureAction lastAction = CaptureAction.Cancel;
    private Bitmap retainedTestCrop;
    private System.Windows.Point dragStart;
    private Rect currentSelection;

    public ScreenCaptureOverlay(Bitmap capturedScreen, Rectangle bounds, Action<CaptureAction, Bitmap, System.Windows.Point?> callback)
    {
        screenBitmap = capturedScreen;
        physicalBounds = bounds;
        onComplete = callback;

        Title = "霜铃截图";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        Cursor = Cursors.Cross;

        var bgImage = new System.Windows.Controls.Image
        {
            Source = ScreenCapture.ToBitmapSource(screenBitmap),
            Stretch = Stretch.Fill,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(bgImage, BitmapScalingMode.NearestNeighbor);

        maskPath = new System.Windows.Shapes.Path
        {
            Fill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(128, 0, 0, 0)),
            IsHitTestVisible = false
        };

        selectionBorder = new Border
        {
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(109, 93, 246)),
            BorderThickness = new Thickness(1.5),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };

        sizeText = new TextBlock
        {
            Foreground = System.Windows.Media.Brushes.White,
            FontSize = 12
        };
        sizePill = new Border
        {
            Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(220, 24, 26, 36)),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            Child = sizeText
        };

        barStack = new StackPanel { Orientation = Orientation.Horizontal };
        barStack.Children.Add(BarButton("贴到桌面", delegate { Finish(CaptureAction.Pin); }));
        barStack.Children.Add(BarButton("复制全部文字", delegate { Finish(CaptureAction.CopyText); }));
        barStack.Children.Add(BarButton("复制图片", delegate { Finish(CaptureAction.CopyImage); }));
        barStack.Children.Add(BarButton("保存 PNG", delegate { Finish(CaptureAction.SavePng); }));
        barStack.Children.Add(BarButton("取消", delegate { Finish(CaptureAction.Cancel); }));
        actionBar = new Border
        {
            Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(238, 28, 30, 40)),
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(140, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(4, 3, 4, 3),
            Visibility = Visibility.Collapsed,
            Cursor = Cursors.Arrow,
            Child = barStack
        };

        rootCanvas = new Canvas { Background = System.Windows.Media.Brushes.Transparent };
        rootCanvas.Children.Add(maskPath);
        rootCanvas.Children.Add(selectionBorder);
        rootCanvas.Children.Add(sizePill);
        rootCanvas.Children.Add(actionBar);
        rootCanvas.MouseLeftButtonDown += OnOverlayMouseDown;
        rootCanvas.MouseMove += OnOverlayMouseMove;
        rootCanvas.MouseLeftButtonUp += OnOverlayMouseUp;
        rootCanvas.MouseRightButtonUp += OnOverlayRightUp;

        var container = new Grid();
        container.Children.Add(bgImage);
        container.Children.Add(rootCanvas);
        Content = container;

        Left = 0;
        Top = 0;
        Width = Math.Max(100.0, SystemParameters.VirtualScreenWidth);
        Height = Math.Max(100.0, SystemParameters.VirtualScreenHeight);

        SourceInitialized += delegate {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
                SetWindowPos(hwnd, HwndTopmost, physicalBounds.Left, physicalBounds.Top,
                    physicalBounds.Width, physicalBounds.Height, SwpNoActivate);
        };
        Loaded += delegate { UpdateMaskGeometry(Rect.Empty); Activate(); Focus(); };
        KeyDown += delegate(object sender, KeyEventArgs e) {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Finish(CaptureAction.Cancel);
            }
            else if (e.Key == Key.Enter && hasSelection)
            {
                e.Handled = true;
                Finish(CaptureAction.Pin);
            }
        };
        Closed += delegate {
            screenBitmap.Dispose();
            if (!completed && onComplete != null)
            {
                completed = true;
                onComplete(CaptureAction.Cancel, null, null);
            }
        };
    }

    private void OnOverlayMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        dragging = true;
        hasSelection = false;
        dragStart = e.GetPosition(rootCanvas);
        actionBar.Visibility = Visibility.Collapsed;
        rootCanvas.CaptureMouse();
        UpdateSelection(new Rect(dragStart, dragStart));
        e.Handled = true;
    }

    private void OnOverlayMouseMove(object sender, MouseEventArgs e)
    {
        if (!dragging) return;
        UpdateSelection(new Rect(dragStart, e.GetPosition(rootCanvas)));
    }

    private void OnOverlayMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!dragging) return;
        dragging = false;
        if (rootCanvas.IsMouseCaptured) rootCanvas.ReleaseMouseCapture();

        var sel = new Rect(dragStart, e.GetPosition(rootCanvas));
        if (sel.Width < 4.0 || sel.Height < 4.0)
        {
            ClearSelection();
            return;
        }
        hasSelection = true;
        UpdateSelection(sel);
        PositionActionBar(sel);
        e.Handled = true;
    }

    private void OnOverlayRightUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (hasSelection || dragging)
        {
            dragging = false;
            if (rootCanvas.IsMouseCaptured) rootCanvas.ReleaseMouseCapture();
            ClearSelection();
        }
        else
        {
            Finish(CaptureAction.Cancel);
        }
    }

    private void ClearSelection()
    {
        hasSelection = false;
        currentSelection = Rect.Empty;
        selectionBorder.Visibility = Visibility.Collapsed;
        sizePill.Visibility = Visibility.Collapsed;
        actionBar.Visibility = Visibility.Collapsed;
        UpdateMaskGeometry(Rect.Empty);
    }

    private void UpdateSelection(Rect sel)
    {
        double maxW = Math.Max(1.0, rootCanvas.ActualWidth);
        double maxH = Math.Max(1.0, rootCanvas.ActualHeight);
        double x = Math.Max(0.0, Math.Min(maxW, sel.X));
        double y = Math.Max(0.0, Math.Min(maxH, sel.Y));
        double right = Math.Max(x, Math.Min(maxW, sel.Right));
        double bottom = Math.Max(y, Math.Min(maxH, sel.Bottom));
        currentSelection = new Rect(x, y, right - x, bottom - y);

        UpdateMaskGeometry(currentSelection);
        selectionBorder.Width = Math.Max(1.0, currentSelection.Width);
        selectionBorder.Height = Math.Max(1.0, currentSelection.Height);
        Canvas.SetLeft(selectionBorder, currentSelection.X);
        Canvas.SetTop(selectionBorder, currentSelection.Y);
        selectionBorder.Visibility = currentSelection.Width >= 2.0 && currentSelection.Height >= 2.0
            ? Visibility.Visible : Visibility.Collapsed;

        int pxW = Math.Max(1, (int)Math.Round(currentSelection.Width * physicalBounds.Width / maxW));
        int pxH = Math.Max(1, (int)Math.Round(currentSelection.Height * physicalBounds.Height / maxH));
        sizeText.Text = pxW + " × " + pxH + " px";
        sizePill.UpdateLayout();
        double pillY = currentSelection.Y >= 28.0 ? currentSelection.Y - 26.0 : currentSelection.Y + 6.0;
        double pillX = Math.Min(Math.Max(4.0, currentSelection.X), Math.Max(4.0, maxW - sizePill.ActualWidth - 4.0));
        Canvas.SetLeft(sizePill, pillX);
        Canvas.SetTop(sizePill, pillY);
        sizePill.Visibility = selectionBorder.Visibility;
    }

    private void UpdateMaskGeometry(Rect sel)
    {
        double w = Math.Max(1.0, rootCanvas.ActualWidth > 0 ? rootCanvas.ActualWidth : Width);
        double h = Math.Max(1.0, rootCanvas.ActualHeight > 0 ? rootCanvas.ActualHeight : Height);
        var full = new RectangleGeometry(new Rect(0, 0, w, h));
        if (sel.IsEmpty || sel.Width < 1.0 || sel.Height < 1.0)
        {
            maskPath.Data = full;
            return;
        }
        maskPath.Data = new CombinedGeometry(GeometryCombineMode.Exclude, full, new RectangleGeometry(sel));
    }

    private void PositionActionBar(Rect sel)
    {
        actionBar.Visibility = Visibility.Visible;
        actionBar.UpdateLayout();
        double maxW = Math.Max(1.0, rootCanvas.ActualWidth);
        double maxH = Math.Max(1.0, rootCanvas.ActualHeight);
        double barW = actionBar.ActualWidth > 0 ? actionBar.ActualWidth : 410.0;
        double barH = actionBar.ActualHeight > 0 ? actionBar.ActualHeight : 34.0;
        double x = Math.Max(6.0, Math.Min(maxW - barW - 6.0, sel.Right - barW));
        double y = sel.Bottom + 8.0;
        if (y + barH > maxH - 6.0) y = sel.Top - barH - 8.0;
        if (y < 6.0) y = Math.Max(6.0, sel.Bottom - barH - 8.0);
        Canvas.SetLeft(actionBar, x);
        Canvas.SetTop(actionBar, y);
    }

    private void Finish(CaptureAction action)
    {
        if (completed) return;
        completed = true;
        Bitmap cropped = null;
        System.Windows.Point? dipLocation = null;

        if (action != CaptureAction.Cancel && hasSelection && currentSelection.Width >= 2.0 && currentSelection.Height >= 2.0)
        {
            double maxW = Math.Max(1.0, rootCanvas.ActualWidth);
            double maxH = Math.Max(1.0, rootCanvas.ActualHeight);
            double sx = physicalBounds.Width / maxW;
            double sy = physicalBounds.Height / maxH;
            var rect = new Rectangle(
                (int)Math.Round(currentSelection.X * sx),
                (int)Math.Round(currentSelection.Y * sy),
                Math.Max(1, (int)Math.Round(currentSelection.Width * sx)),
                Math.Max(1, (int)Math.Round(currentSelection.Height * sy)));
            cropped = ScreenCapture.Crop(screenBitmap, rect);

            var source = PresentationSource.FromVisual(this);
            if (source != null && source.CompositionTarget != null)
            {
                var screenPt = rootCanvas.PointToScreen(currentSelection.TopLeft);
                dipLocation = source.CompositionTarget.TransformFromDevice.Transform(screenPt);
            }
            else
            {
                dipLocation = currentSelection.TopLeft;
            }
        }
        else if (action != CaptureAction.Cancel)
        {
            action = CaptureAction.Cancel;
        }

        lastAction = action;
        Close();
        if (onComplete != null) onComplete(action, cropped, dipLocation);
        else retainedTestCrop = cropped;
    }

    internal CaptureAction LastAction { get { return lastAction; } }

    internal Button FindActionButtonForTest(string label)
    {
        for (int i = 0; i < barStack.Children.Count; i++)
        {
            var btn = barStack.Children[i] as Button;
            if (btn != null && btn.Content != null && string.Equals(btn.Content.ToString(), label, StringComparison.Ordinal))
                return btn;
        }
        return null;
    }

    internal Bitmap TakeTestCrop()
    {
        var bmp = retainedTestCrop;
        retainedTestCrop = null;
        return bmp;
    }

    internal string[] ActionButtonLabels
    {
        get
        {
            var labels = new string[barStack.Children.Count];
            for (int i = 0; i < barStack.Children.Count; i++)
            {
                var btn = barStack.Children[i] as Button;
                labels[i] = btn != null && btn.Content != null ? btn.Content.ToString() : "";
            }
            return labels;
        }
    }

    internal void PrepareSelectionForTest(Rect selectionDip)
    {
        hasSelection = true;
        UpdateSelection(selectionDip);
        PositionActionBar(currentSelection);
    }

    private static Button BarButton(string text, Action onClick)
    {
        var button = new Button
        {
            Content = text,
            Foreground = System.Windows.Media.Brushes.White,
            Background = System.Windows.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(9, 4, 9, 4),
            FontSize = 13,
            Cursor = Cursors.Hand
        };
        button.Click += delegate { onClick(); };
        return button;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
}
