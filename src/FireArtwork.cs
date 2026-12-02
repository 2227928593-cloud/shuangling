using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal sealed class FireArtwork : FrameworkElement
{
    private readonly BitmapSource[] poses;
    private readonly BitmapSource icon;
    private readonly Point target;
    private readonly int direction;
    private readonly Brush[] plume = {
        new SolidColorBrush(Color.FromArgb(200, 236, 65, 31)),
        new SolidColorBrush(Color.FromArgb(237, 255, 151, 35)),
        new SolidColorBrush(Color.FromRgb(255, 239, 153))
    };
    private readonly Point[] seeds = new Point[42];
    private long elapsed, result = -1;
    private bool success;

    internal FireArtwork(BitmapSource[] poses, BitmapSource icon, Point target, bool faceLeft)
    {
        this.poses = poses;
        this.icon = icon;
        this.target = target;
        direction = faceLeft ? -1 : 1;
        var random = new Random(46);
        for (int i = 0; i < seeds.Length; i++) seeds[i] = new Point(random.NextDouble(), random.NextDouble());
    }

    internal void Animate(long milliseconds, long resultMilliseconds, bool recycled)
    {
        elapsed = milliseconds;
        result = resultMilliseconds;
        success = recycled;
        InvalidateVisual();
    }

    private static double Unit(double value) { return Math.Max(0, Math.Min(1, value)); }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double actorX = target.X - 106 * direction;
        double actorTop = Math.Max(-12, Math.Min(74, target.Y - 41));
        double hop = -Math.Sin(Math.PI * Unit(elapsed / 440.0)) * 13;
        var actor = new Rect(actorX - 50, actorTop + hop, 100, 108);
        var mouth = new Point(actorX + 2 * direction, actor.Y + 40);
        int pose = elapsed < 380 ? 0 : result < 0 ? 1 : success ? 3 : 0;
        dc.PushOpacity(Unit(elapsed / 175.0) * (result < 0 ? 1 : 1 - Unit((result - 1020) / 280.0)));
        dc.DrawImage(poses[pose], actor);
        dc.Pop();

        double vanish = success && result >= 0 ? Unit(result / 310.0) : 0;
        dc.PushOpacity(1 - vanish);
        dc.PushTransform(new RotateTransform(vanish * 15 * direction, target.X, target.Y));
        var paper = new Rect(target.X - 19, target.Y - 20, 38, 40);
        if (icon == null) dc.DrawRoundedRectangle(Brushes.Lavender, new Pen(Brushes.SlateGray, 1), paper, 4, 4);
        else dc.DrawImage(icon, paper);
        if (success && result >= 0)
        {
            var charred = new SolidColorBrush(Color.FromArgb((byte)(190 * (1-vanish)), 56, 43, 50));
            dc.DrawEllipse(charred, null, target, 18 * (0.6 + vanish), 16);
        }
        dc.Pop();
        dc.Pop();

        if (elapsed >= 380 && (result < 0 || result < 180))
        {
            double reach = Unit((elapsed - 380) / 400.0);
            double endX = mouth.X + (target.X - mouth.X) * reach;
            double endY = mouth.Y + (target.Y - mouth.Y) * reach;
            dc.PushOpacity(result < 0 ? 1 : 1 - Unit(result / 180.0));
            for (int layer = 0; layer < plume.Length; layer++)
            {
                double width = reach * (13 - layer * 4);
                double bend = Math.Sin(elapsed / 68.0 + layer * 0.6) * width * 0.5;
                var flame = new StreamGeometry();
                using (StreamGeometryContext g = flame.Open())
                {
                    double dx = endX - mouth.X;
                    g.BeginFigure(mouth, true, true);
                    g.BezierTo(new Point(mouth.X + 0.26*dx, mouth.Y+bend+3), new Point(endX-0.31*dx, endY-width*1.7), new Point(endX,endY-width*0.65), true, false);
                    g.QuadraticBezierTo(new Point(endX-0.06*dx, endY-width*0.33), new Point(endX+0.08*dx, endY+bend), true, false);
                    g.QuadraticBezierTo(new Point(endX-0.09*dx, endY+width*1.22), new Point(endX-0.26*dx, endY+width), true, false);
                    g.QuadraticBezierTo(new Point(mouth.X+0.37*dx, mouth.Y-width*0.30), mouth, true, false);
                }
                dc.DrawGeometry(plume[layer], null, flame);
            }
            dc.Pop();
        }
        if (!success || result < 0) return;
        for (int i=0; i<seeds.Length; i++)
        {
            Point seed = seeds[i];
            double t = Unit((result - seed.Y * 190) / 950.0);
            if (t <= 0 || t >= 1) continue;
            double x = target.X + (seed.X - 0.5) * 35 + direction * (34 + 77 * seed.Y) * t * t;
            double y = target.Y + (seed.Y - 0.5) * 30 - t * (18 + 40 * seed.X) + 6 * Math.Sin(8*t+i)*t;
            double radius = (1.4 + seed.Y * 1.9) * (1-t);
            dc.PushOpacity(1-t*t);
            dc.DrawEllipse(t < 0.22 && i%4 == 0 ? plume[1] : i%2 == 0 ? Brushes.DimGray : Brushes.DarkGray, null, new Point(x,y), radius, radius*0.59);
            dc.Pop();
        }
    }
}
