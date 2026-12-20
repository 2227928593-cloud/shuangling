using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal static class LaunchPresetTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static async Task Run(string directory)
    {
        const string url = "https://example.test/Case?q=a%20b&n=2#Top";
        const string otherUrl = "https://other.example.test/";
        var config = Path.Combine(directory, "launch-presets.json");
        var app = Path.Combine(directory, "launch fixture.exe");
        File.WriteAllText(app, "fixture for the recording launcher");
        var json = new JavaScriptSerializer();
        Action<object[], object[]> write = (urls, apps) => File.WriteAllText(config, json.Serialize(new { urls, apps }));
        var goodUrl = new { id = "web", name = "同名", url };
        var other = new { id = "other", name = "同名", url = otherUrl };
        var goodApp = new { id = "app", name = "启动测试", path = app };
        var calls = new List<ProcessStartInfo>();
        bool fail = false, changeDriveInDispatch = false, mapped = false, linkedExe = false;
        var presets = new LaunchPresets(directory, action => {
            if (changeDriveInDispatch) mapped = true;
            return Task.FromResult(action());
        }, info => {
            calls.Add(info);
            if (fail) throw new Win32Exception(1155);
        }, root => mapped ? DriveType.Network : new DriveInfo(root).DriveType,
            file => File.GetAttributes(file) | (linkedExe && file == app ? FileAttributes.ReparsePoint : 0));

        Check((await presets.LoadAsync()).Notices.Single().Contains("launch-presets.json"), "missing local config prompts setup");
        File.WriteAllText(config, "{");
        Check((await presets.LoadAsync()).Entries.Length == 0, "broken JSON fails closed");
        File.WriteAllText(config, "{\"urls\":[],\"urls\":[],\"apps\":[]}");
        Check((await presets.LoadAsync()).Notices.Single().Contains("格式"), "duplicate top-level field is invalid");

        write(new object[] {
            goodUrl, other, new { id = "Dupe", name = "重复", url },
            new { id = "http", name = "非法", url = "http://example.test/" },
            new { id = "user", name = "非法", url = "https://@example.test/" },
            new { id = "slash", name = "非法", url = "https://example.test\\evil" },
            new { id = "extra", name = "非法", url, arguments = "-x" }
        }, new object[] {
            goodApp, new { id = "dupe", name = "重复", path = app },
            new { id = "relative", name = "非法", path = @"bin\app.exe" },
            new { id = "unc", name = "非法", path = @"\\host\share\app.exe" },
            new { id = "command", name = "非法", path = "\"" + app + "\" -x" },
            new { id = "missing", name = "非法", path = app + ".exe" },
            new { id = "device", name = "非法", path = Path.Combine(directory, "NUL.exe") },
            new { id = "args", name = "非法", path = app, args = "-x" }
        });
        var catalog = await presets.LoadAsync();
        Check(catalog.Entries.Select(entry => entry.Id).SequenceEqual(new[] { "web", "other", "app" }) &&
            catalog.Notices.Length == 12 && catalog.Notices.Count(w => w.Contains("ID 重复")) == 2,
            "only validated presets remain; same names allowed and duplicate IDs from both kinds rejected");

        mapped = true;
        var mappedCatalog = await presets.LoadAsync();
        Check(!mappedCatalog.Entries.Any(entry => entry.Tool == LaunchPresets.OpenApp) &&
            mappedCatalog.Notices.Any(w => w.Contains("本地固定卷")) && calls.Count == 0,
            "an existing executable on a drive reported as Network is rejected at preview");
        mapped = false;
        linkedExe = true;
        var linkCatalog = await presets.LoadAsync();
        Check(!linkCatalog.Entries.Any(entry => entry.Tool == LaunchPresets.OpenApp) &&
            linkCatalog.Notices.Any(w => w.Contains("重解析点")) && calls.Count == 0,
            "a reparse point at the executable itself cannot enter preview");
        linkedExe = false;
        var audit = new AgentAudit(directory);
        var tools = new AgentTools(() => "persona", () => 0, audit);
        presets.Register(tools);
        var web = catalog.Entries[0].Preview(catalog.Version);
        var application = catalog.Entries[2].Preview(catalog.Version);
        var webRequest = tools.BeginRequest(ToolIntent.OpenUrl, true);
        var handler = new Probe();
        var model = new PersonaModel(new HttpClient(handler));
        var settings = new PersonalityData { Endpoint = "https://localhost:9999/v1/chat/completions", Model = "unit-test" };
        var proposal = await model.ProposeToolAsync(settings, webRequest, CancellationToken.None);
        var metadata = webRequest.Catalog.Single();
        Check(metadata.Name == LaunchPresets.OpenUrl && metadata.Access == ToolAccess.Write && !metadata.CanReturnResultToModel &&
            webRequest.IntentText == LaunchPresets.UrlIntent && tools.ValidateProposal(webRequest, proposal) == null &&
            !handler.Body.Contains("example.test") && !handler.Body.Contains("同名") &&
            !handler.Body.Contains(LaunchPresets.OpenApp), "single safe URL proposal without target values");
        Check((await tools.ExecuteAsync(webRequest, web)).Status == ToolStatus.Denied && calls.Count == 0,
            "model proposal cannot authorize a launch");

        var oldChoice = new ToolApproval(webRequest.RequestId);
        oldChoice.Update(web);
        var oldGrant = oldChoice.Confirm();
        oldChoice.Update(catalog.Entries[1].Preview(catalog.Version));
        Check((await tools.ExecuteAsync(webRequest, web, oldGrant)).Status == ToolStatus.Denied, "changing selection revokes original approval");
        var grant = Approve(webRequest, web);
        Check((await tools.ExecuteAsync(webRequest, web, grant)).Status == ToolStatus.Success &&
            (await tools.ExecuteAsync(webRequest, web, grant)).Status == ToolStatus.Denied && handler.Calls == 1 && calls.Count == 1 &&
            calls[0].UseShellExecute && calls[0].FileName == url && calls[0].Arguments == "", "exact approved URL and one launch, including shell acceptance without a process handle");
        var swappedHost = catalog.Entries[0].Preview(catalog.Version);
        swappedHost.Arguments["host"] = "other.example.test";
        Check((await Run(tools, ToolIntent.OpenUrl, swappedHost)).Status == ToolStatus.Denied &&
            calls.Count == 1, "a different approved host cannot be matched by suffix");
        Check(tools.ValidateProposal(webRequest, web).Status == ToolStatus.InvalidArguments &&
            tools.ValidateProposal(webRequest, new AgentToolCall(LaunchPresets.OpenApp, new Dictionary<string, object>())).Status == ToolStatus.Denied,
            "reject model target arguments and cross-tool proposals");

        var appRequest = tools.BeginRequest(ToolIntent.OpenApp, true);
        handler.Name = LaunchPresets.OpenApp;
        proposal = await model.ProposeToolAsync(settings, appRequest, CancellationToken.None);
        Check(appRequest.Catalog.Count == 1 && appRequest.IntentText == LaunchPresets.AppIntent &&
            tools.ValidateProposal(appRequest, proposal) == null && !handler.Body.Contains("launch fixture") &&
            !handler.Body.Contains(LaunchPresets.OpenUrl), "app proposal contains no executable path");
        Check((await tools.ExecuteAsync(appRequest, application, Approve(appRequest, application))).Status == ToolStatus.Success &&
            handler.Calls == 2 && calls.Count == 2 && calls[1].FileName == app && !calls[1].UseShellExecute &&
            calls[1].Arguments == "", "exact no-argument application invocation");

        File.WriteAllText(app, "different synthetic executable");
        Check((await Run(tools, ToolIntent.OpenApp, application)).Text.Contains("重新预览") && calls.Count == 2,
            "same path executable change must invalidate prior approval");
        catalog = await presets.LoadAsync();
        application = catalog.Entries[2].Preview(catalog.Version);
        var stale = tools.BeginRequest(ToolIntent.OpenApp);
        var staleGrant = Approve(stale, application);
        File.AppendAllText(config, " ");
        Check((await tools.ExecuteAsync(stale, application, staleGrant)).Text.Contains("重新预览") && calls.Count == 2,
            "unrelated configuration edit invalidates approval");
        write(new object[] { goodUrl }, new object[0]);
        Check((await Run(tools, ToolIntent.OpenApp, application)).Text.Contains("重新预览") && calls.Count == 2,
            "deleted preset never falls back to another item");

        write(new object[] { goodUrl }, new object[] { goodApp });
        catalog = await presets.LoadAsync();
        web = catalog.Entries[0].Preview(catalog.Version);
        application = catalog.Entries[1].Preview(catalog.Version);
        using (File.Open(config, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Check((await Run(tools, ToolIntent.OpenApp, application)).Text.Contains("重新预览") && calls.Count == 2,
                "configuration sharing conflict refuses the approved launch");
        var disabled = tools.BeginRequest(ToolIntent.OpenApp);
        tools.SetEnabled(LaunchPresets.OpenApp, false);
        tools.SetEnabled(LaunchPresets.OpenApp, true);
        Check((await tools.ExecuteAsync(disabled, application, Approve(disabled, application))).Status == ToolStatus.Denied &&
            calls.Count == 2, "old enable version is refused");

        changeDriveInDispatch = true;
        Check((await Run(tools, ToolIntent.OpenApp, application)).Text.Contains("重新预览") && calls.Count == 2,
            "the dispatcher repeats the full volume check after config reread");
        changeDriveInDispatch = mapped = false;
        fail = true;
        var failed = await Run(tools, ToolIntent.OpenUrl, web);
        Check(failed.Status == ToolStatus.Failed && calls.Count == 3 && calls[2].FileName == url,
            "association failure reports failure without fallback");
        var appFailed = await Run(tools, ToolIntent.OpenApp, application);
        Check(appFailed.Status == ToolStatus.Failed && calls.Count == 4 && calls[3].FileName == app,
            "app launch failure reports failure without fallback");
        File.Delete(app);
        Check((await Run(tools, ToolIntent.OpenApp, application)).Text.Contains("重新预览") && calls.Count == 4,
            "missing executable never reaches launcher");

        // U-012: restoring identical config bytes and LastWriteTimeUtc must keep prior approvals invalid (ChangeTime)
        File.WriteAllText(app, "fixture for U-012 restore");
        write(new object[] { goodUrl }, new object[] { goodApp });
        var u12ConfigBytes = File.ReadAllBytes(config);
        var u12ConfigTime = File.GetLastWriteTimeUtc(config);
        catalog = await presets.LoadAsync();
        var u12UrlPreview = catalog.Entries[0].Preview(catalog.Version);
        var u12AppPreview = catalog.Entries[1].Preview(catalog.Version);
        var u12UrlReq = tools.BeginRequest(ToolIntent.OpenUrl);
        var u12AppReq = tools.BeginRequest(ToolIntent.OpenApp);
        var u12UrlGrant = Approve(u12UrlReq, u12UrlPreview);
        var u12AppGrant = Approve(u12AppReq, u12AppPreview);
        // Cross Windows' 15.625ms coarse system clock tick so NTFS ChangeTime advances reliably on Windows Server.
        Thread.Sleep(25);
        File.WriteAllText(config, "{}");
        File.WriteAllBytes(config, u12ConfigBytes);
        File.SetLastWriteTimeUtc(config, u12ConfigTime);
        Check((await tools.ExecuteAsync(u12UrlReq, u12UrlPreview, u12UrlGrant)).Text.Contains("重新预览") &&
            (await tools.ExecuteAsync(u12AppReq, u12AppPreview, u12AppGrant)).Text.Contains("重新预览") && calls.Count == 4,
            "U-012: restoring config bytes and LastWriteTimeUtc still invalidates prior URL and app approvals");

        // U-012: replacing regular executable at same path and restoring LastWriteTimeUtc invalidates prior app approval
        var u12ExeBytes = File.ReadAllBytes(app);
        var u12ExeTime = File.GetLastWriteTimeUtc(app);
        catalog = await presets.LoadAsync();
        var u12ExePreview = catalog.Entries[1].Preview(catalog.Version);
        var u12ExeReq = tools.BeginRequest(ToolIntent.OpenApp);
        var u12ExeGrant = Approve(u12ExeReq, u12ExePreview);
        Thread.Sleep(25);
        File.WriteAllText(app, new string('X', u12ExeBytes.Length));
        File.SetLastWriteTimeUtc(app, u12ExeTime);
        Check((await tools.ExecuteAsync(u12ExeReq, u12ExePreview, u12ExeGrant)).Text.Contains("重新预览") && calls.Count == 4,
            "U-012: replacing regular exe at same path with restored LastWriteTimeUtc invalidates approval");

        await audit.DrainAsync();
        var entries = File.ReadAllLines(Path.Combine(directory, "agent-audit.log"))
            .Select(line => json.Deserialize<Dictionary<string, string>>(line)).ToArray();
        Check(entries.All(entry => entry.Count == 6 && new[] { "time", "tool", "access", "decision", "result", "requestId" }.All(entry.ContainsKey)) &&
            entries.Count(entry => entry["decision"] == "approved_confirmation" && entry["result"] == "success") == 2 &&
            entries.Count(entry => entry["decision"] == "approved_confirmation" && entry["result"] == "failed") == 2,
            "audit captures only six fields and actual outcomes");
        Console.WriteLine("PASS: launch preset parser, model boundary, drive checks, approval versions and exact one-shot process invocation");
    }

    private static ToolApproval.Grant Approve(AgentTools.Request request, AgentToolCall call)
    {
        var approval = new ToolApproval(request.RequestId);
        approval.Update(call);
        return approval.Confirm();
    }

    private static Task<ToolResult> Run(AgentTools tools, ToolIntent intent, AgentToolCall preview)
    {
        var request = tools.BeginRequest(intent);
        return tools.ExecuteAsync(request, preview, Approve(request, preview));
    }

    private sealed class Probe : HttpMessageHandler
    {
        public string Name = LaunchPresets.OpenUrl, Body;
        public int Calls;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Calls++;
            Body = await request.Content.ReadAsStringAsync();
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) {
                Content = new StringContent("{\"choices\":[{\"message\":{\"content\":\"{\\\"name\\\":\\\"" +
                    Name + "\\\",\\\"arguments\\\":{}}\"}}]}")
            };
        }
    }
}
