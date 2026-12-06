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
    private readonly RotateTransform speechTailRotation = new RotateTransform();
    private readonly TranslateTransform speechTailShift = new TranslateTransform();
    private IntPtr speechHandle;
    private long speechUntil;

    private void SpeakDialogue(string words, bool audible, Func<bool> reminderEligible = null)
    {
        if (handle != IntPtr.Zero && IsVisible)
        {
            if (speechWindow == null) BuildSpeechWindow();
            companionEffect.Visibility = Visibility.Collapsed;
            reminderBubble = reminderEligible != null;
            speechText.Text = words;
            speechUntil = clock.ElapsedMilliseconds + Clamp(1700 + words.Length * 115, 2600, 6200);
            if (!speechWindow.IsVisible) speechWindow.Show();
            speechWindow.UpdateLayout();
            PositionSpeechBubble();
        }
        if (audible && (reminderEligible == null || reminderEligible())) Talk(words, reminderEligible != null);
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
        var tailTransform = new TransformGroup();
        tailTransform.Children.Add(speechTailRotation);
        tailTransform.Children.Add(speechTailShift);
        speechTail.RenderTransform = tailTransform;
        var face = new Grid();
        face.Children.Add(speechCard);
        face.Children.Add(speechTail);
        speechWindow = new Window {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            ShowInTaskbar = false, ShowActivated = false, Focusable = false, Topmost = Topmost,
            SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            IsHitTestVisible = false, Content = face
        };
        // An owned WPF window can raise its owner when shown. Keep pet and speech
        // independent so opening a bubble never lifts the pet above its cover.
        var helper = new WindowInteropHelper(speechWindow);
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
        ScreenRect wall = new ScreenRect();
        bool onEdge = hasPeek && !peekPopped && !peekApproaching && TryReadForeground(peekOwner, out wall);
        var visual = PresentationSource.FromVisual(speechWindow);
        double scale = visual == null || visual.CompositionTarget == null ? 1 : visual.CompositionTarget.TransformToDevice.M11;
        int sideWidth = !onEdge ? 0 : peek.Edge == WallEdge.Right ? wall.Left - info.WorkArea.Left :
            peek.Edge == WallEdge.Left ? info.WorkArea.Right - wall.Right : 0;
        double maxText = sideWidth >= 54 * scale ? Math.Min(178, Math.Floor((sideWidth - 8) / scale - 22)) : 178;
        if (Math.Abs(speechText.MaxWidth - maxText) > 0.5)
        {
            speechText.MaxWidth = maxText;
            speechWindow.UpdateLayout();
            if (!GetWindowRect(speechHandle, out card)) return;
        }
        int height = card.Bottom - card.Top, width = card.Right - card.Left;
        if (width <= 0 || height <= 0) return;
        var placement = LocateSpeech(host, info.WorkArea, onEdge ? (ScreenRect?)wall : null, peek.Edge, width, height);
        VerticalAlignment tailSide = placement.TailUp ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        if (speechTail.VerticalAlignment != tailSide)
        {
            speechTail.VerticalAlignment = tailSide;
            speechTailRotation.Angle = placement.TailUp ? 180 : 0;
            speechCard.Margin = placement.TailUp ? new Thickness(0, 6, 0, 0) : new Thickness(0, 0, 0, 6);
        }
        speechTailShift.X = placement.TailOffset / scale;
        if (speechWindow.Topmost != Topmost) speechWindow.Topmost = Topmost;
        IntPtr previous = GetPreviousWindow(handle, 3);
        bool reorder = !Topmost && previous != speechHandle;
        if (reorder && previous != IntPtr.Zero && (GetWindowLong(previous, -20) & 0x8) != 0) previous = IntPtr.Zero;
        if (reorder || placement.X != card.Left || placement.Y != card.Top)
            SetWindowPos(speechHandle, reorder ? previous : IntPtr.Zero, placement.X, placement.Y, 0, 0, reorder ? 0x211u : 0x215u);
    }

    private struct SpeechPlacement { public int X, Y, TailOffset; public bool TailUp; }

    private static SpeechPlacement LocateSpeech(ScreenRect pet, ScreenRect area, ScreenRect? occluder, WallEdge edge, int width, int height)
    {
        int face = (pet.Left + pet.Right) / 2;
        int above = pet.Top - height + 10;
        int below = pet.Bottom - 7;
        if (occluder.HasValue)
        {
            ScreenRect wall = occluder.Value;
            const int gap = 4;
            var spaces = new[] {
                new ScreenRect { Left = area.Left, Right = Math.Min(area.Right, wall.Left - gap), Top = area.Top, Bottom = area.Bottom },
                new ScreenRect { Left = Math.Max(area.Left, wall.Right + gap), Right = area.Right, Top = area.Top, Bottom = area.Bottom },
                new ScreenRect { Left = area.Left, Right = area.Right, Top = area.Top, Bottom = Math.Min(area.Bottom, wall.Top - gap) },
                new ScreenRect { Left = area.Left, Right = area.Right, Top = Math.Max(area.Top, wall.Bottom + gap), Bottom = area.Bottom }
            };
            int preferred = edge == WallEdge.Right ? 0 : edge == WallEdge.Left ? 1 : edge == WallEdge.Below ? 2 : 3;
            if (preferred == 0) face = Math.Min(face, wall.Left - 10);
            if (preferred == 1) face = Math.Max(face, wall.Right + 10);
            int bestScore = int.MaxValue;
            SpeechPlacement best = new SpeechPlacement();
            int faceY = pet.Top + (pet.Bottom - pet.Top) / 3;
            for (int i = 0; i < spaces.Length; i++)
            {
                ScreenRect space = spaces[i];
                if (space.Right - space.Left < width || space.Bottom - space.Top < height) continue;
                bool underneath = i == 3 || i != 2 && above < space.Top && below + height <= space.Bottom;
                int x = Clamp(face - width / 2, space.Left, space.Right - width);
                int y = Clamp(underneath ? below : above, space.Top, space.Bottom - height);
                int score = Math.Abs(x + width / 2 - face) + Math.Abs(y + height / 2 - faceY);
                if (i != preferred) score += 10000;
                if (score >= bestScore) continue;
                bestScore = score;
                best = MakeSpeechPlacement(x, y, width, face, underneath);
            }
            if (bestScore != int.MaxValue) return best;
        }
        bool normalBelow = above < area.Top;
        return MakeSpeechPlacement(Clamp(face - width / 2, area.Left, Math.Max(area.Left, area.Right - width)),
            Clamp(normalBelow ? below : above, area.Top, Math.Max(area.Top, area.Bottom - height)), width, face, normalBelow);
    }

    private static SpeechPlacement MakeSpeechPlacement(int x, int y, int width, int face, bool below)
    {
        int tailLimit = Math.Max(0, width / 2 - 13);
        return new SpeechPlacement { X = x, Y = y, TailUp = below,
            TailOffset = Clamp(face - (x + width / 2), -tailLimit, tailLimit) };
    }

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetSpeechWindowStyle(IntPtr window, int index, int style);
}
