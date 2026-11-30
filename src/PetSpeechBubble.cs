using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

internal sealed partial class ShuanglingDesktop
{
    private Window speechWindow;
    private Border speechCard;
    private TextBlock speechText;
    private Polygon speechTail;
    private IntPtr speechHandle;
    private long speechUntil;

    private void SpeakDialogue(string words, bool audible)
    {
        if (handle != IntPtr.Zero && IsVisible)
        {
            if (speechWindow == null) BuildSpeechWindow();
            companionEffect.Visibility = Visibility.Collapsed;
            speechText.Text = words;
            speechUntil = clock.ElapsedMilliseconds + Clamp(1700 + words.Length * 115, 2600, 6200);
            if (!speechWindow.IsVisible) speechWindow.Show();
            speechWindow.UpdateLayout();
            PositionSpeechBubble();
        }
        if (audible) Talk(words);
    }

    private void BuildSpeechWindow()
    {
        var paper = new SolidColorBrush(Color.FromRgb(255, 251, 255));
        var line = new SolidColorBrush(Color.FromRgb(158, 127, 186));
        speechText = new TextBlock {
            Foreground = new SolidColorBrush(Color.FromRgb(65, 42, 81)),
            FontSize = 13, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            MaxWidth = 178
        };
        speechCard = new Border {
            Background = paper, BorderBrush = line, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(0, 0, 0, 6), Child = speechText
        };
        speechTail = new Polygon {
            Fill = paper, Stroke = line, StrokeThickness = 1,
            Points = new PointCollection { new Point(0, 0), new Point(6, 6), new Point(12, 0) },
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            RenderTransformOrigin = new Point(0.5, 0.5)
        };
        var face = new Grid();
        face.Children.Add(speechCard);
        face.Children.Add(speechTail);
        speechWindow = new Window {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            ShowInTaskbar = false, ShowActivated = false, Focusable = false, Topmost = Topmost,
            SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            IsHitTestVisible = false, Content = face
        };
        var helper = new WindowInteropHelper(speechWindow);
        helper.Owner = handle;
        speechWindow.SourceInitialized += delegate {
            speechHandle = helper.Handle;
            const int extendedStyle = -20;
            const int transparent = 0x20, toolWindow = 0x80, noActivate = 0x08000000;
            SetSpeechWindowStyle(speechHandle, extendedStyle,
                GetWindowLong(speechHandle, extendedStyle) | transparent | toolWindow | noActivate);
        };
        speechWindow.Closed += delegate { speechWindow = null; speechHandle = IntPtr.Zero; };
    }

    private void PositionSpeechBubble()
    {
        if (speechWindow == null || !speechWindow.IsVisible || speechHandle == IntPtr.Zero) return;
        ScreenRect host, card;
        if (!GetWindowRect(handle, out host) || !GetWindowRect(speechHandle, out card)) return;
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf(typeof(MonitorInfo)) };
        if (!GetMonitorInfo(MonitorFromWindow(handle, 2), ref info)) return;
        int height = card.Bottom - card.Top, width = card.Right - card.Left;
        if (width <= 0 || height <= 0) return;
        int preferred = host.Top - height + 10;
        bool underneath = preferred < info.WorkArea.Top;
        VerticalAlignment tailSide = underneath ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        if (speechTail.VerticalAlignment != tailSide)
        {
            speechTail.VerticalAlignment = tailSide;
            speechTail.RenderTransform = underneath ? new RotateTransform(180) : Transform.Identity;
            speechCard.Margin = underneath ? new Thickness(0, 6, 0, 0) : new Thickness(0, 0, 0, 6);
        }
        if (speechWindow.Topmost != Topmost) speechWindow.Topmost = Topmost;
        int x = Clamp((host.Left + host.Right - width) / 2, info.WorkArea.Left, info.WorkArea.Right - width);
        int y = Clamp(underneath ? host.Bottom - 7 : preferred, info.WorkArea.Top, info.WorkArea.Bottom - height);
        IntPtr previous = GetPreviousWindow(handle, 3);
        bool reorder = !Topmost && previous != speechHandle;
        if (reorder && previous != IntPtr.Zero && (GetWindowLong(previous, -20) & 0x8) != 0) previous = IntPtr.Zero;
        if (reorder || x != card.Left || y != card.Top)
            SetWindowPos(speechHandle, reorder ? previous : IntPtr.Zero, x, y, 0, 0, reorder ? 0x211u : 0x215u);
    }

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetSpeechWindowStyle(IntPtr window, int index, int style);
}
