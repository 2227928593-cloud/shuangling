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
        Console.WriteLine("PASS: file roots, native metadata, containment and selection IDs, 500 item cancellation, UTF-8/security and byte caps");
    }

    private static async Task ModelBoundary(AgentTools tools, FileTools.Operation dir, string adjacent, PersonalityStore store)
    {
        var handler = new Probe();
        var model = new PersonaModel(new HttpClient(handler));
        var settings = store.Data;
        settings.Endpoint = "https://localhost:9999/v1/chat/completions"; settings.Model = "unit-test";
        foreach (var intent in new[] { ToolIntent.ListDir, ToolIntent.ReadTextFile })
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
        Check((await tools.ExecuteAsync(query, dir.Call())).Status == ToolStatus.Success && handler.Calls == 2,
            "listing does not cause a follow-up HTTP request");

        store.MemoryFor(store.Active.Id).AddTurn("user", "SENTINEL_CHAT_AFTER_READ", DateTime.UtcNow);
        await model.ReplyAsync(store, null, false, CancellationToken.None);
        Check(handler.Calls == 3 && handler.Body.Contains("SENTINEL_CHAT_AFTER_READ") &&
            !handler.Body.Contains("SENTINEL_FILE_CONTENT") && !handler.Body.Contains(adjacent), "chat after real file read");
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
