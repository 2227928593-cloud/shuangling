using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

internal sealed partial class ShuanglingDesktop
{
    private Window toyWindow;
    private IntPtr toyHandle;
    private RotateTransform toySpin;
    private long toyStarted;
    private ScreenRect toyArea, toyOrigin;
    private int toyGoalX, toyDirection, toyDiameter;

    private void AddToyMenu(ContextMenu menu)
    {
        var toss = new MenuItem { Header = "抛个绒球" };
        toss.Click += delegate { TossToy(); };
        menu.Items.Add(toss);
        menu.Opened += delegate { toss.IsEnabled = !lifeSleeping && !recycleBusy && !recycleHover; };
    }

    private void TossToy()
    {
        if (lifeSleeping || recycleBusy || recycleHover || handle == IntPtr.Zero) return;
        if (foregroundFullScreen && !Topmost) return;
        SuspendAutonomy();
        InterruptLifestyle();
        LeaveTaskbar(true);
        if (!ReadWalkArea(out toyOrigin, out toyArea)) return;
        int width = toyOrigin.Right - toyOrigin.Left;
        int rightLimit = toyArea.Right - width;
        if (rightLimit <= toyArea.Left || width <= 0) return;
        int leftRoom = toyOrigin.Left - toyArea.Left;
        int rightRoom = rightLimit - toyOrigin.Left;
        toyDirection = rightRoom >= leftRoom ? 1 : -1;
        toyGoalX = Clamp(toyOrigin.Left + toyDirection * width * 2, toyArea.Left, rightLimit);
        toyDiameter = Math.Max(14, width / 5);
        ClearPeek();
        UpdatePeekVisual(clock.ElapsedMilliseconds);
        seatedWindow = IntPtr.Zero;
        ResetClickSequence();
        picture.RenderTransform = Transform.Identity;
        SetWindowPos(handle, Topmost ? new IntPtr(-1) : IntPtr.Zero, 0, 0, 0, 0, 0x213);
        toyStarted = clock.ElapsedMilliseconds;
        toySpin = new RotateTransform(0, 16, 16);
        toyWindow = new Window {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            ShowInTaskbar = false, ShowActivated = false, Focusable = false, Topmost = Topmost,
            ResizeMode = ResizeMode.NoResize, IsHitTestVisible = false,
            Width = Width / 5, Height = Width / 5, Left = Left, Top = Top,
            Opacity = 0, Content = MakeYarnBall(toySpin)
        };
        toyWindow.SourceInitialized += delegate {
            toyHandle = new WindowInteropHelper(toyWindow).Handle;
            const int extendedStyle = -20, clickThroughTool = 0x080000A0;
            SetSpeechWindowStyle(toyHandle, extendedStyle, GetWindowLong(toyHandle, extendedStyle) | clickThroughTool);
        };
        toyWindow.Show();
        Play(Inspect);
    }

    private static Viewbox MakeYarnBall(RotateTransform spin)
    {
        var canvas = new Canvas { Width = 32, Height = 32, RenderTransform = spin };
        var wool = new RadialGradientBrush(Color.FromRgb(249, 218, 252), Color.FromRgb(148, 98, 188)) {
            GradientOrigin = new Point(0.32, 0.27)
        };
        var ball = new Ellipse { Width = 29, Height = 29, Fill = wool,
            Stroke = new SolidColorBrush(Color.FromRgb(111, 72, 140)), StrokeThickness = 1.2 };
        Canvas.SetLeft(ball, 1.5);
        Canvas.SetTop(ball, 1.5);
        canvas.Children.Add(ball);
        var thread = new System.Windows.Shapes.Path {
            Data = Geometry.Parse("M 5,8 Q 12,10 20,23 M 7,6 Q 18,11 23,23 M 10,4 Q 20,8 26,20 M 3,16 Q 10,13 14,13 M 3,19 Q 10,15 16,16 M 5,23 Q 13,17 18,19 M 11,28 Q 18,20 28,19 M 16,29 Q 22,23 27,23"),
            Stroke = new SolidColorBrush(Color.FromRgb(139, 90, 167)), StrokeThickness = 1,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
        };
        canvas.Children.Add(thread);
        return new Viewbox { Child = canvas };
    }

    private bool TickToy(long now)
    {
        if (toyWindow == null) return false;
        long elapsed = now - toyStarted;
        if (elapsed >= 3700 || pressed || dragging || lifeSleeping || recycleBusy ||
            recycleHover || hasPeek || (foregroundFullScreen && !Topmost))
        {
            CancelToy();
            return false;
        }

        int width = toyOrigin.Right - toyOrigin.Left, height = toyOrigin.Bottom - toyOrigin.Top;
        double toss = Math.Max(0, Math.Min(1, elapsed / 730.0));
        double chase = EasePeek((elapsed - 290) / 1520.0);
        int petX = (int)Math.Round(toyOrigin.Left + (toyGoalX - toyOrigin.Left) * chase);
        int petY = Clamp(toyOrigin.Top, toyArea.Top, Math.Max(toyArea.Top, toyArea.Bottom - height));
        PositionPet(IntPtr.Zero, petX, petY);

        int moving = toyDirection > 0 ? MoveRight : MoveLeft;
        int pose = elapsed < 290 ? Inspect : elapsed < 1810 ? moving : elapsed < 3090 ? Wave : Inspect;
        if (state != pose) Play(pose);
        if (now >= frameDeadline)
        {
            frame = (frame + 1) % Timings[state].Length;
            frameDeadline = now + Timings[state][frame];
        }
        picture.Source = sprites[state, frame];
        double tapTime = Math.Max(0, Math.Min(2, (elapsed - 1810) / 630.0));
        double bounce = Math.Abs(Math.Sin(Math.PI * tapTime));
        if (tapTime > 1) bounce *= 0.65;
        double start = toyOrigin.Left + width * (0.5 + toyDirection * 0.16);
        double target = toyGoalX + width * (0.5 + toyDirection * 0.29);
        double centerX = start + (target - start) * toss + toyDirection * bounce * width * 0.15;
        double centerY = petY + height * (0.86 - 0.25 * (1 - toss) - 0.49 * Math.Sin(Math.PI * toss) - 0.33 * bounce);
        int x = Clamp((int)Math.Round(centerX - toyDiameter / 2.0), toyArea.Left, toyArea.Right - toyDiameter);
        int y = Clamp((int)Math.Round(centerY - toyDiameter / 2.0), toyArea.Top, toyArea.Bottom - toyDiameter);
        toySpin.Angle = toyDirection * (toss * 415 + tapTime * 140);
        toyWindow.Opacity = Math.Min(1, (3700 - elapsed) / 460.0);
        if (toyWindow.Topmost != Topmost) toyWindow.Topmost = Topmost;
        SetWindowPos(toyHandle, handle, x, y, toyDiameter, toyDiameter, 0x210);
        return true;
    }

    private void CancelToy()
    {
        if (toyWindow == null) return;
        toyWindow.Close();
        toyWindow = null;
        toyHandle = IntPtr.Zero;
        Play(Idle);
    }
}