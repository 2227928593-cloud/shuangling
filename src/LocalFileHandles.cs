using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

internal sealed class LocalFileHandles : IDisposable
{
    private const uint ReadAttributes = 0x80, ListDirectory = 1, GenericRead = 0x80000000;
    private const uint ShareRead = 1, ShareWrite = 2, OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
    private const uint VolumeNameGuid = 1;
    private const int StandardInfo = 1, AttributeTagInfo = 9, IdInfo = 18, DirectoryInfo = 19, NoMoreFiles = 18;
    // FILE_ID_EXTD_DIR_INFO: the variable UTF-16 filename follows the 128-bit ID.
    private const int EntryNameOffset = 88, EntryIdOffset = 72;

    private readonly List<SafeFileHandle> handles = new List<SafeFileHandle>();
    private string path, finalPath;
    private Identity identity;

    public SafeFileHandle Handle { get { return handles[handles.Count - 1]; } }
    public string FinalPath { get { return finalPath; } }
    public Identity Id { get { return identity; } }

    public struct Identity
    {
        public readonly long Volume, Low, High;

        public Identity(long volume, long low, long high)
        {
            Volume = volume;
            Low = low;
            High = high;
        }

        public bool Matches(Identity other)
        {
            return Volume == other.Volume && Low == other.Low && High == other.High;
        }
    }

    public sealed class Entry
    {
        public string Name { get; private set; }
        public readonly bool Directory, Reparse;
        public readonly long Size;
        public readonly Identity Id;

        public Entry(string name, int flags, long size, Identity id)
        {
            Name = name;
            Directory = (flags & (int)FileAttributes.Directory) != 0;
            Reparse = (flags & (int)FileAttributes.ReparsePoint) != 0 || !LocalVolume.ValidComponent(name);
            Size = size;
            Id = id;
        }

        public string Label
        {
            get
            {
                if (Reparse) return Name + "  ·  不可访问";
                return Name + (Directory ? "  ·  目录  ·  —" : "  ·  文件  ·  " + Size + " 字节");
            }
        }
    }

    public static LocalFileHandles OpenRoot(string raw, bool enumerate)
    {
        if (!LocalVolume.IsDrivePath(raw)) throw new IOException("A fully qualified drive path is required.");
        var parts = raw.Length == 3 ? new string[0] : raw.Substring(3).Split('\\');
        if (parts.Any(part => !LocalVolume.ValidComponent(part))) throw new IOException("Invalid path component.");
        var root = Path.GetPathRoot(Path.GetFullPath(raw));
        if (new DriveInfo(root).DriveType != DriveType.Fixed || !LocalVolume.IsMountedVolumeRoot(root))
            throw new IOException("A local fixed volume is required.");

        var chain = new LocalFileHandles();
        try
        {
            chain.Open(root, true, enumerate && parts.Length == 0, false);
            for (int i = 0; i < parts.Length; i++)
                chain.OpenChild(parts[i], true, enumerate && i == parts.Length - 1, false, null);
            return chain;
        }
        catch { chain.Dispose(); throw; }
    }

    internal struct Frame
    {
        internal readonly int HandleCount;
        internal readonly string Path, FinalPath;
        internal readonly Identity Identity;

        internal Frame(int handleCount, string path, string finalPath, Identity identity)
        {
            HandleCount = handleCount;
            Path = path;
            FinalPath = finalPath;
            Identity = identity;
        }
    }

    internal Frame CaptureFrame()
    {
        return new Frame(handles.Count, path, finalPath, identity);
    }

    internal void RestoreFrame(Frame frame)
    {
        for (int i = handles.Count - 1; i >= frame.HandleCount; i--)
        {
            handles[i].Dispose();
            handles.RemoveAt(i);
        }
        path = frame.Path;
        finalPath = frame.FinalPath;
        identity = frame.Identity;
    }

    internal Frame PushChild(Entry entry, bool enumerate, bool read)
    {
        var frame = CaptureFrame();
        try
        {
            OpenChild(entry, enumerate, read);
            return frame;
        }
        catch
        {
            RestoreFrame(frame);
            throw;
        }
    }

    public void OpenChild(Entry entry, bool enumerate, bool read)
    {
        if (entry.Reparse) throw new IOException("Reparse points are excluded.");
        OpenChild(entry.Name, entry.Directory, enumerate, read, entry.Id);
    }

    private void OpenChild(string name, bool directory, bool enumerate, bool read, Identity? expected)
    {
        if (!LocalVolume.ValidComponent(name)) throw new IOException("Invalid path component.");
        string parent = finalPath.TrimEnd('\\') + "\\";
        long volume = identity.Volume;
        Open(Path.Combine(path, name), directory, enumerate, read);
        // The normalized handle path has canonical casing. A listed name must match it exactly.
        var comparison = expected.HasValue ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (identity.Volume != volume || !String.Equals(finalPath, parent + name, comparison) ||
            (expected.HasValue && !identity.Matches(expected.Value))) throw new IOException("File selection changed.");
    }

    private void Open(string next, bool directory, bool enumerate, bool read)
    {
        uint access = ReadAttributes | (enumerate ? ListDirectory : 0) | (read ? GenericRead : 0);
        // Never follow a final reparse point. Retain parent handles without delete sharing.
        var handle = CreateFile(next, access, directory ? ShareRead | ShareWrite : ShareRead,
            IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error);
        }
        handles.Add(handle);
        int flags = BitConverter.ToInt32(Query(handle, AttributeTagInfo, 8), 0);
        if ((flags & (int)FileAttributes.ReparsePoint) != 0 ||
            ((flags & (int)FileAttributes.Directory) != 0) != directory) throw new IOException("Object type changed.");
        var info = Query(handle, IdInfo, 24);
        identity = new Identity(BitConverter.ToInt64(info, 0), BitConverter.ToInt64(info, 8), BitConverter.ToInt64(info, 16));
        if (identity.Low == 0 && identity.High == 0) throw new IOException("Object identity is unavailable.");
        path = next;
        finalPath = Resolve(handle).TrimEnd('\\');
    }

    public long SingleLinkLength()
    {
        var info = Query(Handle, StandardInfo, 24);
        if (BitConverter.ToUInt32(info, 16) != 1 || info[20] != 0 || info[21] != 0)
            throw new IOException("A regular file with exactly one hard link is required.");
        long length = BitConverter.ToInt64(info, 8);
        if (length < 0) throw new IOException("File length is unavailable.");
        return length;
    }

    public IEnumerable<Entry> Enumerate(CancellationToken cancellation)
    {
        var data = new byte[16 * 1024];
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!GetFileInformationByHandleEx(Handle, DirectoryInfo, data, (uint)data.Length))
            {
                int error = Marshal.GetLastWin32Error();
                if (error == NoMoreFiles) yield break;
                throw new Win32Exception(error);
            }
            int offset = 0;
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                if (offset < 0 || offset > data.Length - EntryNameOffset) throw new IOException("Invalid directory entry.");
                int length = BitConverter.ToInt32(data, offset + 60);
                if (length <= 0 || (length & 1) != 0 || length > data.Length - offset - EntryNameOffset)
                    throw new IOException("Invalid directory entry name.");
                string name = Encoding.Unicode.GetString(data, offset + EntryNameOffset, length);
                if (name != "." && name != "..")
                {
                    var id = new Identity(identity.Volume, BitConverter.ToInt64(data, offset + EntryIdOffset),
                        BitConverter.ToInt64(data, offset + EntryIdOffset + 8));
                    yield return new Entry(name, BitConverter.ToInt32(data, offset + 56), BitConverter.ToInt64(data, offset + 40), id);
                }
                int next = BitConverter.ToInt32(data, offset);
                if (next == 0) break;
                if (next < EntryNameOffset + length || next > data.Length - offset)
                    throw new IOException("Invalid directory entry offset.");
                offset += next;
            }
        }
    }

    internal static string Revision(FileStream file)
    {
        // FILE_BASIC_INFO.ChangeTime survives restoring the previous last-write timestamp.
        try
        {
            var stamp = Query(file.SafeFileHandle, 0, 40);
            return Convert.ToBase64String(Query(file.SafeFileHandle, IdInfo, 24)) + "/" +
                BitConverter.ToInt64(stamp, 24) + "/" + file.Length;
        }
        catch (Win32Exception ex) { throw new IOException("Cannot verify file identity", ex); }
    }

    private static byte[] Query(SafeFileHandle handle, int kind, int size)
    {
        var data = new byte[size];
        if (!GetFileInformationByHandleEx(handle, kind, data, (uint)size)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return data;
    }

    private static string Resolve(SafeFileHandle handle)
    {
        var path = new StringBuilder(512);
        uint length = GetFinalPathNameByHandle(handle, path, (uint)path.Capacity, VolumeNameGuid);
        if (length >= path.Capacity)
        {
            path.EnsureCapacity(checked((int)length + 1));
            length = GetFinalPathNameByHandle(handle, path, (uint)path.Capacity, VolumeNameGuid);
        }
        if (length == 0 || length >= path.Capacity) throw new Win32Exception(Marshal.GetLastWin32Error());
        string result = path.ToString();
        if (!result.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase))
            throw new IOException("The local volume path could not be confirmed.");
        return result;
    }

    public void Dispose()
    {
        for (int i = handles.Count - 1; i >= 0; i--) handles[i].Dispose();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint length, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int informationClass,
        [Out] byte[] information, uint length);
}
