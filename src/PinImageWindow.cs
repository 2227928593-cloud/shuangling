using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

internal sealed class PinImageWindow : Window
{
    private const double OuterMargin = 8.0;
    private const double FrameThickness = 1.0;
    private const double EdgeDragMargin = 6.0;

    private readonly Bitmap bitmap;
    private readonly BitmapSource imageSource;
    private readonly ILocalImageOcr ocr;
    private readonly Action closeAllAction;
    private readonly Action<string> sendToChatAction;
    private readonly Action<string> sendToTodoAction;
    private readonly System.Windows.Point? initialLocationDip;
    private readonly System.Windows.Controls.Image imageView;
    private readonly Canvas selectionCanvas;
    private readonly Border shadowBorder;
    private readonly Border frameBorder;
    private readonly Border toastBorder;
    private readonly TextBlock toastText;
    private readonly MenuItem topMenuItem;
    private readonly MenuItem copySelectedMenuItem;
    private readonly MenuItem copyAllMenuItem;
    private readonly MenuItem sendToChatMenuItem;
    private readonly MenuItem sendToTodoMenuItem;
    private readonly Separator bridgeSeparator;
    private readonly DispatcherTimer toastTimer;

    private double dpiScaleX = 1.0;
    private double dpiScaleY = 1.0;
    private double scale = 1.0;
    private bool ocrStarted;
    private bool ocrBusy;
    private bool draggingText;
    private System.Windows.Point dragStartPx;
    private OcrRecognitionResult ocrResult;
    private Task ocrReadyTask = Task.FromResult(0);
    private HashSet<int> selectedIndices = new HashSet<int>();

    internal double CurrentScale { get { return scale; } }
    internal OcrWordBox[] Words { get { return ocrResult == null ? new OcrWordBox[0] : ocrResult.Words; } }
    internal Task OcrReadyTask { get { return ocrReadyTask; } }
    internal string OcrEngineTag { get { return ocrResult == null ? "" : ocrResult.LanguageTag; } }
    internal bool HasSelection { get { return selectedIndices.Count > 0; } }
    internal Thickness BorderPixelThickness { get { return frameBorder.BorderThickness; } }
    internal BitmapScalingMode CurrentBitmapScalingMode { get { return RenderOptions.GetBitmapScalingMode(imageView); } }
    internal Canvas SelectionCanvasOverlay { get { return selectionCanvas; } }

    internal int OverlayButtonCount
    {
        get { return CountButtons(frameBorder); }
    }

    private static int CountButtons(DependencyObject node)
    {
        if (node == null) return 0;
        int count = node is Button ? 1 : 0;
        foreach (object child in LogicalTreeHelper.GetChildren(node))
        {
            var dep = child as DependencyObject;
            if (dep != null) count += CountButtons(dep);
        }
        return count;
    }

    internal bool HasParentDropShadowOnImage
    {
        get
        {
            DependencyObject current = imageView;
            while (current != null)
            {
                var ui = current as UIElement;
                if (ui != null && ui.Effect is DropShadowEffect) return true;
                current = LogicalTreeHelper.GetParent(current) ?? VisualTreeHelper.GetParent(current);
            }
            return false;
        }
    }

    public PinImageWindow(Bitmap sourceBitmap, System.Windows.Point? locationDip, ILocalImageOcr ocrEngine,
        Action onCloseAll, Action<string> onSendToChat = null, Action<string> onSendToTodo = null)
    {
        if (sourceBitmap == null) throw new ArgumentNullException("sourceBitmap");
        bitmap = new Bitmap(sourceBitmap);
        imageSource = ScreenCapture.ToBitmapSource(bitmap);
        ocr = ocrEngine ?? new HybridLocalImageOcr();
        closeAllAction = onCloseAll;
        sendToChatAction = onSendToChat;
        sendToTodoAction = onSendToTodo;
        initialLocationDip = locationDip;

        Title = "霜铃贴图";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Manual;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        imageView = new System.Windows.Controls.Image
        {
            Source = imageSource,
            Stretch = Stretch.Fill,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(imageView, BitmapScalingMode.NearestNeighbor);

        selectionCanvas = new Canvas
        {
            Background = System.Windows.Media.Brushes.Transparent,
            IsHitTestVisible = true,
            ClipToBounds = true
        };
        selectionCanvas.MouseLeftButtonDown += OnSelectionMouseDown;
        selectionCanvas.MouseMove += OnSelectionMouseMove;
        selectionCanvas.MouseLeftButtonUp += OnSelectionMouseUp;
        selectionCanvas.LostMouseCapture += delegate { draggingText = false; };

        var mediaGrid = new Grid { ClipToBounds = true, SnapsToDevicePixels = true };
        mediaGrid.Children.Add(imageView);
        mediaGrid.Children.Add(selectionCanvas);

        toastText = new TextBlock
        {
            Foreground = System.Windows.Media.Brushes.White,
            FontSize = 12,
            TextWrapping = TextWrapping.NoWrap
        };
        toastBorder = new Border
        {
            Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(215, 24, 26, 36)),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(8, 8, 8, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Child = toastText
        };

        var rootGrid = new Grid { SnapsToDevicePixels = true };
        rootGrid.Children.Add(mediaGrid);
        rootGrid.Children.Add(toastBorder);
        rootGrid.MouseLeftButtonDown += OnRootMouseDown;

        shadowBorder = new Border
        {
            Margin = new Thickness(OuterMargin),
            Background = SystemParameters.HighContrast
                ? System.Windows.SystemColors.WindowBrush
                : System.Windows.Media.Brushes.White,
            IsHitTestVisible = false,
            Effect = SystemParameters.HighContrast ? null : new DropShadowEffect
            {
                Color = System.Windows.Media.Colors.Black,
                BlurRadius = 10,
                ShadowDepth = 2,
                Opacity = 0.35
            }
        };

        frameBorder = new Border
        {
            BorderThickness = new Thickness(FrameThickness),
            BorderBrush = SystemParameters.HighContrast
                ? System.Windows.SystemColors.HighlightBrush
                : new SolidColorBrush(System.Windows.Media.Color.FromRgb(109, 93, 246)),
            Background = System.Windows.Media.Brushes.Transparent,
            Padding = new Thickness(0),
            Margin = new Thickness(OuterMargin),
            SnapsToDevicePixels = true,
            Child = rootGrid
        };

        var shellGrid = new Grid();
        shellGrid.Children.Add(shadowBorder);
        shellGrid.Children.Add(frameBorder);
        Content = shellGrid;

        var menu = new ContextMenu();
        topMenuItem = new MenuItem { Header = "始终置顶 (P)", IsCheckable = true, IsChecked = true };
        topMenuItem.Click += delegate { SetPinnedTopmost(!Topmost); };
        copySelectedMenuItem = new MenuItem { Header = "复制选中文字 (Ctrl+C)" };
        copySelectedMenuItem.Click += delegate { CopySelectedText(); };
        copyAllMenuItem = new MenuItem { Header = "复制全部文字" };
        copyAllMenuItem.Click += async delegate { await CopyAllTextAsync(); };
        bridgeSeparator = new Separator();
        sendToChatMenuItem = new MenuItem { Header = "发全部文字到聊天框" };
        sendToChatMenuItem.Click += async delegate { await SendTextToChatAsync(); };
        sendToTodoMenuItem = new MenuItem { Header = "全部文字填入明日待办…" };
        sendToTodoMenuItem.Click += async delegate { await SendTextToTodoAsync(); };
        var copyImgItem = new MenuItem { Header = "复制图片" };
        copyImgItem.Click += delegate { CopyImage(); };
        var saveItem = new MenuItem { Header = "保存为 PNG…" };
        saveItem.Click += delegate { SavePng(); };
        var resetScaleItem = new MenuItem { Header = "恢复 100% 大小" };
        resetScaleItem.Click += delegate { SetScale(1.0); ShowToast("缩放 100%"); };
        var closeItem = new MenuItem { Header = "关闭贴图 (Esc)" };
        closeItem.Click += delegate { Close(); };
        var closeAllItem = new MenuItem { Header = "关闭全部贴图" };
        closeAllItem.Click += delegate { if (closeAllAction != null) closeAllAction(); else Close(); };

        menu.Items.Add(topMenuItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(copySelectedMenuItem);
        menu.Items.Add(copyAllMenuItem);
        menu.Items.Add(bridgeSeparator);
        menu.Items.Add(sendToChatMenuItem);
        menu.Items.Add(sendToTodoMenuItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(copyImgItem);
        menu.Items.Add(saveItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(resetScaleItem);
        menu.Items.Add(closeItem);
        menu.Items.Add(closeAllItem);
        menu.Opened += delegate { RefreshMenuStates(); };
        frameBorder.ContextMenu = menu;

        toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.4) };
        toastTimer.Tick += delegate {
            toastTimer.Stop();
            toastBorder.Visibility = Visibility.Collapsed;
        };

        MouseDown += delegate(object sender, MouseButtonEventArgs e) {
            if (e.ChangedButton == MouseButton.Middle)
            {
                Close();
                e.Handled = true;
            }
        };
        MouseWheel += OnPinMouseWheel;
        KeyDown += OnPinKeyDown;

        ApplyInitialBounds();
        RefreshMenuStates();

        SourceInitialized += delegate {
            var source = PresentationSource.FromVisual(this);
            if (source != null && source.CompositionTarget != null)
            {
                var m = source.CompositionTarget.TransformFromDevice;
                if (m.M11 > 0 && m.M22 > 0)
                {
                    dpiScaleX = 1.0 / m.M11;
                    dpiScaleY = 1.0 / m.M22;
                    ApplyInitialBounds();
                }
            }
        };

        Loaded += delegate { EnsureBackgroundOcrStarted(); };

        Closed += delegate {
            toastTimer.Stop();
            bitmap.Dispose();
        };
    }

    internal Task EnsureBackgroundOcrStarted()
    {
        if (!ocrStarted)
        {
            ocrStarted = true;
            ocrReadyTask = RunBackgroundOcrAsync();
        }
        return ocrReadyTask;
    }

    private async Task RunBackgroundOcrAsync()
    {
        if (ocrResult != null || ocrBusy) return;
        ocrBusy = true;
        try
        {
            var result = await ocr.RecognizeAsync(bitmap);
            ocrResult = result;
            if (result != null && !string.IsNullOrEmpty(result.ErrorMessage))
            {
                ShowToast(result.ErrorMessage);
            }
        }
        catch (Exception)
        {
            ocrResult = new OcrRecognitionResult(new OcrWordBox[0], "", "本地文字识别失败，请重试。");
        }
        finally
        {
            ocrBusy = false;
        }
    }

    private void ApplyInitialBounds()
    {
        var area = SystemParameters.WorkArea;
        double baseW = bitmap.Width / dpiScaleX;
        double baseH = bitmap.Height / dpiScaleY;
        double fit = 1.0;
        double maxW = Math.Max(120.0, area.Width * 0.85);
        double maxH = Math.Max(120.0, area.Height * 0.85);
        if (baseW > maxW || baseH > maxH)
        {
            fit = Math.Max(0.25, Math.Min(maxW / baseW, maxH / baseH));
        }
        scale = fit;
        ApplyScaleGeometry();

        double offset = OuterMargin + FrameThickness;
        double rawLeft = initialLocationDip.HasValue
            ? initialLocationDip.Value.X - offset
            : area.Left + Math.Max(12.0, (area.Width - Width) * 0.5);
        double rawTop = initialLocationDip.HasValue
            ? initialLocationDip.Value.Y - offset
            : area.Top + Math.Max(12.0, (area.Height - Height) * 0.5);

        Left = Math.Round(rawLeft * dpiScaleX) / dpiScaleX;
        Top = Math.Round(rawTop * dpiScaleY) / dpiScaleY;
    }

    internal void SetScale(double nextScale)
    {
        scale = Math.Max(0.25, Math.Min(4.0, nextScale));
        ApplyScaleGeometry();
        RedrawOverlay();
    }

    private void ApplyScaleGeometry()
    {
        double w = Math.Max(64.0, bitmap.Width * scale / dpiScaleX);
        double h = Math.Max(48.0, bitmap.Height * scale / dpiScaleY);
        imageView.Width = w;
        imageView.Height = h;
        selectionCanvas.Width = w;
        selectionCanvas.Height = h;
        double chrome = (OuterMargin + FrameThickness) * 2.0;
        Width = w + chrome;
        Height = h + chrome;
        RenderOptions.SetBitmapScalingMode(
            imageView,
            Math.Abs(scale - 1.0) < 0.001 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
    }

    internal void SetPinnedTopmost(bool pinned)
    {
        Topmost = pinned;
        topMenuItem.IsChecked = Topmost;
        ShowToast(pinned ? "已置顶" : "已取消置顶");
    }

    private void RefreshMenuStates()
    {
        bool hasSel = selectedIndices.Count > 0;
        bool hasTextOrPending = hasSel || ocrResult == null || ocrResult.Words.Length > 0;
        topMenuItem.IsChecked = Topmost;
        copySelectedMenuItem.IsEnabled = hasSel;
        copyAllMenuItem.IsEnabled = ocrResult == null || ocrResult.Words.Length > 0;
        bool canBridge = sendToChatAction != null || sendToTodoAction != null;
        bridgeSeparator.Visibility = canBridge ? Visibility.Visible : Visibility.Collapsed;
        sendToChatMenuItem.Visibility = sendToChatAction != null ? Visibility.Visible : Visibility.Collapsed;
        sendToTodoMenuItem.Visibility = sendToTodoAction != null ? Visibility.Visible : Visibility.Collapsed;
        sendToChatMenuItem.Header = hasSel ? "发选中文字到聊天框" : "发全部文字到聊天框";
        sendToTodoMenuItem.Header = hasSel ? "选字填入明日待办…" : "全部文字填入明日待办…";
        sendToChatMenuItem.IsEnabled = hasTextOrPending;
        sendToTodoMenuItem.IsEnabled = hasTextOrPending;
    }

    internal void SelectByImagePoints(System.Windows.Point startInImagePx, System.Windows.Point endInImagePx)
    {
        selectedIndices = LocalImageOcr.ComputeSelection(Words, startInImagePx, endInImagePx);
        RedrawOverlay();
    }

    internal void ClearSelection()
    {
        if (selectedIndices.Count == 0) return;
        selectedIndices.Clear();
        RedrawOverlay();
    }

    internal string GetSelectedText()
    {
        return LocalImageOcr.JoinSelection(Words, selectedIndices);
    }

    internal string GetAllText()
    {
        var all = new List<int>(Words.Length);
        for (int i = 0; i < Words.Length; i++) all.Add(i);
        return LocalImageOcr.JoinSelection(Words, all);
    }

    private void RedrawOverlay()
    {
        selectionCanvas.Children.Clear();
        if (selectedIndices.Count == 0 || Words.Length == 0) return;

        double sx = selectionCanvas.Width / Math.Max(1.0, (double)bitmap.Width);
        double sy = selectionCanvas.Height / Math.Max(1.0, (double)bitmap.Height);
        var selFill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(95, 59, 130, 246));

        foreach (int idx in selectedIndices)
        {
            if (idx < 0 || idx >= Words.Length) continue;
            var mapped = LocalImageOcr.MapRect(Words[idx].Bounds, sx, sy);
            var box = new Border
            {
                Width = Math.Max(2.0, mapped.Width),
                Height = Math.Max(2.0, mapped.Height),
                Background = selFill,
                CornerRadius = new CornerRadius(2),
                IsHitTestVisible = false
            };
            Canvas.SetLeft(box, mapped.X);
            Canvas.SetTop(box, mapped.Y);
            selectionCanvas.Children.Add(box);
        }
    }

    private bool IsInEdgeDragZone(System.Windows.Point dip)
    {
        if (selectionCanvas.Width < EdgeDragMargin * 3.0 || selectionCanvas.Height < EdgeDragMargin * 3.0)
            return false;
        return dip.X < EdgeDragMargin ||
               dip.Y < EdgeDragMargin ||
               dip.X > selectionCanvas.Width - EdgeDragMargin ||
               dip.Y > selectionCanvas.Height - EdgeDragMargin;
    }

    private System.Windows.Point DipToImagePx(System.Windows.Point dip)
    {
        double sx = Math.Max(1.0, (double)bitmap.Width) / Math.Max(1.0, selectionCanvas.Width);
        double sy = Math.Max(1.0, (double)bitmap.Height) / Math.Max(1.0, selectionCanvas.Height);
        return new System.Windows.Point(
            Math.Max(0.0, Math.Min(bitmap.Width, dip.X * sx)),
            Math.Max(0.0, Math.Min(bitmap.Height, dip.Y * sy)));
    }

    private void OnRootMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.ClickCount == 2 && (Keyboard.Modifiers & ModifierKeys.Alt) == 0)
        {
            Close();
            e.Handled = true;
            return;
        }
        try { DragMove(); }
        catch (InvalidOperationException) { }
        e.Handled = true;
    }

    private void OnSelectionMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        var dip = e.GetPosition(selectionCanvas);
        var posPx = DipToImagePx(dip);
        bool altDown = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        int hit = altDown || IsInEdgeDragZone(dip) ? -1 : LocalImageOcr.HitWord(Words, posPx, 3.0);

        if (hit < 0)
        {
            ClearSelection();
            if (e.ClickCount == 2 && !altDown)
            {
                Close();
                e.Handled = true;
                return;
            }
            try { DragMove(); }
            catch (InvalidOperationException) { }
            e.Handled = true;
            return;
        }

        if (e.ClickCount == 2)
        {
            selectedIndices.Clear();
            int targetLine = Words[hit].LineIndex;
            for (int i = 0; i < Words.Length; i++)
            {
                if (Words[i].LineIndex == targetLine) selectedIndices.Add(i);
            }
            RedrawOverlay();
            string lineText = GetSelectedText();
            if (!string.IsNullOrEmpty(lineText))
                ShowToast("已选中本行 " + lineText.Length + " 字 · Ctrl+C 复制");
            e.Handled = true;
            return;
        }

        draggingText = true;
        dragStartPx = posPx;
        selectionCanvas.CaptureMouse();
        SelectByImagePoints(dragStartPx, dragStartPx);
        e.Handled = true;
    }

    private void OnSelectionMouseMove(object sender, MouseEventArgs e)
    {
        var dip = e.GetPosition(selectionCanvas);
        var posPx = DipToImagePx(dip);
        if (draggingText)
        {
            SelectByImagePoints(dragStartPx, posPx);
            return;
        }
        bool overText = !IsInEdgeDragZone(dip) && LocalImageOcr.HitWord(Words, posPx, 3.0) >= 0;
        selectionCanvas.Cursor = overText ? Cursors.IBeam : Cursors.Arrow;
    }

    private void OnSelectionMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!draggingText) return;
        draggingText = false;
        if (selectionCanvas.IsMouseCaptured) selectionCanvas.ReleaseMouseCapture();
        SelectByImagePoints(dragStartPx, DipToImagePx(e.GetPosition(selectionCanvas)));
        string selected = GetSelectedText();
        if (!string.IsNullOrEmpty(selected))
        {
            ShowToast("已选中 " + selected.Length + " 字 · Ctrl+C 复制");
        }
        e.Handled = true;
    }

    private void OnPinMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            double next = Math.Max(0.3, Math.Min(1.0, Opacity + (e.Delta > 0 ? 0.08 : -0.08)));
            Opacity = next;
            ShowToast("透明度 " + Math.Round(next * 100) + "%");
        }
        else
        {
            double factor = e.Delta > 0 ? 1.1 : 1.0 / 1.1;
            SetScale(scale * factor);
            ShowToast("缩放 " + Math.Round(scale * 100) + "%");
        }
        e.Handled = true;
    }

    private async void OnPinKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (selectedIndices.Count > 0) ClearSelection();
            else Close();
            e.Handled = true;
        }
        else if (e.Key == Key.P)
        {
            SetPinnedTopmost(!Topmost);
            e.Handled = true;
        }
        else if (e.Key == Key.C && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            if (selectedIndices.Count > 0) CopySelectedText();
            else CopyImage();
            e.Handled = true;
        }
        else if (e.Key == Key.A && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            await EnsureBackgroundOcrStarted();
            if (Words.Length > 0)
            {
                selectedIndices.Clear();
                for (int i = 0; i < Words.Length; i++) selectedIndices.Add(i);
                RedrawOverlay();
                ShowToast("已全选 " + Words.Length + " 处");
            }
            e.Handled = true;
        }
    }

    private void CopySelectedText()
    {
        string text = GetSelectedText();
        if (string.IsNullOrEmpty(text)) { ShowToast("请先选中文字"); return; }
        if (ScreenCapture.CopyTextToClipboard(text)) ShowToast("已复制 " + text.Length + " 字");
        else ShowToast("剪贴板被占用，请重试");
    }

    private async Task<string> ResolveActionTextAsync()
    {
        if (selectedIndices.Count > 0)
        {
            string selected = GetSelectedText();
            if (!string.IsNullOrEmpty(selected)) return selected;
        }
        await EnsureBackgroundOcrStarted();
        if (ocrResult != null && !string.IsNullOrEmpty(ocrResult.ErrorMessage))
        {
            ShowToast(ocrResult.ErrorMessage);
            return null;
        }
        string text = GetAllText();
        if (string.IsNullOrEmpty(text))
        {
            ShowToast("未识别到文字");
            return null;
        }
        return text;
    }

    internal async Task<bool> SendTextToChatAsync()
    {
        if (sendToChatAction == null) return false;
        string text = await ResolveActionTextAsync();
        if (string.IsNullOrEmpty(text)) return false;
        sendToChatAction(text);
        ShowToast("已填入霜铃聊天框");
        return true;
    }

    internal async Task<bool> SendTextToTodoAsync()
    {
        if (sendToTodoAction == null) return false;
        string text = await ResolveActionTextAsync();
        if (string.IsNullOrEmpty(text)) return false;
        sendToTodoAction(text);
        ShowToast("已打开明日待办预览");
        return true;
    }

    private async Task CopyAllTextAsync()
    {
        await EnsureBackgroundOcrStarted();
        if (ocrResult != null && !string.IsNullOrEmpty(ocrResult.ErrorMessage))
        {
            ShowToast(ocrResult.ErrorMessage);
            return;
        }
        string text = GetAllText();
        if (string.IsNullOrEmpty(text)) { ShowToast("未识别到文字"); return; }
        if (ScreenCapture.CopyTextToClipboard(text)) ShowToast("已复制全部 " + text.Length + " 字");
        else ShowToast("剪贴板被占用，请重试");
    }

    private void CopyImage()
    {
        if (ScreenCapture.CopyBitmapToClipboard(bitmap)) ShowToast("已复制图片");
        else ShowToast("剪贴板被占用，请重试");
    }

    private void SavePng()
    {
        var dialog = new SaveFileDialog
        {
            Title = "保存截图为 PNG",
            Filter = "PNG 图片 (*.png)|*.png",
            FileName = "霜铃截图-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png"
        };
        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                bitmap.Save(dialog.FileName, ImageFormat.Png);
                ShowToast("已保存 PNG");
            }
            catch (Exception)
            {
                ShowToast("保存失败，请检查目录权限");
            }
        }
    }

    private void ShowToast(string message)
    {
        toastText.Text = message;
        toastBorder.Visibility = Visibility.Visible;
        toastTimer.Stop();
        toastTimer.Start();
    }
}
