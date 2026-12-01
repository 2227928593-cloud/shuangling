using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using Forms = System.Windows.Forms;

internal sealed partial class ShuanglingDesktop
{
    private const int DefaultPetWidth = 144, DefaultPetHeight = 156;
    private static readonly int[] PetSizes = { 60, 75, 100, 125, 150, 180 };
    private readonly string petSizeFile = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "desktop-pet.size");
    private int petSize = 100;
    private MenuItem sizeMenu;
    private Forms.ToolStripMenuItem traySizeMenu;

    private void LoadPetSize()
    {
        int stored;
        try
        {
            if (File.Exists(petSizeFile) && Int32.TryParse(File.ReadAllText(petSizeFile), out stored) && Array.IndexOf(PetSizes, stored) >= 0)
                petSize = stored;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        Width = DefaultPetWidth * petSize / 100.0;
        Height = DefaultPetHeight * petSize / 100.0;
        SetBreathingPivot();
    }

    private void ApplyPetSize(int percent)
    {
        if (Array.IndexOf(PetSizes, percent) < 0 || petSize == percent) return;
        var monitor = new MonitorInfo { Size = (uint)Marshal.SizeOf(typeof(MonitorInfo)) };
        ScreenRect current;
        IntPtr monitorHandle = handle == IntPtr.Zero ? IntPtr.Zero : MonitorFromWindow(handle, 2);
        bool placed = monitorHandle != IntPtr.Zero && GetMonitorInfo(monitorHandle, ref monitor);
        petSize = percent;
        SuspendAutonomy();
        ClearPeek();
        Width = DefaultPetWidth * percent / 100.0;
        Height = DefaultPetHeight * percent / 100.0;
        SetBreathingPivot();
        UpdateLayout();
        if (placed && GetWindowRect(handle, out current))
        {
            var area = monitor.WorkArea;
            int width = current.Right - current.Left, height = current.Bottom - current.Top;
            ScreenPoint seat;
            ScreenRect taskbarBounds = new ScreenRect();
            if (taskbarSitting) FindTaskbar(monitorHandle, out taskbarBounds);
            if (taskbarSitting && TryTaskbarSeat(current, monitor, taskbarBounds, out seat))
                PositionPet(IntPtr.Zero, seat.X, seat.Y);
            else
            {
                LeaveTaskbar(false);
                PositionPet(IntPtr.Zero, Clamp(current.Left, area.Left, Math.Max(area.Left, area.Right - width)),
                    Clamp(current.Top, area.Top, Math.Max(area.Top, area.Bottom - height)));
            }
        }
        repositionAfter = clock.ElapsedMilliseconds + 450;
        nextWindowCheck = 0;
        SyncPetSizeMenus();
        try { File.WriteAllText(petSizeFile, petSize.ToString(CultureInfo.InvariantCulture)); }
        catch (IOException) { ShowEffect("无法保存桌宠大小"); }
        catch (UnauthorizedAccessException) { ShowEffect("无法保存桌宠大小"); }
    }

    private void SetBreathingPivot()
    {
        breathing.CenterX = Width / 2;
        breathing.CenterY = Height * 139 / DefaultPetHeight;
    }

    private void AddPetSizeMenu(ContextMenu target)
    {
        sizeMenu = new MenuItem { Header = "桌宠大小" };
        foreach (int percent in PetSizes)
        {
            int selected = percent;
            var option = new MenuItem { Header = percent + "%", Tag = percent, IsCheckable = true };
            option.Click += delegate { ApplyPetSize(selected); SyncPetSizeMenus(); };
            sizeMenu.Items.Add(option);
        }
        target.Items.Add(sizeMenu);
        SyncPetSizeMenus();
    }

    private void AddPetSizeTray(Forms.ContextMenuStrip target)
    {
        traySizeMenu = new Forms.ToolStripMenuItem("桌宠大小");
        foreach (int percent in PetSizes)
        {
            int selected = percent;
            var option = new Forms.ToolStripMenuItem(percent + "%") { Tag = percent };
            option.Click += delegate { ApplyPetSize(selected); };
            traySizeMenu.DropDownItems.Add(option);
        }
        target.Items.Add(traySizeMenu);
        SyncPetSizeMenus();
    }

    private void SyncPetSizeMenus()
    {
        if (sizeMenu != null)
            foreach (MenuItem item in sizeMenu.Items) item.IsChecked = (int)item.Tag == petSize;
        if (traySizeMenu != null)
            foreach (Forms.ToolStripMenuItem item in traySizeMenu.DropDownItems) item.Checked = (int)item.Tag == petSize;
    }
}
