
using System;
using System.Runtime.InteropServices;

internal sealed partial class ShuanglingDesktop
{
    private IntPtr dropPeekOwner, dropForeground;

    private void FinishPetDrop(ScreenPoint cursor, long now)
    {
        IntPtr foreground = GetForegroundWindow();
        ScreenRect pet;
        if (!autonomyEnabled || alwaysOnTop || !GetWindowRect(handle, out pet))
        {
            TrySit(foreground, true, cursor.X, cursor.Y);
            return;
        }

        var screen = new MonitorInfo { Size = (uint)Marshal.SizeOf(typeof(MonitorInfo)) };
        if (!GetMonitorInfo(MonitorFromRect(ref pet, 2), ref screen)) return;

        ScreenRect art = VisiblePetBounds(pet);
        uint petProcess;
        GetWindowThreadProcessId(handle, out petProcess);
        for (IntPtr window = GetPreviousWindow(handle, 3); window != IntPtr.Zero; window = GetPreviousWindow(window, 3))
        {
            if (!IsWindowVisible(window) || (GetWindowLong(window, -20) & 0x08000020) != 0) continue;
            uint windowProcess;
            GetWindowThreadProcessId(window, out windowProcess);
            if (windowProcess == petProcess) continue;

            ScreenRect cover;
            if (!TryReadForeground(window, out cover) ||
                OverlapArea(art, cover) < Math.Max(1, OverlapArea(art, art) / 6)) continue;
            int cloaked;
            if (ReadCloaked(window, 14, out cloaked, sizeof(int)) == 0 && cloaked != 0) continue;

            PeekPlacement edge;
            if (!CoversMonitor(cover, screen.Bounds) &&
                TryFindPeek(pet, cover, screen.WorkArea, null, out edge))
            {
                dropPeekOwner = window;
                dropForeground = foreground;
                StartPeekApproach(window, cover, pet, edge, now);
            }
            return;
        }

        TrySit(foreground, true, cursor.X, cursor.Y);
    }

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int ReadCloaked(IntPtr window, int attribute, out int cloaked, int size);
}
