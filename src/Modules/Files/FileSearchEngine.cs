using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal sealed class FileSearchEngine
{
    public const string ToolName = "search_text_files";
    public const string SearchIntent = "搜索文件";
    public const int MaxQueryLength = 120;
    public const int MaxDepth = 8;
    public const int MaxEntriesVisited = 2000;
    public const int MaxFilesScanned = 200;
    public const int MaxTotalReadBytes = 4 * 1024 * 1024;
    public const int MaxMatches = 100;
    public const int MaxMatchesPerFile = 10;
    public const int SnippetMaxChars = 120;
    private const int ChunkBytes = 16384;
    private const string Stale = "根目录或授权已失效，请重新搜索。";

    private readonly FileRoots roots;
    private readonly Action<int> visited, readBytes;

    public FileSearchEngine(FileRoots roots, Action<int> visited = null, Action<int> readBytes = null)
    {
        this.roots = roots;
        this.visited = visited;
        this.readBytes = readBytes;
    }

    public static bool TryNormalizeQuery(string raw, out string normalized, out string error)
    {
        normalized = null;
        error = null;
        if (raw == null)
        {
            error = "请输入要搜索的关键字。";
            return false;
        }
        string trimmed = raw.Trim();
        if (trimmed.Length == 0)
        {
            error = "请输入要搜索的关键字。";
            return false;
        }
        if (trimmed.Length > MaxQueryLength)
        {
            error = "搜索关键字不能超过 120 个字符。";
            return false;
        }
        if (trimmed.Any(Char.IsControl))
        {
            error = "搜索关键字不能包含换行或控制字符。";
            return false;
        }
        normalized = trimmed;
        return true;
    }

    public sealed class SearchOperation
    {
        public readonly FileRoots.Root Root;
        public readonly string Query;
        public readonly bool CaseSensitive;
        public readonly CancellationToken Cancellation;
        public readonly Func<bool> SessionValid;

        public SearchOperation(FileRoots.Root root, string query, bool caseSensitive,
            CancellationToken cancellation, Func<bool> sessionValid)
        {
            Root = root;
            Query = query;
            CaseSensitive = caseSensitive;
            Cancellation = cancellation;
            SessionValid = sessionValid;
        }

        public AgentToolCall Call()
        {
            return new AgentToolCall(ToolName, new Dictionary<string, object> { { "search", this } });
        }
    }

    public sealed class SearchMatch
    {
        public readonly FileTools.Location Directory;
        public readonly LocalFileHandles.Entry File;
        public readonly string RelativePath;
        public readonly int LineNumber;
        public readonly string Snippet;

        public SearchMatch(FileTools.Location directory, LocalFileHandles.Entry file,
            string relativePath, int lineNumber, string snippet)
        {
            Directory = directory;
            File = file;
            RelativePath = relativePath;
            LineNumber = lineNumber;
            Snippet = snippet;
        }

        public string Label
        {
            get { return RelativePath + ":" + LineNumber + "  ·  " + Snippet; }
        }
    }

    public sealed class SearchResult : ToolResult
    {
        public readonly FileRoots.Root Root;
        public readonly SearchMatch[] Matches;
        public readonly int VisitedEntries;
        public readonly int ScannedFiles;
        public readonly long ReadBytes;
        public readonly int SkippedReparse;
        public readonly int SkippedOversize;
        public readonly int SkippedMultiLink;
        public readonly int SkippedBinary;
        public readonly bool Truncated;
        public readonly string TruncatedReason;

        public SearchResult(FileRoots.Root root, SearchMatch[] matches, int visitedEntries, int scannedFiles,
            long readBytes, int skippedReparse, int skippedOversize, int skippedMultiLink, int skippedBinary,
            bool truncated, string truncatedReason, string summary)
            : base(ToolStatus.Success, summary)
        {
            Root = root;
            Matches = matches;
            VisitedEntries = visitedEntries;
            ScannedFiles = scannedFiles;
            ReadBytes = readBytes;
            SkippedReparse = skippedReparse;
            SkippedOversize = skippedOversize;
            SkippedMultiLink = skippedMultiLink;
            SkippedBinary = skippedBinary;
            Truncated = truncated;
            TruncatedReason = truncatedReason ?? "";
        }

        public FileTools.Operation SelectMatch(SearchMatch match, CancellationToken cancellation, Func<bool> sessionValid)
        {
            if (match == null || match.Directory == null || match.File == null || match.File.Directory || match.File.Reparse)
                return null;
            if (Array.IndexOf(Matches, match) < 0) return null;
            return new FileTools.Operation(match.Directory, match.File, cancellation, sessionValid);
        }
    }

    private sealed class WalkState
    {
        public readonly SearchOperation Operation;
        public readonly string Query;
        public readonly StringComparison Comparison;
        public readonly string RootPrefix;
        public readonly List<SearchMatch> Matches = new List<SearchMatch>();
        public int VisitedEntries;
        public int ScannedFiles;
        public long ReadBytes;
        public int SkippedReparse;
        public int SkippedOversize;
        public int SkippedMultiLink;
        public int SkippedBinary;
        public bool Truncated;
        public string TruncatedReason;
        public bool StopHard;

        public WalkState(SearchOperation operation, string normalizedQuery)
        {
            Operation = operation;
            Query = normalizedQuery;
            Comparison = operation.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            RootPrefix = operation.Root.FinalPath.TrimEnd('\\') + "\\";
        }

        public void MarkTruncated(string reason, bool stopHard)
        {
            if (!Truncated)
            {
                Truncated = true;
                TruncatedReason = reason;
            }
            if (stopHard) StopHard = true;
        }
    }

    public void Register(AgentTools tools)
    {
        tools.RegisterReadAsync(ToolMetadata.SearchTextFiles, Valid,
            (args, begin) => Run((SearchOperation)args["search"], begin));
    }

    private static bool Valid(IDictionary<string, object> args)
    {
        object value;
        if (args.Count != 1 || !args.TryGetValue("search", out value)) return false;
        var operation = value as SearchOperation;
        if (operation == null || operation.Root == null || operation.SessionValid == null) return false;
        string normalized, error;
        return TryNormalizeQuery(operation.Query, out normalized, out error);
    }

    private Task<ToolResult> Run(SearchOperation operation, Func<bool> begin)
    {
        return Task.Run(delegate {
            bool started = false;
            try
            {
                operation.Cancellation.ThrowIfCancellationRequested();
                string query, queryError;
                if (!TryNormalizeQuery(operation.Query, out query, out queryError))
                    return new ToolResult(ToolStatus.InvalidArguments, queryError);

                using (roots.OpenCurrentConfig(operation.Root))
                using (var handles = LocalFileHandles.OpenRoot(operation.Root.Path, true))
                {
                    if (!handles.Id.Matches(operation.Root.Identity) || handles.FinalPath != operation.Root.FinalPath)
                        throw new IOException("The selected root changed.");
                    operation.Cancellation.ThrowIfCancellationRequested();
                    if (!operation.SessionValid() || !begin()) return AgentTools.Denied();
                    started = true;

                    var state = new WalkState(operation, query);
                    var rootLocation = new FileTools.Location(operation.Root);
                    WalkDirectory(handles, rootLocation, "", 0, state);
                    return BuildResult(state);
                }
            }
            catch (OperationCanceledException) { return new ToolResult(ToolStatus.Failed, "已取消搜索。"); }
            catch (Exception error)
            {
                if (!FileRoots.IsBoundaryError(error)) throw;
                return new ToolResult(started ? ToolStatus.Failed : ToolStatus.Denied, started ? "无法完成文件搜索。" : Stale);
            }
        });
    }

    public bool TryPublish(SearchOperation operation, bool success, Action publish)
    {
        if (operation == null || operation.Root == null || operation.SessionValid == null) return false;
        if (operation.Cancellation.IsCancellationRequested || !operation.SessionValid()) return false;
        if (!success) { publish(); return true; }
        try
        {
            using (roots.OpenCurrentConfig(operation.Root))
            using (var handles = LocalFileHandles.OpenRoot(operation.Root.Path, false))
            {
                if (!handles.Id.Matches(operation.Root.Identity) || handles.FinalPath != operation.Root.FinalPath)
                    return false;
                publish();
                return true;
            }
        }
        catch (Exception error)
        {
            if (!FileRoots.IsBoundaryError(error)) throw;
            return false;
        }
    }

    private void WalkDirectory(LocalFileHandles handles, FileTools.Location location, string relativeDir, int depth, WalkState state)
    {
        if (state.StopHard) return;
        state.Operation.Cancellation.ThrowIfCancellationRequested();

        var files = new List<LocalFileHandles.Entry>();
        var dirs = new List<LocalFileHandles.Entry>();
        foreach (var entry in handles.Enumerate(state.Operation.Cancellation))
        {
            state.VisitedEntries++;
            if (visited != null) visited(state.VisitedEntries);
            state.Operation.Cancellation.ThrowIfCancellationRequested();

            if (entry.Reparse)
            {
                state.SkippedReparse++;
            }
            else if (entry.Directory)
            {
                dirs.Add(entry);
            }
            else if (FileTools.IsSupportedExtension(entry.Name))
            {
                files.Add(entry);
            }

            if (state.VisitedEntries >= MaxEntriesVisited)
            {
                state.MarkTruncated("已达 2000 项目录遍历上限，仅展示部分搜索结果。", true);
                break;
            }
        }

        files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        foreach (var file in files)
        {
            if (state.StopHard) return;
            state.Operation.Cancellation.ThrowIfCancellationRequested();
            if (state.ScannedFiles >= MaxFilesScanned)
            {
                state.MarkTruncated("已达 200 个文本文件扫描上限，仅展示部分搜索结果。", true);
                return;
            }
            if (state.ReadBytes >= MaxTotalReadBytes)
            {
                state.MarkTruncated("已达 4 MiB 总读取字节上限，仅展示部分搜索结果。", true);
                return;
            }
            ScanFile(handles, location, relativeDir, file, state);
        }

        if (state.StopHard) return;
        if (dirs.Count == 0) return;
        if (depth >= MaxDepth)
        {
            state.MarkTruncated("已达 8 层目录深度上限，更深子目录未扫描。", false);
            return;
        }

        dirs.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        foreach (var dir in dirs)
        {
            if (state.StopHard) return;
            state.Operation.Cancellation.ThrowIfCancellationRequested();

            LocalFileHandles.Frame frame;
            try
            {
                frame = handles.PushChild(dir, true, false);
            }
            catch (Exception error)
            {
                if (!FileRoots.IsBoundaryError(error)) throw;
                VerifyRootStillValid(state.Operation.Root);
                continue;
            }

            try
            {
                if (!handles.FinalPath.StartsWith(state.RootPrefix, StringComparison.Ordinal))
                    throw new IOException("Path escaped the selected root.");
                var childLocation = new FileTools.Location(location, dir);
                string childRelative = relativeDir.Length == 0 ? dir.Name : relativeDir + "\\" + dir.Name;
                WalkDirectory(handles, childLocation, childRelative, depth + 1, state);
            }
            finally
            {
                handles.RestoreFrame(frame);
            }
        }
    }

    private void ScanFile(LocalFileHandles handles, FileTools.Location dirLocation, string relativeDir,
        LocalFileHandles.Entry entry, WalkState state)
    {
        if (entry.Size > FileTools.MaxFileBytes)
        {
            state.SkippedOversize++;
            return;
        }

        LocalFileHandles.Frame frame;
        try
        {
            frame = handles.PushChild(entry, false, true);
        }
        catch (Exception error)
        {
            if (!FileRoots.IsBoundaryError(error)) throw;
            VerifyRootStillValid(state.Operation.Root);
            return;
        }

        try
        {
            if (!handles.FinalPath.StartsWith(state.RootPrefix, StringComparison.Ordinal))
                throw new IOException("Path escaped the selected root.");

            long length;
            bool notSingleLink;
            if (!FileTools.TrySingleLinkLength(handles, out length, out notSingleLink))
            {
                if (notSingleLink) state.SkippedMultiLink++;
                return;
            }
            if (length > FileTools.MaxFileBytes)
            {
                state.SkippedOversize++;
                return;
            }

            long remaining = MaxTotalReadBytes - state.ReadBytes;
            if (remaining <= 0)
            {
                state.MarkTruncated("已达 4 MiB 总读取字节上限，仅展示部分搜索结果。", true);
                return;
            }
            state.ScannedFiles++;
            if (length == 0) return;
            int toRead = (int)Math.Min(length, remaining);
            bool partialFile = toRead < length;
            var bytes = new byte[toRead];

            using (var stream = new FileStream(handles.Handle, FileAccess.Read, 4096, false))
            {
                int offset = 0;
                while (offset < toRead)
                {
                    state.Operation.Cancellation.ThrowIfCancellationRequested();
                    int chunk = Math.Min(ChunkBytes, toRead - offset);
                    int count = stream.Read(bytes, offset, chunk);
                    if (count == 0) throw new IOException("Unexpected end of file.");
                    state.ReadBytes += count;
                    if (readBytes != null) readBytes(count);
                    if (offset == 0 && FileTools.LooksBinaryPrefix(bytes, count))
                    {
                        state.SkippedBinary++;
                        return;
                    }
                    offset += count;
                }
                if (handles.SingleLinkLength() != length)
                    throw new IOException("File changed during search.");
            }

            if (partialFile)
                state.MarkTruncated("已达 4 MiB 总读取字节上限，仅展示部分搜索结果。", true);

            string text;
            try { text = FileTools.DecodeText(bytes, partialFile); }
            catch (FormatException)
            {
                state.SkippedBinary++;
                return;
            }

            string relativePath = relativeDir.Length == 0 ? entry.Name : relativeDir + "\\" + entry.Name;
            MatchLines(text, dirLocation, entry, relativePath, state);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            if (!FileRoots.IsBoundaryError(error)) throw;
            VerifyRootStillValid(state.Operation.Root);
        }
        finally
        {
            handles.RestoreFrame(frame);
        }
    }

    private void VerifyRootStillValid(FileRoots.Root root)
    {
        using (roots.OpenCurrentConfig(root))
        using (var check = LocalFileHandles.OpenRoot(root.Path, false))
        {
            if (!check.Id.Matches(root.Identity) || check.FinalPath != root.FinalPath)
                throw new IOException("The selected root changed.");
        }
    }

    private static void MatchLines(string text, FileTools.Location dirLocation, LocalFileHandles.Entry entry,
        string relativePath, WalkState state)
    {
        int lineNumber = 1;
        int pos = 0;
        int fileMatches = 0;
        int len = text.Length;
        while (pos <= len)
        {
            state.Operation.Cancellation.ThrowIfCancellationRequested();
            int lineEnd = pos;
            while (lineEnd < len && text[lineEnd] != '\n' && text[lineEnd] != '\r') lineEnd++;
            int lineLen = lineEnd - pos;
            if (lineLen >= state.Query.Length)
            {
                int hit = text.IndexOf(state.Query, pos, lineLen, state.Comparison);
                if (hit >= 0)
                {
                    string line = text.Substring(pos, lineLen);
                    string snippet = BuildSnippet(line, hit - pos, state.Query.Length, SnippetMaxChars);
                    state.Matches.Add(new SearchMatch(dirLocation, entry, relativePath, lineNumber, snippet));
                    fileMatches++;
                    if (state.Matches.Count >= MaxMatches)
                    {
                        state.MarkTruncated("已达 100 条命中上限，仅展示部分搜索结果。", true);
                        return;
                    }
                    if (fileMatches >= MaxMatchesPerFile) return;
                }
            }
            if (lineEnd >= len) break;
            if (text[lineEnd] == '\r' && lineEnd + 1 < len && text[lineEnd + 1] == '\n') pos = lineEnd + 2;
            else pos = lineEnd + 1;
            lineNumber++;
        }
    }

    internal static string BuildSnippet(string line, int matchIndex, int matchLength, int maxChars)
    {
        if (String.IsNullOrEmpty(line)) return "";
        if (maxChars < 8) maxChars = 8;

        int start = 0;
        int end = line.Length;
        bool prefixEllipsis = false;
        bool suffixEllipsis = false;

        if (line.Length > maxChars)
        {
            int budget = maxChars;
            int context = Math.Max(0, (budget - matchLength) / 2);
            start = Math.Max(0, matchIndex - context);
            if (start > 0)
            {
                prefixEllipsis = true;
                budget--;
            }
            end = Math.Min(line.Length, start + budget);
            if (end < line.Length)
            {
                suffixEllipsis = true;
                if (end - start >= budget && budget > 1) end--;
            }
            if (end == line.Length && end - start < budget)
            {
                start = Math.Max(0, end - budget);
                prefixEllipsis = start > 0;
                if (prefixEllipsis && end - start >= maxChars) start++;
            }
            if (start < end && Char.IsLowSurrogate(line[start])) start++;
            if (end > start && Char.IsHighSurrogate(line[end - 1])) end--;
        }

        var builder = new StringBuilder(maxChars);
        if (prefixEllipsis) builder.Append('…');
        int contentLimit = maxChars - (prefixEllipsis ? 1 : 0) - (suffixEllipsis ? 1 : 0);
        for (int i = start; i < end && builder.Length < (prefixEllipsis ? 1 : 0) + contentLimit; i++)
        {
            char ch = line[i];
            if (Char.IsHighSurrogate(ch))
            {
                if (i + 1 < end && Char.IsLowSurrogate(line[i + 1]) &&
                    builder.Length + 2 <= (prefixEllipsis ? 1 : 0) + contentLimit)
                {
                    builder.Append(ch);
                    builder.Append(line[i + 1]);
                    i++;
                }
                continue;
            }
            if (Char.IsLowSurrogate(ch)) continue;
            if (ch == '\t') builder.Append(' ');
            else if (!Char.IsControl(ch)) builder.Append(ch);
        }
        if (suffixEllipsis) builder.Append('…');
        return builder.ToString().Trim();
    }

    private static SearchResult BuildResult(WalkState state)
    {
        var parts = new List<string>();
        parts.Add(state.Matches.Count == 0
            ? "未找到匹配内容"
            : "找到 " + state.Matches.Count + " 条匹配");
        parts.Add("扫描 " + state.ScannedFiles + " 个文本文件");
        int skipped = state.SkippedReparse + state.SkippedOversize + state.SkippedMultiLink + state.SkippedBinary;
        if (skipped > 0) parts.Add("跳过 " + skipped + " 项");
        string summary = String.Join(" · ", parts) + "。";
        if (state.Truncated && !String.IsNullOrEmpty(state.TruncatedReason))
            summary += " " + state.TruncatedReason;
        return new SearchResult(state.Operation.Root, state.Matches.ToArray(), state.VisitedEntries,
            state.ScannedFiles, state.ReadBytes, state.SkippedReparse, state.SkippedOversize,
            state.SkippedMultiLink, state.SkippedBinary, state.Truncated, state.TruncatedReason, summary);
    }
}
