using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal sealed class FileTools
{
    public const string ListDir = "list_dir", ReadText = "read_text_file";
    public const string ListIntent = "查看文件夹", ReadIntent = "读取文件";
    public const int EntryLimit = 500, PreviewBytes = 65536, MaxFileBytes = 1048576;
    private const string Stale = "根目录或选择已失效，请重新浏览。";
    private static readonly HashSet<string> Extensions = new HashSet<string>(
        new[] { ".txt", ".md", ".json", ".csv", ".log" }, StringComparer.OrdinalIgnoreCase);
    private static readonly byte[][] BinarySignatures = {
        new byte[] { 0x4d, 0x5a, 0x90, 0x00 }, new byte[] { 0x7f, 0x45, 0x4c, 0x46 },
        new byte[] { 0x50, 0x4b, 0x03, 0x04 }, new byte[] { 0x50, 0x4b, 0x05, 0x06 },
        new byte[] { 0x89, 0x50, 0x4e, 0x47 }, new byte[] { 0xff, 0xd8, 0xff },
        new byte[] { 0x1f, 0x8b }, Encoding.ASCII.GetBytes("%PDF-"), Encoding.ASCII.GetBytes("GIF89a"),
        Encoding.ASCII.GetBytes("GIF87a")
    };

    private readonly FileRoots roots;
    private readonly Action<int> visited, readBytes;
    private readonly FileSearchEngine search;

    public FileTools(FileRoots roots, Action<int> visited = null, Action<int> readBytes = null)
    {
        this.roots = roots;
        this.visited = visited;
        this.readBytes = readBytes;
        this.search = new FileSearchEngine(roots, OnVisited, OnReadBytes);
    }

    private void OnVisited(int count) { if (visited != null) visited(count); }
    private void OnReadBytes(int count) { if (readBytes != null) readBytes(count); }

    public sealed class Location
    {
        public readonly FileRoots.Root Root;
        public readonly Location Parent;
        public readonly LocalFileHandles.Entry Entry;

        public Location(FileRoots.Root root) { Root = root; }

        internal Location(Location parent, LocalFileHandles.Entry entry)
        {
            Root = parent.Root;
            Parent = parent;
            Entry = entry;
        }

        public string Label { get { return Parent == null ? Root.Path : Path.Combine(Parent.Label, Entry.Name); } }
    }

    public sealed class Operation
    {
        public readonly Location Location;
        public readonly LocalFileHandles.Entry File;
        public readonly CancellationToken Cancellation;
        public readonly Func<bool> SessionValid;

        public Operation(Location location, CancellationToken cancellation, Func<bool> sessionValid)
            : this(location, null, cancellation, sessionValid) { }

        internal Operation(Location location, LocalFileHandles.Entry file, CancellationToken cancellation, Func<bool> sessionValid)
        {
            Location = location;
            File = file;
            Cancellation = cancellation;
            SessionValid = sessionValid;
        }

        public AgentToolCall Call()
        {
            return new AgentToolCall(File == null ? ListDir : ReadText, new Dictionary<string, object> { { "selection", this } });
        }
    }

    public sealed class Result : ToolResult
    {
        public readonly Location Location;
        public readonly LocalFileHandles.Entry[] Entries;
        public readonly bool Limited;

        public Result(Location location, LocalFileHandles.Entry[] entries, bool limited)
            : base(ToolStatus.Success, limited ? "已达 500 项显示上限，仅显示本次枚举的部分条目。" : "")
        {
            Location = location;
            Entries = entries;
            Limited = limited;
        }

        public Location Enter(LocalFileHandles.Entry entry)
        {
            return entry != null && entry.Directory && !entry.Reparse && Entries.Contains(entry)
                ? new Location(Location, entry) : null;
        }

        public Operation SelectFile(LocalFileHandles.Entry entry, CancellationToken cancellation, Func<bool> sessionValid)
        {
            return entry != null && !entry.Directory && !entry.Reparse && Entries.Contains(entry)
                ? new Operation(Location, entry, cancellation, sessionValid) : null;
        }
    }

    public void Register(AgentTools tools)
    {
        tools.RegisterReadAsync(ToolMetadata.ListDir,
            args => Valid(args, false), (args, begin) => Run((Operation)args["selection"], begin));
        tools.RegisterReadAsync(ToolMetadata.ReadTextFile,
            args => Valid(args, true), (args, begin) => Run((Operation)args["selection"], begin));
        search.Register(tools);
    }

    public bool TryPublishSearch(FileSearchEngine.SearchOperation operation, bool success, Action publish)
    {
        return search.TryPublish(operation, success, publish);
    }

    private static bool Valid(IDictionary<string, object> args, bool file)
    {
        object value;
        if (args.Count != 1 || !args.TryGetValue("selection", out value)) return false;
        var operation = value as Operation;
        return operation != null && (operation.File != null) == file;
    }

    private Task<ToolResult> Run(Operation operation, Func<bool> begin)
    {
        return Task.Run(delegate {
            bool started = false;
            try
            {
                operation.Cancellation.ThrowIfCancellationRequested();
                using (roots.OpenCurrentConfig(operation.Location.Root))
                using (var handles = Open(operation, true))
                {
                    long length = 0;
                    if (operation.File != null)
                    {
                        if (!Extensions.Contains(Path.GetExtension(operation.File.Name)))
                            return new ToolResult(ToolStatus.Denied, "请选择支持的文本文件。");
                        bool ignoredNotSingleLink;
                        if (!TrySingleLinkLength(handles, out length, out ignoredNotSingleLink))
                            return new ToolResult(ToolStatus.Denied, "文件链接数无法确认或不为 1，已拒绝读取。");
                        if (length > MaxFileBytes) return new ToolResult(ToolStatus.Denied, "文件超过 1 MiB，已拒绝读取。");
                    }
                    operation.Cancellation.ThrowIfCancellationRequested();
                    if (!operation.SessionValid() || !begin()) return AgentTools.Denied();
                    started = true;
                    if (operation.File == null) return Browse(operation, handles);
                    return Read(operation, handles, length);
                }
            }
            catch (OperationCanceledException) { return new ToolResult(ToolStatus.Failed, "已取消。"); }
            catch (Exception error)
            {
                if (!FileRoots.IsBoundaryError(error)) throw;
                return new ToolResult(started ? ToolStatus.Failed : ToolStatus.Denied, started ? "无法完成文件操作。" : Stale);
            }
        });
    }

    public bool TryPublish(Operation operation, bool success, Action publish)
    {
        if (operation.Cancellation.IsCancellationRequested || !operation.SessionValid()) return false;
        if (!success) { publish(); return true; }
        try
        {
            using (roots.OpenCurrentConfig(operation.Location.Root))
            using (var handles = Open(operation, false))
            {
                long length;
                bool ignoredNotSingleLink;
                if (operation.File != null && !TrySingleLinkLength(handles, out length, out ignoredNotSingleLink)) return false;
                publish();
                return true;
            }
        }
        catch (Exception error) { if (!FileRoots.IsBoundaryError(error)) throw; return false; }
    }

    internal static bool TrySingleLinkLength(LocalFileHandles handles, out long length, out bool notSingleLink)
    {
        notSingleLink = false;
        try { length = handles.SingleLinkLength(); return true; }
        catch (IOException error)
        {
            notSingleLink = error.Message != null && error.Message.IndexOf("hard link", StringComparison.OrdinalIgnoreCase) >= 0;
            length = 0;
            return false;
        }
        catch (Exception error) { if (!FileRoots.IsBoundaryError(error)) throw; length = 0; return false; }
    }

    internal static bool IsSupportedExtension(string fileName)
    {
        return !String.IsNullOrEmpty(fileName) && Extensions.Contains(Path.GetExtension(fileName));
    }

    internal static bool LooksBinaryPrefix(byte[] bytes, int count)
    {
        if (bytes == null || count <= 0) return false;
        int start = count >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf ? 3 : 0;
        int available = count - start;
        foreach (var signature in BinarySignatures)
        {
            if (available < signature.Length) continue;
            bool match = true;
            for (int i = 0; i < signature.Length; i++)
            {
                if (bytes[start + i] != signature[i]) { match = false; break; }
            }
            if (match) return true;
        }
        for (int i = start; i < count; i++)
        {
            byte b = bytes[i];
            if (b < 0x20 && b != 0x09 && b != 0x0a && b != 0x0d) return true;
        }
        return false;
    }

    internal static string DecodeText(byte[] bytes, bool limited)
    {
        return Decode(bytes, limited);
    }

    private static LocalFileHandles Open(Operation operation, bool accessData)
    {
        var location = operation.Location;
        var root = location.Root;
        bool enumerate = accessData && operation.File == null;
        var handles = LocalFileHandles.OpenRoot(root.Path, enumerate && location.Parent == null);
        try
        {
            if (!handles.Id.Matches(root.Identity) || handles.FinalPath != root.FinalPath)
                throw new IOException("The selected root changed.");
            var chain = new Stack<Location>();
            for (var current = location; current.Parent != null; current = current.Parent) chain.Push(current);
            foreach (var child in chain)
            {
                operation.Cancellation.ThrowIfCancellationRequested();
                handles.OpenChild(child.Entry, enumerate && child == location, false);
            }
            if (operation.File != null) handles.OpenChild(operation.File, false, accessData);
            if (handles.FinalPath != root.FinalPath &&
                !handles.FinalPath.StartsWith(root.FinalPath.TrimEnd('\\') + "\\", StringComparison.Ordinal))
                throw new IOException("Path escaped the selected root.");
            return handles;
        }
        catch { handles.Dispose(); throw; }
    }

    private ToolResult Browse(Operation operation, LocalFileHandles handles)
    {
        var items = new List<LocalFileHandles.Entry>();
        foreach (var entry in handles.Enumerate(operation.Cancellation))
        {
            items.Add(entry);
            if (visited != null) visited(items.Count);
            operation.Cancellation.ThrowIfCancellationRequested();
            if (items.Count == EntryLimit) break;
        }
        return new Result(operation.Location, items.ToArray(), items.Count == EntryLimit);
    }

    private ToolResult Read(Operation operation, LocalFileHandles handles, long length)
    {
        var bytes = new byte[(int)Math.Min(length, PreviewBytes)];
        using (var stream = new FileStream(handles.Handle, FileAccess.Read, 1, false))
        {
            int offset = 0;
            while (offset < bytes.Length)
            {
                operation.Cancellation.ThrowIfCancellationRequested();
                int count = stream.Read(bytes, offset, bytes.Length - offset);
                if (count == 0) throw new IOException("Unexpected end of file.");
                if (readBytes != null) readBytes(count);
                offset += count;
            }
            if (handles.SingleLinkLength() != length) throw new IOException("File changed during preview.");
        }
        try
        {
            bool limited = length > PreviewBytes;
            string text = Decode(bytes, limited);
            return new ToolResult(ToolStatus.Success, (limited ? "仅预览前 64 KiB\n\n" : "") + (text.Length == 0 ? "空文件" : text));
        }
        catch (FormatException)
        {
            return new ToolResult(ToolStatus.Failed, "文件包含二进制数据或无效的 UTF-8，无法预览。");
        }
    }

    private static string Decode(byte[] bytes, bool limited)
    {
        int start = bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf ? 3 : 0;
        foreach (var signature in BinarySignatures)
            if (bytes.Length - start >= signature.Length && signature.SequenceEqual(bytes.Skip(start).Take(signature.Length)))
                throw new FormatException("Binary signature.");
        var decoder = new UTF8Encoding(false, true).GetDecoder();
        var chars = new char[bytes.Length - start];
        int count;
        try { count = decoder.GetChars(bytes, start, bytes.Length - start, chars, 0, !limited); }
        catch (DecoderFallbackException error) { throw new FormatException("Invalid UTF-8.", error); }
        string text = new string(chars, 0, count);
        if (text.Any(ch => Char.IsControl(ch) && ch != '\t' && ch != '\n' && ch != '\r'))
            throw new FormatException("Binary control character.");
        return text;
    }
}
