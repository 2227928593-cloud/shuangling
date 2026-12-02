using System;
using System.Collections.Generic;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal sealed partial class ShuanglingDesktop
{
    private enum PerchGesture { Blink, WingFlutter, ShiftGrip }
    private readonly Dictionary<WallEdge, BitmapSource[,]> perchGestureFrames =
        new Dictionary<WallEdge, BitmapSource[,]>();
    private int lastPerchGesture = -1;
    private long gestureStarts, gesturePerchTime = -1;

    private BitmapSource PeekIdleSprite(long now)
    {
        BitmapSource rest = wallSprites[peek.Edge];
        if (!autonomyEnabled || CompanionQuiet || lifeSleeping || pressed || dragging || peekApproaching ||
            peekPopped || peekLeaving || peekGliding || peekReveal != 0 || picture.ContextMenu.IsOpen ||
            draggedCoverWindow != IntPtr.Zero || now < peekPatUntil || now - lastGripMovement < 650)
        {
            gesturePerchTime = -1;
            return rest;
        }
        if (gesturePerchTime != peekIdleStarted)
        {
            gesturePerchTime = peekIdleStarted;
            SchedulePerchGesture(now, true);
        }
        long elapsed = now - gestureStarts;
        if (elapsed < 0) return rest;
        var gesture = (PerchGesture)lastPerchGesture;
        int duration = gesture == PerchGesture.Blink ? 240 : 760;
        if (elapsed >= duration)
        {
            SchedulePerchGesture(now, false);
            return rest;
        }
        double phase = elapsed / (double)duration;
        double pulse = Math.Sin(Math.PI * phase);
        if (gesture == PerchGesture.WingFlutter) pulse = Math.Abs(Math.Sin(Math.PI * phase * 2)) * Math.Sqrt(pulse);
        int level = (int)Math.Round(3 * pulse);
        return level == 0 ? rest : GetPerchGestureFrame(peek.Edge, gesture, level);
    }

    private void SchedulePerchGesture(long now, bool first)
    {
        lastPerchGesture = PickDifferent(3, lastPerchGesture);
        gestureStarts = now + (first ? random.Next(2800, 6001) : random.Next(5200, 12501));
    }

    private BitmapSource GetPerchGestureFrame(WallEdge edge, PerchGesture gesture, int level)
    {
        BitmapSource[,] frames;
        if (!perchGestureFrames.TryGetValue(edge, out frames))
        {
            frames = new BitmapSource[3, 3];
            perchGestureFrames.Add(edge, frames);
        }
        BitmapSource image = frames[(int)gesture, level - 1];
        if (image != null) return image;
        if (edge == WallEdge.Above)
            image = new TransformedBitmap(GetPerchGestureFrame(WallEdge.Below, gesture, level), new RotateTransform(180));
        else
            image = WarpPerchSprite(wallSprites[edge], edge, gesture, level / 3.0);
        image.Freeze();
        frames[(int)gesture, level - 1] = image;
        return image;
    }

    private static BitmapSource WarpPerchSprite(BitmapSource sprite, WallEdge edge, PerchGesture gesture, double amount)
    {
        var image = new FormatConvertedBitmap(sprite, PixelFormats.Pbgra32, null, 0);
        int width = image.PixelWidth, height = image.PixelHeight, stride = width * 4;
        byte[] source = new byte[height * stride];
        image.CopyPixels(source, stride, 0);
        byte[] output = (byte[])source.Clone();
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                double sampleX = x, sampleY = y;
                if (gesture == PerchGesture.Blink)
                {
                    // Eye positions and eyelid slopes are in original 192 x 208 sprite coordinates.
                    switch (edge)
                    {
                        case WallEdge.Left:
                            sampleY += EyelidOffset(x, y, 101, 94, 9.0, 6.3, 0.32, amount)
                                + EyelidOffset(x, y, 126, 101, 9.2, 6.3, 0.03, amount);
                            break;
                        case WallEdge.Right:
                            sampleY += EyelidOffset(x, y, 72, 105, 9.0, 6.3, -0.23, amount)
                                + EyelidOffset(x, y, 96, 94, 8.5, 6.4, -0.38, amount);
                            break;
                        default:
                            sampleY += EyelidOffset(x, y, 82, 74, 8.0, 5.4, 0.15, amount)
                                + EyelidOffset(x, y, 106, 71, 8.0, 5.8, -0.18, amount);
                            break;
                    }
                }
                else if (gesture == PerchGesture.WingFlutter)
                {
                    // Deform only the outer wing, tapering to zero at its root.
                    bool side = edge != WallEdge.Below;
                    double outward = side ? (edge == WallEdge.Left ? x - 120 : 68 - x) : Math.Abs(x - 96) - 30;
                    double leverage = UnitRamp(outward / 36.0) * UnitRamp((y - (side ? 117 : 63)) / 25.0);
                    sampleY += (side ? 6 : 5) * amount * leverage;
                }
                else if (edge == WallEdge.Below)
                {
                    sampleX -= amount * (3.7 * PawWeight(x, y, 80, 102) - 1.8 * PawWeight(x, y, 109, 102));
                }
                else
                {
                    bool left = edge == WallEdge.Left;
                    int pawX = left ? 81 : 108;
                    sampleY -= amount * (3.7 * PawWeight(x, y, pawX, left ? 103 : 110) - 1.8 * PawWeight(x, y, pawX, 131));
                }
                if (sampleX == x && sampleY == y) continue;
                sampleX = Math.Max(0, Math.Min(width - 1, sampleX));
                sampleY = Math.Max(0, Math.Min(height - 1, sampleY));
                int leftX = (int)sampleX, topY = (int)sampleY;
                double fx = sampleX - leftX, fy = sampleY - topY;
                int a = topY * stride + leftX * 4;
                int b = topY * stride + Math.Min(leftX + 1, width - 1) * 4;
                int row = topY < height - 1 ? stride : 0;
                int dest = y * stride + x * 4;
                for (int c = 0; c < 4; c++)
                    output[dest + c] = (byte)Math.Round((source[a + c] * (1 - fx) + source[b + c] * fx) * (1 - fy) +
                        (source[a + row + c] * (1 - fx) + source[b + row + c] * fx) * fy);
            }
        }
        return BitmapSource.Create(width, height, image.DpiX, image.DpiY, PixelFormats.Pbgra32, null, output, stride);
    }

    private static double UnitRamp(double value) { return Math.Max(0, Math.Min(1, value)); }

    private static double PawWeight(int x, int y, int cx, int cy)
    {
        double dx = (x - cx) / 11.0, dy = (y - cy) / 12.0;
        double radius = 1 - dx * dx - dy * dy;
        return radius > 0 ? radius * radius : 0;
    }

    private static double EyelidOffset(int x, int y, double cx, double cy, double rx, double ry, double slope, double amount)
    {
        double dx = (x - cx) / rx;
        if (Math.Abs(dx) >= 1) return 0;
        double radius = ry * Math.Sqrt(1 - dx * dx);
        double dy = y - cy - slope * (x - cx), distance = Math.Abs(dy);
        const double margin = 2.6;
        if (distance >= radius + margin) return 0;
        double compressed = radius * (1 - 0.92 * amount);
        if (distance <= compressed) return dy * (radius / compressed - 1);
        double offset = (radius - compressed) * (radius + margin - distance) / (radius + margin - compressed);
        return Math.Sign(dy) * offset;
    }
}
