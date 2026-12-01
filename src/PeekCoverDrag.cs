using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal sealed partial class ShuanglingDesktop
{
    private const int MinimumCoverDragDistance = 6;
    private IntPtr draggedCoverWindow;
    private ScreenRect draggedCoverStart;

    private bool TrackCoverDrag(IntPtr owner, ScreenRect cover, ScreenRect pet, long now)
    {
        bool moving = owner != IntPtr.Zero && owner != peekOwner && WindowInMoveLoop(owner);
        return TrackCoverDrag(owner, cover, pet, now, moving);
    }

    private bool TrackCoverDrag(IntPtr owner, ScreenRect cover, ScreenRect pet, long now, bool moving)
    {
        if (moving)
        {
            if (draggedCoverWindow != owner)
            {
                draggedCoverWindow = owner;
                draggedCoverStart = cover;
            }
            return true;
        }

        IntPtr dragged = draggedCoverWindow;
        draggedCoverWindow = IntPtr.Zero;
        if (dragged == IntPtr.Zero || dragged != owner || !autonomyEnabled || foregroundFullScreen ||
            Math.Max(Math.Abs(cover.Left - draggedCoverStart.Left), Math.Abs(cover.Top - draggedCoverStart.Top)) < MinimumCoverDragDistance ||
            OverlapArea(pet, cover) == 0 || !IsWindowAbovePet(owner) || !CoverHidesPeekArt(pet, cover))
            return false;

        var monitor = new MonitorInfo { Size = (uint)Marshal.SizeOf(typeof(MonitorInfo)) };
        PeekPlacement candidate;
        if (!GetMonitorInfo(MonitorFromRect(ref cover, 2), ref monitor) ||
            !TryFindPeek(pet, cover, monitor.WorkArea, null, out candidate))
            return false;

        StartPeekApproach(owner, cover, pet, candidate, now, true);
        return true;
    }

    private bool CoverHidesPeekArt(ScreenRect pet, ScreenRect cover)
    {
        var sprite = wallPicture.Source as BitmapSource;
        double width = wallPicture.ActualWidth, height = wallPicture.ActualHeight;
        if (sprite == null || width <= 0 || height <= 0 || wallPicture.Opacity <= 0.15 || wallLayer.Clip == null)
            return false;

        int stride = sprite.PixelWidth * 4;
        var pixels = new byte[stride * sprite.PixelHeight];
        new FormatConvertedBitmap(sprite, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, stride, 0);
        double scaleX = (pet.Right - pet.Left) / width, scaleY = (pet.Bottom - pet.Top) / height;
        Rect exposed = wallClip.Rect;
        Matrix transform = wallPicture.RenderTransform.Value;
        int visible = 0, blocked = 0;
        for (int y = 0; y < sprite.PixelHeight; y += 2)
        {
            for (int x = 0; x < sprite.PixelWidth; x += 2)
            {
                if (pixels[y * stride + x * 4 + 3] < 96) continue;
                Point point = transform.Transform(new Point((x + 0.5) * width / sprite.PixelWidth,
                    (y + 0.5) * height / sprite.PixelHeight));
                if (!exposed.Contains(point)) continue;
                visible++;
                double screenX = pet.Left + point.X * scaleX, screenY = pet.Top + point.Y * scaleY;
                if (screenX >= cover.Left && screenX < cover.Right && screenY >= cover.Top && screenY < cover.Bottom)
                    blocked++;
            }
        }
        return visible > 0 && blocked * 3 >= visible;
    }

    private static bool WindowInMoveLoop(IntPtr window)
    {
        uint process;
        uint thread = GetWindowThreadProcessId(window, out process);
        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf(typeof(GuiThreadInfo)) };
        const uint inMoveSize = 0x0002;
        return thread != 0 && GetGUIThreadInfo(thread, ref info) && (info.Flags & inMoveSize) != 0 && info.MoveSize == window;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size, Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public ScreenRect CaretBounds;
    }

    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
}
