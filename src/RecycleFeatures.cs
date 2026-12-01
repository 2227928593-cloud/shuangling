using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

internal sealed partial class ShuanglingDesktop
{
    private BitmapSource[] recycleFrames;
    private bool recycleHover, recycleBusy;
    private long recycleHoverAt, recycleFinishedAt;

    private void AddRecycleMenu(ContextMenu menu)
    {
        var item = new MenuItem { Header = "打开 Windows 回收站" };
        item.Click += delegate { Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true }); };
        menu.Items.Add(item);
    }

    private void ConnectRecycleDrop(UIElement surface)
    {
        recycleFrames = ReadArtStrip("eat.png", 4);
        surface.AllowDrop = true;
        surface.PreviewDragEnter += OnRecycleDrag;
        surface.PreviewDragOver += OnRecycleDrag;
        surface.PreviewDragLeave += delegate { recycleHover = false; };
        surface.PreviewDrop += OnRecycleDrop;
    }

    private void OnRecycleDrag(object sender, DragEventArgs e)
    {
        bool accepted = !recycleBusy && e.Data.GetDataPresent(DataFormats.FileDrop, false);
        if (accepted && !recycleHover)
        {
            SuspendAutonomy();
            recycleHoverAt = clock.ElapsedMilliseconds;
        }
        recycleHover = accepted;
        e.Effects = accepted ? e.AllowedEffects & (DragDropEffects.Move | DragDropEffects.Copy) : DragDropEffects.None;
        if ((e.Effects & DragDropEffects.Move) != 0) e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void OnRecycleDrop(object sender, DragEventArgs e)
    {
        recycleHover = false;
        // Explorer receives no instruction to delete the source. The native recycle operation owns the move.
        e.Effects = DragDropEffects.None;
        e.Handled = true;
        if (recycleBusy || !e.Data.GetDataPresent(DataFormats.FileDrop, false)) return;
        string[] paths = e.Data.GetData(DataFormats.FileDrop, false) as string[];
        if (paths == null || paths.Length == 0) return;
        SuspendAutonomy();
        ResetClickSequence();
        recycleBusy = true;
        recycleFinishedAt = 0;
        var window = handle;
        var worker = new Thread(delegate() {
            RecycleResult result = RecyclePaths(paths, window);
            if (Dispatcher.HasShutdownStarted) return;
            Dispatcher.BeginInvoke(new Action(delegate {
                recycleBusy = false;
                if (result.Recycled > 0)
                {
                    recycleFinishedAt = clock.ElapsedMilliseconds;
                    ShowEffect("吃掉啦 · " + result.Recycled + " 项进了回收站" + (result.Skipped == 0 ? "" : "，" + result.Skipped + " 项未回收"));
                }
                else
                {
                    Play(Idle);
                    ShowEffect("这些项目暂时无法回收");
                }
            }));
        }) { IsBackground = true };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }

    private bool DrawRecyclePose(long now)
    {
        long elapsed = recycleFinishedAt == 0 ? -1 : now - recycleFinishedAt;
        if (!recycleHover && !recycleBusy && (elapsed < 0 || elapsed >= 1050))
        {
            if (recycleFinishedAt != 0) { recycleFinishedAt = 0; Play(Idle); }
            return false;
        }
        if (recycleFrames == null || recycleFrames.Length != 4) return false;
        int frame = recycleHover || recycleBusy
            ? (recycleHover && !recycleBusy && now - recycleHoverAt < 130 ? 0 : 1)
            : elapsed < 130 ? 1 : elapsed < 510 ? 2 : 3;
        picture.Opacity = 1;
        wallPicture.Opacity = 0;
        picture.Source = recycleFrames[frame];
        return true;
    }

    private sealed class RecycleResult { public int Recycled; public int Skipped; }

    private static RecycleResult RecyclePaths(string[] paths, IntPtr owner)
    {
        var result = new RecycleResult();
        var requested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var checkedDrives = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            string full;
            if (!TryRecyclePath(path, checkedDrives, out full)) { result.Skipped++; continue; }
            requested.Add(full);
        }
        var ordered = new List<string>(requested);
        ordered.Sort((a, b) => a.Length.CompareTo(b.Length));
        var queued = new List<string>();
        foreach (string item in ordered)
        {
            if (queued.Exists(parent => IsPathInside(item, parent))) continue;
            if (RecycleOne(item, owner)) { queued.Add(item); result.Recycled++; }
            else result.Skipped++;
        }
        return result;
    }

    private static bool TryRecyclePath(string input, Dictionary<string, bool> drives, out string path)
    {
        path = null;
        try
        {
            if (String.IsNullOrWhiteSpace(input) || input.Length < 3 || input[1] != ':' || input[2] != '\\') return false;
            path = Path.GetFullPath(input).TrimEnd('\\');
            string root = Path.GetPathRoot(input);
            if (String.Equals(path, root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return false;
            string executable = Assembly.GetExecutingAssembly().Location;
            string system = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (String.Equals(path, executable, StringComparison.OrdinalIgnoreCase) || IsPathInside(executable, path) ||
                String.Equals(path, system, StringComparison.OrdinalIgnoreCase) || IsPathInside(path, system)) return false;
            bool ready;
            if (!drives.TryGetValue(root, out ready))
            {
                var info = new RecycleBinInfo { Size = (uint)Marshal.SizeOf(typeof(RecycleBinInfo)) };
                ready = new DriveInfo(root).DriveType == DriveType.Fixed && SHQueryRecycleBin(root, ref info) == 0;
                drives.Add(root, ready);
            }
            return ready && (File.Exists(path) || Directory.Exists(path));
        }
        catch (ArgumentException) { return false; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (System.Security.SecurityException) { return false; }
        catch (NotSupportedException) { return false; }
    }

    private static bool IsPathInside(string path, string parent)
    {
        return !String.IsNullOrEmpty(parent) && path.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static bool RecycleOne(string path, IntPtr owner)
    {
        IRecycleShellItem item = null;
        IRecycleOperation operation = null;
        try
        {
            var shellItem = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref shellItem, out item) != 0) return false;
            var clsid = new Guid("3ad05575-8857-4850-9277-11b85bdb8e09");
            operation = (IRecycleOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(clsid, true));
            const uint RecycleOnDelete = 0x00080000, AddUndoRecord = 0x20000000;
            const uint AllowUndo = 0x40, WarnPermanent = 0x4000, NoConfirmation = 0x0010, Silent = 0x0004;
            operation.SetOperationFlags(RecycleOnDelete | AddUndoRecord | AllowUndo | WarnPermanent | NoConfirmation | Silent);
            if (owner != IntPtr.Zero) operation.SetOwnerWindow(owner);
            operation.DeleteItem(item, IntPtr.Zero);
            operation.PerformOperations();
            bool aborted;
            operation.GetAnyOperationsAborted(out aborted);
            return !aborted && !File.Exists(path) && !Directory.Exists(path);
        }
        catch (COMException) { return false; }
        catch (InvalidCastException) { return false; }
        finally
        {
            if (item != null) Marshal.ReleaseComObject(item);
            if (operation != null) Marshal.ReleaseComObject(operation);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RecycleBinInfo { public uint Size; public long Bytes, Items; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string root, ref RecycleBinInfo info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr binding, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IRecycleShellItem item);

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IRecycleShellItem { }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IRecycleOperation
    {
        void Advise(IntPtr sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        void SetProgressDialog(IntPtr dialog);
        void SetProperties(IntPtr properties);
        void SetOwnerWindow(IntPtr owner);
        void ApplyPropertiesToItem(IntPtr item);
        void ApplyPropertiesToItems(IntPtr items);
        void RenameItem(IntPtr item, IntPtr name, IntPtr sink);
        void RenameItems(IntPtr items, IntPtr name);
        void MoveItem(IntPtr item, IntPtr folder, IntPtr name, IntPtr sink);
        void MoveItems(IntPtr items, IntPtr folder);
        void CopyItem(IntPtr item, IntPtr folder, IntPtr name, IntPtr sink);
        void CopyItems(IntPtr items, IntPtr folder);
        void DeleteItem(IRecycleShellItem item, IntPtr sink);
        void DeleteItems(IntPtr items);
        void NewItem(IntPtr folder, uint attributes, IntPtr name, IntPtr template, IntPtr sink);
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
}
