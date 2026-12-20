using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal static class FileToolTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static async Task Run(string directory)
    {
        var root = Path.Combine(directory, "files");
        var adjacent = root + "-old";
        var child = Path.Combine(root, "子目录");
        Directory.CreateDirectory(child);
        Directory.CreateDirectory(adjacent);
        try { await Verify(directory, root, adjacent, child); }
        finally
        {
            foreach (var path in new[] { child, root, adjacent })
            {
                foreach (var file in Directory.GetFiles(path)) File.Delete(file);
                Directory.Delete(path);
            }
        }
    }

    private static async Task Verify(string directory, string root, string adjacent, string child)
    {
        var config = Path.Combine(directory, "file-roots.json");
        var json = new JavaScriptSerializer();
        var roots = new FileRoots(directory);
        Check((await roots.LoadAsync()).Roots.Length == 0, "missing file roots fail closed");
        File.WriteAllText(config, "{");
        Check((await roots.LoadAsync()).Roots.Length == 0, "malformed roots fail closed");
        var main = new { id = "main", name = "同名", path = root };
        var neighbor = new { id = "neighbor", name = "同名", path = adjacent };
        File.WriteAllText(config, json.Serialize(new { roots = new[] { main, neighbor,
            new { id = "Dup", name = "冲突", path = root }, new { id = "dup", name = "冲突", path = adjacent },
            new { id = "relative", name = "相对", path = "files" },
            new { id = "ads", name = "数据流", path = root + ":other" },
            new { id = "parent", name = "父路径", path = root + @"\.." } } }));
        var catalog = await roots.LoadAsync();
        Check(catalog.Roots.Select(entry => entry.Id).SequenceEqual(new[] { "main", "neighbor" }) &&
            catalog.Notice.Contains("ID 重复"), "roots enforce absolute path and case-insensitive duplicate IDs");

        foreach (var ext in new[] { "txt", "md", "json", "csv", "log" })
            File.WriteAllText(Path.Combine(root, "valid." + ext), "标记 SENTINEL_FILE_CONTENT " + ext, new UTF8Encoding(true));
        File.WriteAllText(Path.Combine(root, "invalid.txt.exe"), "not a text extension");
        File.WriteAllBytes(Path.Combine(root, "binary.txt"), new byte[] { 0x41, 0, 0x42, 0x43 });
        File.WriteAllText(Path.Combine(root, "pdf.txt"), "%PDF-1.7\nascii content");
        File.WriteAllBytes(Path.Combine(root, "bad.txt"), new byte[] { 0x61, 0xe4, 0xb8 });
        File.WriteAllBytes(Path.Combine(root, "empty.txt"), new byte[0]);
        File.WriteAllText(Path.Combine(root, "exact.log"), new string('a', FileTools.PreviewBytes), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(root, "more.log"), new string('a', FileTools.PreviewBytes + 1), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(root, "split.log"), new string('a', FileTools.PreviewBytes - 1) + "中",
            new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(root, "maximum.txt"), new string('b', FileTools.MaxFileBytes), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(root, "oversize.txt"), new string('b', FileTools.MaxFileBytes + 1), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(root, "replace.txt"), "old");
        File.WriteAllText(Path.Combine(child, "lower.txt"), "nested");
        File.WriteAllText(Path.Combine(adjacent, "secret.txt"), "OUTSIDE_MARKER");

        int visited = 0, bytes = 0;
        CancellationTokenSource stop = null;
        var tools = new AgentTools(() => "persona", () => 0);
        var files = new FileTools(roots, count => {
            visited++;
            if (stop != null && count == 17) stop.Cancel();
        }, size => bytes += size);
        files.Register(tools);
        var scope = new FileTools.Location(catalog.Roots[0]);
        Func<FileTools.Operation, Task<ToolResult>> execute = selection => tools.ExecuteAsync(
            tools.BeginRequest(selection.File == null ? ToolIntent.ListDir : ToolIntent.ReadTextFile), selection.Call());
        var dir = new FileTools.Operation(scope, CancellationToken.None, () => true);
        var result = await execute(dir);
        var list = result as FileTools.Result;
        Check(list != null && !list.Limited && list.Entries.Length == 17 && bytes == 0,
            "one directory level and zero reads: " + result.Status + " " + result.Text + (list == null ? "" : " count=" + list.Entries.Length));
        var subdir = list.Enter(list.Entries.Single(item => item.Name == "子目录"));
        var lower = await execute(new FileTools.Operation(subdir, CancellationToken.None, () => true)) as FileTools.Result;
        Check(lower != null && lower.Entries.Single().Name == "lower.txt" && subdir.Parent == scope, "list child by enumerated identity");
        Func<string, FileTools.Operation> select = name => list.SelectFile(
            list.Entries.Single(entry => entry.Name == name), CancellationToken.None, () => true);

        foreach (var ext in new[] { "txt", "md", "json", "csv", "log" })
            Check((await execute(select("valid." + ext))).Text == "标记 SENTINEL_FILE_CONTENT " + ext, "supported extension and UTF-8 BOM");
        Check((await execute(select("empty.txt"))).Text == "空文件", "empty file is allowed");
        foreach (string invalid in new[] { "binary.txt", "pdf.txt", "bad.txt" })
            Check((await execute(select(invalid))).Status == ToolStatus.Failed, "unsupported encoding or binary: " + invalid);
        foreach (var expected in new[] { "exact.log", "more.log", "split.log", "maximum.txt" })
        {
            bytes = 0;
            var preview = await execute(select(expected));
            Check(preview.Status == ToolStatus.Success && bytes == FileTools.PreviewBytes &&
                preview.Text.StartsWith("仅预览", StringComparison.Ordinal) == (expected != "exact.log") &&
                !preview.Text.Contains("\ufffd") && !preview.Text.Contains("中"), "preview limit and valid boundary: " + expected);
        }
        bytes = 0;
        foreach (string denied in new[] { "oversize.txt", "invalid.txt.exe" })
            Check((await execute(select(denied))).Status == ToolStatus.Denied && bytes == 0, "denial reads zero bytes: " + denied);

        var differentRoot = await execute(new FileTools.Operation(new FileTools.Location(catalog.Roots[1]),
            CancellationToken.None, () => true)) as FileTools.Result;
        Check(list.SelectFile(differentRoot.Entries.Single(), CancellationToken.None, () => true) == null,
            "entries from another listing are not accepted");
        var forged = new LocalFileHandles.Entry(Path.Combine(adjacent, "secret.txt"), 0, 14, differentRoot.Entries[0].Id);
        Check(list.SelectFile(forged, CancellationToken.None, () => true) == null &&
            (await execute(new FileTools.Operation(scope, forged, CancellationToken.None, () => true))).Status == ToolStatus.Denied &&
            bytes == 0, "absolute path and sibling prefix cannot escape selected root");
        foreach (var name in new[] { "..", @"..\files-old\secret.txt", "valid.txt:stream" })
        {
            var bad = new LocalFileHandles.Entry(name, 0, 14, differentRoot.Entries[0].Id);
            Check((await execute(new FileTools.Operation(scope, bad, CancellationToken.None, () => true))).Status == ToolStatus.Denied &&
                bytes == 0, "invalid path component rejected without reading");
        }
        var reparseFile = new LocalFileHandles.Entry("valid.txt", (int)FileAttributes.ReparsePoint, 9,
            list.Entries.Single(entry => entry.Name == "valid.txt").Id);
        Check(list.SelectFile(reparseFile, CancellationToken.None, () => true) == null &&
            (await execute(new FileTools.Operation(scope, reparseFile, CancellationToken.None, () => true))).Status == ToolStatus.Denied &&
            bytes == 0, "file reparse attributes fail closed before content read");
        File.Move(Path.Combine(root, "replace.txt"), Path.Combine(root, "held.tmp"));
        File.WriteAllText(Path.Combine(root, "replace.txt"), "new");
        Check((await execute(select("replace.txt"))).Status == ToolStatus.Denied && bytes == 0, "file identity changed since listing");

        var localResult = await execute(select("valid.txt"));
        Check(localResult.Status == ToolStatus.Success && localResult.Text.Contains("SENTINEL_FILE_CONTENT"), "synthetic file result fixture");

        for (int i = 0; i < 1200; i++) File.WriteAllText(Path.Combine(root, "entry-" + i + ".dat"), "");
        visited = 0;
        list = await execute(dir) as FileTools.Result;
        Check(list != null && list.Entries.Length == FileTools.EntryLimit && list.Limited &&
            visited == FileTools.EntryLimit, "enumeration stops as soon as the fixed cap is reached");
        visited = 0;
        using (stop = new CancellationTokenSource())
        {
            result = await execute(new FileTools.Operation(scope, stop.Token, () => true));
            Check(result.Status == ToolStatus.Failed && visited == 17 && stop.IsCancellationRequested, "worker stops during native enumeration");
        }
        stop = null;

        await ModelBoundary(tools, dir, adjacent, new PersonalityStore(directory));
        var staleList = await execute(dir);
        File.AppendAllText(config, " ");
        bool displayed = false;
        Check(staleList.Status == ToolStatus.Success && !files.TryPublish(dir, true, () => displayed = true) && !displayed,
            "config changes suppress a successfully completed result");

        // U-012: restoring identical file-roots.json bytes and LastWriteTimeUtc keeps old root session invalid (ChangeTime)
        var freshRoots = await roots.LoadAsync();
        var freshScope = new FileTools.Location(freshRoots.Roots[0]);
        var freshDir = new FileTools.Operation(freshScope, CancellationToken.None, () => true);
        var freshResult = await execute(freshDir);
        Check(freshResult.Status == ToolStatus.Success, "fresh root listing succeeds before restore test");
        var cfgBytes = File.ReadAllBytes(config);
        var cfgTime = File.GetLastWriteTimeUtc(config);
        // Cross Windows' 15.625ms coarse system clock tick so NTFS ChangeTime advances reliably on Windows Server.
        Thread.Sleep(25);
        File.WriteAllText(config, "{\"roots\":[]}");
        File.WriteAllBytes(config, cfgBytes);
        File.SetLastWriteTimeUtc(config, cfgTime);
        bool openThrew = false;
        try { using (roots.OpenCurrentConfig(freshRoots.Roots[0])) { } }
        catch (IOException) { openThrew = true; }
        bool restoredDisplayed = false;
        Check(openThrew && !files.TryPublish(freshDir, true, () => restoredDisplayed = true) && !restoredDisplayed,
            "U-012: restoring file-roots.json bytes and LastWriteTimeUtc still invalidates prior root session");
        await VerifySearch(directory, adjacent);
        Console.WriteLine("PASS: file roots, native metadata, containment and selection IDs, 500 item cancellation, UTF-8/security, byte caps and text search");
    }

    private static async Task VerifySearch(string directory, string adjacent)
    {
        var searchBase = Path.Combine(directory, "search-suite");
        var rootMain = Path.Combine(searchBase, "main");
        var rootEntries = Path.Combine(searchBase, "many-entries");
        var rootFiles = Path.Combine(searchBase, "many-files");
        var rootBytes = Path.Combine(searchBase, "many-bytes");
        var rootMatches = Path.Combine(searchBase, "many-matches");
        var cfgDir = Path.Combine(searchBase, "cfg");
        foreach (var d in new[] { searchBase, rootMain, rootEntries, rootFiles, rootBytes, rootMatches, cfgDir })
            Directory.CreateDirectory(d);
        try
        {
            var json = new JavaScriptSerializer();
            var cfgFile = Path.Combine(cfgDir, "file-roots.json");
            File.WriteAllText(cfgFile, json.Serialize(new {
                roots = new[] {
                    new { id = "main", name = "主搜索根", path = rootMain },
                    new { id = "entries", name = "超条目根", path = rootEntries },
                    new { id = "files", name = "超文件根", path = rootFiles },
                    new { id = "bytes", name = "超字节根", path = rootBytes },
                    new { id = "matches", name = "超命中根", path = rootMatches }
                }
            }));

            // FS-01 & FS-03 & FS-04 (depth)
            File.WriteAllText(Path.Combine(rootMain, "bom.md"),
                "第一行无关\r\n第二行命中 NeedleCase 测试\n第三行另一处 needlecase\n", new UTF8Encoding(true));
            var manyPerFile = new StringBuilder();
            for (int i = 1; i <= 15; i++) manyPerFile.Append("row ").Append(i).Append(" NeedleCase\n");
            File.WriteAllText(Path.Combine(rootMain, "perfile.txt"), manyPerFile.ToString(), new UTF8Encoding(false));
            string longPrefix = new string('前', 80) + "\uD83D\uDE80";
            string longSuffix = "\uD83D\uDE80" + new string('后', 80);
            File.WriteAllText(Path.Combine(rootMain, "longline.log"),
                longPrefix + "NeedleCase\t代理对测试" + longSuffix, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(rootMain, "ignored.exe"), "NeedleCase should never be read");
            File.WriteAllText(Path.Combine(rootMain, "oversize.txt"),
                "NeedleCase" + new string('x', FileTools.MaxFileBytes), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(rootMain, "pdf.txt"), "%PDF-1.7\nNeedleCase");
            File.WriteAllBytes(Path.Combine(rootMain, "zero.txt"), new byte[] { 0x4e, 0x00, 0x41, 0x42 });
            File.WriteAllBytes(Path.Combine(rootMain, "badutf8.txt"), new byte[] { 0x61, 0xe4, 0xb8 });
            File.WriteAllBytes(Path.Combine(rootMain, "empty.csv"), new byte[0]);

            string cur = rootMain;
            for (int d = 1; d <= 9; d++)
            {
                cur = Path.Combine(cur, "d" + d);
                Directory.CreateDirectory(cur);
                if (d == 8) File.WriteAllText(Path.Combine(cur, "at8.txt"), "depth8 NeedleCase", new UTF8Encoding(false));
                if (d == 9) File.WriteAllText(Path.Combine(cur, "at9.txt"), "depth9 NeedleCase", new UTF8Encoding(false));
            }

            // Cap fixtures
            for (int i = 0; i < FileSearchEngine.MaxEntriesVisited + 50; i++)
                File.WriteAllBytes(Path.Combine(rootEntries, "e" + i.ToString("D4") + ".dat"), new byte[0]);
            for (int i = 0; i < FileSearchEngine.MaxFilesScanned + 15; i++)
                File.WriteAllText(Path.Combine(rootFiles, "f" + i.ToString("D4") + ".txt"), "no-hit", new UTF8Encoding(false));
            string bigChunk = new string('z', 900 * 1024);
            for (int i = 0; i < 5; i++)
                File.WriteAllText(Path.Combine(rootBytes, "b" + i + ".txt"), bigChunk, new UTF8Encoding(false));
            var tenHits = new StringBuilder();
            for (int i = 0; i < 10; i++) tenHits.Append("hit ").Append(i).Append(" CAP_TOKEN\n");
            for (int i = 0; i < 12; i++)
                File.WriteAllText(Path.Combine(rootMatches, "m" + i.ToString("D2") + ".txt"), tenHits.ToString(), new UTF8Encoding(false));

            int visited = 0;
            long bytes = 0;
            CancellationTokenSource cancelAt = null;
            var roots = new FileRoots(cfgDir);
            var catalog = await roots.LoadAsync();
            Check(catalog.Roots.Length == 5, "search fixture roots loaded");

            var tools = new AgentTools(() => "persona", () => 0);
            var files = new FileTools(roots, count => {
                visited = count;
                if (cancelAt != null && count == 15) cancelAt.Cancel();
            }, size => bytes += size);
            files.Register(tools);

            Func<FileSearchEngine.SearchOperation, Task<ToolResult>> runSearch = op =>
                tools.ExecuteAsync(tools.BeginRequest(ToolIntent.SearchTextFiles), op.Call());

            // FS-02 invalid queries read zero bytes
            bytes = 0;
            foreach (string bad in new[] { "", "   ", new string('a', FileSearchEngine.MaxQueryLength + 1), "a\nb", "a\rb", "a\0b", "a\tb" })
            {
                var badOp = new FileSearchEngine.SearchOperation(catalog.Roots[0], bad, false, CancellationToken.None, () => true);
                var badRes = await runSearch(badOp);
                Check(badRes.Status == ToolStatus.InvalidArguments && bytes == 0, "FS-02 invalid search query rejected with zero reads");
            }

            // FS-01 & FS-03 & depth cap
            bytes = 0;
            var mainOp = new FileSearchEngine.SearchOperation(catalog.Roots[0], "NeedleCase", false, CancellationToken.None, () => true);
            var mainRes = await runSearch(mainOp) as FileSearchEngine.SearchResult;
            Check(mainRes != null && mainRes.Status == ToolStatus.Success, "FS-01 main search succeeded");
            Check(mainRes.Matches.Any(m => m.RelativePath == "bom.md" && m.LineNumber == 2) &&
                mainRes.Matches.Any(m => m.RelativePath == "bom.md" && m.LineNumber == 3), "FS-01 UTF-8 BOM and case-insensitive match with accurate lines");
            Check(mainRes.Matches.Count(m => m.RelativePath == "perfile.txt") == FileSearchEngine.MaxMatchesPerFile,
                "FS-01 per-file match cap enforced");
            var longHit = mainRes.Matches.Single(m => m.RelativePath == "longline.log");
            Check(longHit.Snippet.Length <= FileSearchEngine.SnippetMaxChars &&
                longHit.Snippet.Contains("NeedleCase") && !longHit.Snippet.Contains("\t") &&
                !longHit.Snippet.Any(ch => Char.IsSurrogate(ch) && !HasValidSurrogatePartner(longHit.Snippet)),
                "FS-01 snippet length cap, tab folding and surrogate pair safety");
            Check(!mainRes.Matches.Any(m => m.RelativePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                m.RelativePath == "oversize.txt" || m.RelativePath == "pdf.txt" || m.RelativePath == "at9.txt"),
                "FS-03/FS-04 excluded extensions, oversize, binary and depth 9");
            Check(mainRes.Matches.Any(m => m.RelativePath.EndsWith(@"d8\at8.txt", StringComparison.OrdinalIgnoreCase)),
                "FS-04 depth 8 still scanned");
            Check(mainRes.SkippedOversize == 1 && mainRes.SkippedBinary >= 3 &&
                mainRes.Truncated && mainRes.TruncatedReason.Contains("8 层"),
                "FS-03/FS-04 skip counters and depth truncation notice: oversize=" + mainRes.SkippedOversize +
                " binary=" + mainRes.SkippedBinary + " reparse=" + mainRes.SkippedReparse +
                " multi=" + mainRes.SkippedMultiLink + " trunc=" + mainRes.Truncated + " reason=" + mainRes.TruncatedReason);

            // Case-sensitive search
            var sensitiveOp = new FileSearchEngine.SearchOperation(catalog.Roots[0], "NeedleCase", true, CancellationToken.None, () => true);
            var sensitiveRes = await runSearch(sensitiveOp) as FileSearchEngine.SearchResult;
            Check(sensitiveRes != null && sensitiveRes.Matches.Count(m => m.RelativePath == "bom.md") == 1 &&
                sensitiveRes.Matches.Single(m => m.RelativePath == "bom.md").LineNumber == 2,
                "FS-01 case-sensitive search distinguishes case");

            // FS-06 SelectMatch forgery resistance and authorized read preview
            var forgedMatch = new FileSearchEngine.SearchMatch(new FileTools.Location(catalog.Roots[0]),
                mainRes.Matches[0].File, "bom.md", 2, "forged");
            Check(mainRes.SelectMatch(forgedMatch, CancellationToken.None, () => true) == null &&
                mainRes.SelectMatch(sensitiveRes.Matches[0], CancellationToken.None, () => true) == null,
                "FS-06 forged or cross-result SearchMatch rejected");
            var previewOp = mainRes.SelectMatch(mainRes.Matches.First(m => m.RelativePath == "bom.md"),
                CancellationToken.None, () => true);
            Check(previewOp != null, "FS-06 valid match creates read operation");
            var previewRes = await tools.ExecuteAsync(tools.BeginRequest(ToolIntent.ReadTextFile), previewOp.Call());
            Check(previewRes.Status == ToolStatus.Success && previewRes.Text.Contains("第二行命中 NeedleCase"),
                "FS-06 valid match previews through read_text_file");

            // FS-04 resource caps: entries, files, bytes, matches
            var entriesRes = await runSearch(new FileSearchEngine.SearchOperation(catalog.Roots[1], "x", false, CancellationToken.None, () => true)) as FileSearchEngine.SearchResult;
            Check(entriesRes != null && entriesRes.VisitedEntries == FileSearchEngine.MaxEntriesVisited &&
                entriesRes.Truncated && entriesRes.TruncatedReason.Contains("2000"),
                "FS-04 entry traversal cap enforced");
            var filesRes = await runSearch(new FileSearchEngine.SearchOperation(catalog.Roots[2], "x", false, CancellationToken.None, () => true)) as FileSearchEngine.SearchResult;
            Check(filesRes != null && filesRes.ScannedFiles == FileSearchEngine.MaxFilesScanned &&
                filesRes.Truncated && filesRes.TruncatedReason.Contains("200"),
                "FS-04 file scan cap enforced");
            bytes = 0;
            var bytesRes = await runSearch(new FileSearchEngine.SearchOperation(catalog.Roots[3], "NOMATCH", false, CancellationToken.None, () => true)) as FileSearchEngine.SearchResult;
            Check(bytesRes != null && bytesRes.ReadBytes == FileSearchEngine.MaxTotalReadBytes && bytes == FileSearchEngine.MaxTotalReadBytes &&
                bytesRes.Truncated && bytesRes.TruncatedReason.Contains("4 MiB"),
                "FS-04 total read byte cap enforced");
            var matchesRes = await runSearch(new FileSearchEngine.SearchOperation(catalog.Roots[4], "CAP_TOKEN", false, CancellationToken.None, () => true)) as FileSearchEngine.SearchResult;
            Check(matchesRes != null && matchesRes.Matches.Length == FileSearchEngine.MaxMatches &&
                matchesRes.Truncated && matchesRes.TruncatedReason.Contains("100"),
                "FS-04 match count cap enforced");

            // FS-05 mid-walk cancellation
            visited = 0;
            using (cancelAt = new CancellationTokenSource())
            {
                var cancelRes = await runSearch(new FileSearchEngine.SearchOperation(catalog.Roots[1], "x", false, cancelAt.Token, () => true));
                Check(cancelRes.Status == ToolStatus.Failed && cancelAt.IsCancellationRequested && visited == 15,
                    "FS-05 cancellation stops native directory walk immediately");
            }
            cancelAt = null;

            // FS-07 U-012 config revision restore still invalidates TryPublishSearch
            var cfgBytes = File.ReadAllBytes(cfgFile);
            var cfgTime = File.GetLastWriteTimeUtc(cfgFile);
            Thread.Sleep(25);
            File.WriteAllText(cfgFile, "{\"roots\":[]}");
            File.WriteAllBytes(cfgFile, cfgBytes);
            File.SetLastWriteTimeUtc(cfgFile, cfgTime);
            bool published = false;
            Check(!files.TryPublishSearch(mainOp, true, () => published = true) && !published,
                "FS-07 U-012 restoring file-roots.json bytes and LastWriteTimeUtc suppresses search publish");
        }
        finally
        {
            if (Directory.Exists(searchBase)) Directory.Delete(searchBase, true);
        }
    }

    private static bool HasValidSurrogatePartner(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (Char.IsHighSurrogate(text[i]))
            {
                if (i + 1 >= text.Length || !Char.IsLowSurrogate(text[i + 1])) return false;
                i++;
            }
            else if (Char.IsLowSurrogate(text[i])) return false;
        }
        return true;
    }

    private static async Task ModelBoundary(AgentTools tools, FileTools.Operation dir, string adjacent, PersonalityStore store)
    {
        var handler = new Probe();
        var model = new PersonaModel(new HttpClient(handler));
        var settings = store.Data;
        settings.Endpoint = "https://localhost:9999/v1/chat/completions"; settings.Model = "unit-test";
        foreach (var intent in new[] { ToolIntent.ListDir, ToolIntent.ReadTextFile, ToolIntent.SearchTextFiles })
        {
            var request = tools.BeginRequest(intent, true);
            var entry = request.Catalog.Single();
            handler.Name = entry.Name;
            var proposal = await model.ProposeToolAsync(settings, request, CancellationToken.None);
            Check(entry.Access == ToolAccess.ReadOnly && !entry.CanReturnResultToModel &&
                tools.ValidateProposal(request, proposal) == null && !handler.Body.Contains(adjacent) &&
                !handler.Body.Contains("SENTINEL_FILE_CONTENT") && !handler.Body.Contains("secret.txt") && !handler.Body.Contains("OUTSIDE_MARKER") &&
                tools.ValidateProposal(request, new AgentToolCall(entry.Name, new Dictionary<string, object> {
                    { "selection", "file supplied by model" }
                })).Status == ToolStatus.InvalidArguments, "only a fixed intent/empty proposal is sent and accepted");
        }
        var query = tools.BeginRequest(ToolIntent.ListDir);
        Check((await tools.ExecuteAsync(query, dir.Call())).Status == ToolStatus.Success && handler.Calls == 3,
            "listing does not cause a follow-up HTTP request");
        var searchQuery = tools.BeginRequest(ToolIntent.SearchTextFiles);
        var searchOp = new FileSearchEngine.SearchOperation(dir.Location.Root, "SENTINEL_FILE_CONTENT", false, CancellationToken.None, () => true);
        var searchExec = await tools.ExecuteAsync(searchQuery, searchOp.Call()) as FileSearchEngine.SearchResult;
        Check(searchExec != null && searchExec.Status == ToolStatus.Success && searchExec.Matches.Length > 0 && handler.Calls == 3,
            "FS-08 search executes locally with zero follow-up HTTP requests");

        store.MemoryFor(store.Active.Id).AddTurn("user", "SENTINEL_CHAT_AFTER_READ", DateTime.UtcNow);
        await model.ReplyAsync(store, null, false, CancellationToken.None);
        Check(handler.Calls == 4 && handler.Body.Contains("SENTINEL_CHAT_AFTER_READ") &&
            !handler.Body.Contains("SENTINEL_FILE_CONTENT") && !handler.Body.Contains(adjacent), "chat after real file read and search");
        var timedOut = tools.BeginRequest(ToolIntent.ListDir, true);
        handler.Name = FileTools.ReadText;
        var wrongTool = await model.ProposeToolAsync(settings, timedOut, CancellationToken.None);
        Check(tools.ValidateProposal(timedOut, wrongTool).Status == ToolStatus.Denied, "other file tool stays outside the model directory");
        handler.WaitForCancel = true;
        bool cancelled = false;
        using (var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(40)))
        {
            try { await model.ProposeToolAsync(settings, timedOut, timeout.Token); }
            catch (OperationCanceledException) { cancelled = true; }
        }
        Check(cancelled && (await tools.ExecuteAsync(timedOut, dir.Call())).Status == ToolStatus.Denied,
            "a timed-out proposal cannot run a directory request");
    }

    private sealed class Probe : HttpMessageHandler
    {
        public string Name, Body;
        public int Calls;
        public bool WaitForCancel;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            Calls++;
            if (WaitForCancel) await Task.Delay(Timeout.Infinite, cancellation);
            Body = await request.Content.ReadAsStringAsync();
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) {
                Content = new StringContent("{\"choices\":[{\"message\":{\"content\":\"{\\\"name\\\":\\\"" +
                    Name + "\\\",\\\"arguments\\\":{}}\"}}]}")
            };
        }
    }
}
