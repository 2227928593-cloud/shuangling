
using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal enum WeatherReaction { None, ShakeRain, Shiver, FanWings }

internal sealed partial class ShuanglingDesktop
{
    private WeatherReaction weatherReaction;
    private long weatherActionDue, weatherActionStarted;
    private bool weatherActionPlaying;

    private const int WeatherFrameCount = 14;
    private readonly BitmapSource[,] weatherActionFrames = new BitmapSource[3, WeatherFrameCount];

    private static WeatherReaction ReactionForWeather(int code, double temperature)
    {
        if ((code >= 71 && code <= 77) || code == 85 || code == 86) return WeatherReaction.Shiver;
        if ((code >= 51 && code <= 67) || (code >= 80 && code <= 82) || code >= 95) return WeatherReaction.ShakeRain;
        if (temperature <= 8) return WeatherReaction.Shiver;
        return temperature >= 26 ? WeatherReaction.FanWings : WeatherReaction.None;
    }

    private void SetWeatherReaction(WeatherReaction reaction)
    {
        if (reaction == weatherReaction) return;
        weatherReaction = reaction;
        weatherActionPlaying = false;
        weatherActionDue = clock.ElapsedMilliseconds + 6000;
    }

    private bool DrawWeatherAction(long now)
    {
        if (weatherReaction == WeatherReaction.None || !autonomyEnabled || CompanionQuiet || foregroundFullScreen ||
            state != Idle || hasPeek || pressed || dragging || lifeSleeping || taskbarSitting ||
            picture.IsMouseOver || picture.ContextMenu.IsOpen || dragFrames.Length != 4)
        {
            weatherActionPlaying = false;
            return false;
        }

        if (!weatherActionPlaying)
        {
            if (now < weatherActionDue) return false;
            weatherActionStarted = now;
            weatherActionPlaying = true;
            weatherActionDue = now + random.Next(480000, 840001);
        }

        int interval = weatherReaction == WeatherReaction.FanWings ? 135 : 90;
        long phase = (now - weatherActionStarted) / interval;
        if (phase >= WeatherFrameCount)
        {
            weatherActionPlaying = false;
            return false;
        }

        int row = (int)weatherReaction - 1;
        BitmapSource current = weatherActionFrames[row, phase];
        if (current == null)
        {
            current = MakeWeatherActionFrame(weatherReaction, (int)phase);
            weatherActionFrames[row, phase] = current;
        }
        if (picture.Source != current) picture.Source = current;
        return true;
    }

    private BitmapSource MakeWeatherActionFrame(WeatherReaction reaction, int step)
    {
        bool cold = reaction == WeatherReaction.Shiver;
        bool rain = reaction == WeatherReaction.ShakeRain;
        BitmapSource pose = cold ? sprites[Sulk, 2] : dragFrames[(rain ? step : step / 2) % dragFrames.Length];
        double envelope = Math.Sin(Math.PI * step / (WeatherFrameCount - 1));
        double sway = (step % 2 == 0 ? 1 : -1) * envelope;
        double duck = cold ? 10 * envelope : 0;
        var drawing = new DrawingVisual();
        using (DrawingContext dc = drawing.RenderOpen())
        {
            dc.PushTransform(new RotateTransform(rain ? 3.6 * sway : 0, CellWidth / 2.0, CellHeight * 0.7));
            dc.DrawImage(pose, new Rect(cold ? sway * 2.2 : 0, duck, CellWidth, CellHeight - duck));
            dc.Pop();

            if (rain && step > 1 && step < 11)
            {
                int progress = (step - 2) % 5;
                var water = new SolidColorBrush(Color.FromArgb((byte)(210 - progress * 28), 171, 216, 248));
                for (int side = -1; side <= 1; side += 2)
                for (int drop = 0; drop < 3; drop++)
                {
                    var center = new Point(CellWidth / 2.0 + side * (49 + progress * 5 + drop * 6),
                                           93 + progress * 4 + (drop - 1) * 13);
                    dc.DrawEllipse(water, null, center, 2, 3.3 - 0.25 * drop);
                }
            }
        }
        var result = new RenderTargetBitmap(CellWidth, CellHeight, 96, 96, PixelFormats.Pbgra32);
        result.Render(drawing);
        result.Freeze();
        return result;
    }
}
