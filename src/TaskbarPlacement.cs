using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal sealed partial class ShuanglingDesktop
{
    private Int32Rect seatedArtBounds;
    private const int SeatedHipY = 130;

    private void LeaveTaskbar(bool returnToWorkArea)
    {
        if (!taskbarSitting) return;
        taskbarSitting = false;
        ApplyTopmost();
        ScreenRect pet, area;
        if (!returnToWorkArea || !ReadWalkArea(out pet, out area)) return;
        PositionPet(IntPtr.Zero,
            Clamp(pet.Left, area.Left, Math.Max(area.Left, area.Right - (pet.Right - pet.Left))),
            Clamp(pet.Top, area.Top, Math.Max(area.Top, area.Bottom - (pet.Bottom - pet.Top))));
    }

    private static IntPtr FindTaskbar(IntPtr monitor, out ScreenRect bounds)
    {
        foreach (string className in TaskbarClasses)
        {
            IntPtr bar = IntPtr.Zero;
            while ((bar = FindWindowEx(IntPtr.Zero, bar, className, null)) != IntPtr.Zero)
            {
                if (MonitorFromWindow(bar, 2) == monitor && IsWindowVisible(bar) && GetWindowRect(bar, out bounds))
                    return bar;
            }
        }
        bounds = new ScreenRect();
        return IntPtr.Zero;
    }

    private void UpdateTaskbarPlacement(IntPtr monitor, MonitorInfo screen, ScreenRect pet)
    {
        ScreenRect bounds;
        IntPtr bar = FindTaskbar(monitor, out bounds);
        ScreenPoint seat;
        if (taskbarSitting && !pressed && !dragging && TryTaskbarSeat(pet, screen, bounds, out seat) &&
            (seat.X != pet.Left || seat.Y != pet.Top))
        {
            PositionPet(IntPtr.Zero, seat.X, seat.Y);
            pet.Right += seat.X - pet.Left;
            pet.Bottom += seat.Y - pet.Top;
            pet.Left = seat.X;
            pet.Top = seat.Y;
        }
        if (!Topmost || bar == IntPtr.Zero || OverlapArea(pet, bounds) == 0) return;
        for (IntPtr above = GetPreviousWindow(handle, 3); above != IntPtr.Zero; above = GetPreviousWindow(above, 3))
        {
            if (above != bar) continue;
            // Explorer can move its own topmost window above other topmost windows.
            SetWindowPos(handle, new IntPtr(-1), 0, 0, 0, 0, 0x213);
            break;
        }
    }

    private bool TryTaskbarSeat(ScreenRect pet, MonitorInfo monitor, ScreenRect bar, out ScreenPoint position)
    {
        position = new ScreenPoint();
        ScreenRect screen = monitor.Bounds;
        ScreenRect area = monitor.WorkArea;
        int width = pet.Right - pet.Left, height = pet.Bottom - pet.Top;
        if (width <= 0 || height <= 0 || screen.Right - screen.Left < width || screen.Bottom - screen.Top < height)
            return false;
        position.X = Clamp(pet.Left, area.Left, Math.Max(area.Left, area.Right - width));
        position.Y = Clamp(pet.Top, area.Top, Math.Max(area.Top, area.Bottom - height));

        WallEdge edge = WallEdge.Below;
        int contact = area.Bottom;
        if (OverlapArea(bar, screen) > 0)
        {
            if (bar.Right - bar.Left >= bar.Bottom - bar.Top)
            {
                edge = bar.Top - screen.Top <= screen.Bottom - bar.Bottom ? WallEdge.Above : WallEdge.Below;
                contact = edge == WallEdge.Above ? bar.Bottom : bar.Top;
            }
            else
            {
                edge = bar.Left - screen.Left <= screen.Right - bar.Right ? WallEdge.Left : WallEdge.Right;
                contact = edge == WallEdge.Left ? bar.Right : bar.Left;
            }
        }
        else if (area.Bottom == screen.Bottom)
        {
            if (area.Top > screen.Top) { edge = WallEdge.Above; contact = area.Top; }
            else if (area.Right < screen.Right) { edge = WallEdge.Right; contact = area.Right; }
            else if (area.Left > screen.Left) { edge = WallEdge.Left; contact = area.Left; }
        }

        // Leave room for the seated glance, which pivots the artwork by up to five degrees.
        const int artInset = 6;
        Int32Rect art = seatedArtBounds;
        int maxY = screen.Bottom - height;
        if (edge == WallEdge.Below)
        {
            int hip = (int)Math.Round(height * SeatedHipY / (double)CellHeight);
            int feet = (int)Math.Ceiling(height * Math.Min(CellHeight, art.Y + art.Height + artInset) / (double)CellHeight);
            // The transparent bottom of the window may extend beyond the screen.
            maxY = screen.Bottom - feet;
            position.Y = contact - hip;
        }
        else if (edge == WallEdge.Above)
            position.Y = contact - (int)Math.Floor(height * Math.Max(0, art.Y - artInset) / (double)CellHeight);
        else if (edge == WallEdge.Right)
            position.X = contact - (int)Math.Ceiling(width * Math.Min(CellWidth, art.X + art.Width + artInset) / (double)CellWidth);
        else
            position.X = contact - (int)Math.Floor(width * Math.Max(0, art.X - artInset) / (double)CellWidth);
        position.X = Clamp(position.X, screen.Left, screen.Right - width);
        position.Y = Clamp(position.Y, screen.Top, maxY);
        return true;
    }

    private static Int32Rect MeasureSpriteArt(BitmapSource sprite)
    {
        var fullCell = new Int32Rect(0, 0, CellWidth, CellHeight);
        if (sprite == null || sprite.PixelWidth != CellWidth || sprite.PixelHeight != CellHeight) return fullCell;
        var bitmap = new FormatConvertedBitmap(sprite, PixelFormats.Bgra32, null, 0);
        int stride = CellWidth * 4;
        var pixels = new byte[stride * CellHeight];
        bitmap.CopyPixels(pixels, stride, 0);
        int left = CellWidth, top = CellHeight, right = -1, bottom = -1;
        for (int y = 0; y < CellHeight; y++)
            for (int x = 0; x < CellWidth; x++)
            {
                if (pixels[y * stride + x * 4 + 3] <= 8) continue;
                left = Math.Min(left, x);
                top = Math.Min(top, y);
                right = Math.Max(right, x);
                bottom = Math.Max(bottom, y);
            }
        return right < left ? fullCell : new Int32Rect(left, top, right - left + 1, bottom - top + 1);
    }

    private static readonly string[] TaskbarClasses = { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" };
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string title);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
}
