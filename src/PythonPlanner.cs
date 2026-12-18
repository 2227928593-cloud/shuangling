using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class PythonPlannerException : Exception
{
    public PythonPlannerException(string message) : base(message) { }
}

internal sealed partial class PersonaModel
{
    internal Task<AgentStepPlan> PlanWithPythonAsync(PersonalityStore store, AgentPlanContext ctx,
        bool includeShot, CancellationToken cancel, bool native = false, string[] notes = null)
    {
        long version = OutboundPolicy.Version;
        bool hasNotes = notes != null && notes.Length > 0;
        if (hasNotes && !store.AllowPythonNotes) throw OutboundPolicy.Reject(OutboundUse.AgentLoop);
        string image = includeShot && ctx.Snapshot != null ? ctx.Snapshot.ScreenshotJpegBase64 : null;
        return PythonPlanner.RunAsync(ctx,
            (prompt, tools, token) => OutboundPolicy.PythonCompletion(client, store, version, prompt, image, tools, token, n => ctx.Tokens = n, hasNotes), cancel, native: native, notes: notes);
    }
}

internal static partial class OutboundPolicy
{
    internal static Task<string> PythonCompletion(HttpClient client, PersonalityStore store, long version,
        string prompt, string image, object[] tools, CancellationToken cancel, Action<int> usage, bool usedNotes = false)
    {
        var settings = store.Data;
        var profile = store.Active;
        if (profile == null || profile.Id != settings.Active || version != Version || (usedNotes && !store.AllowPythonNotes))
            throw Reject(OutboundUse.AgentLoop);
        bool attach = settings.DesktopScreenshot && !String.IsNullOrEmpty(image);
        object content = prompt;
        if (attach)
            content = new object[] {
                new { type = "text", text = prompt },
                new { type = "image_url", image_url = new { url = "data:image/jpeg;base64," + image, detail = "auto" } }
            };
        var messages = new object[] {
            new { role = "system", content = (tools == null ? AgentLoopProtocol : "只调用一个工具，确认达成目标才调用 finish_task，无法继续请调用 stop_task。") + "\n" + Character(profile) },
            new { role = "user", content = content }
        };
        return CompleteRawAsync(client, settings, OutboundUse.AgentLoop, version, messages, cancel,
            () => (!attach || settings.DesktopScreenshot) && (!usedNotes || store.AllowPythonNotes), tools, usage);
    }
}

internal static class PythonPlanner
{
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

    private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
    private static Process worker;
    internal static int Starts;

    internal static void Shutdown()
    {
        var old = Interlocked.Exchange(ref worker, null);
        if (old == null) return;
        try
        {
            old.StandardInput.Close();
            if (!old.WaitForExit(500)) Stop(old);
        }
        catch (InvalidOperationException) { }
        catch (IOException) { Stop(old); }
        finally { old.Dispose(); }
    }

    private static Process Worker()
    {
        if (worker != null && !worker.HasExited) return worker;
        Shutdown();
        string directory = Path.GetDirectoryName(typeof(PythonPlanner).Assembly.Location);
        string root = Path.GetDirectoryName(directory);
        string python = Path.Combine(root, @".venv\Scripts\python.exe");
        string script = Path.Combine(root, @"python\planner.py");
        if (!File.Exists(python) || !File.Exists(script))
            throw new PythonPlannerException("请检查实验目录的 .venv 和 python 目录。");
        var start = new ProcessStartInfo(python, "-I -X utf8 \"" + script + "\"") {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root,
            RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = Utf8
        };
        start.EnvironmentVariables.Clear();
        start.EnvironmentVariables["SHUANGLING_JOURNAL"] = Path.Combine(directory, "agent-tasks.sqlite3");
        start.EnvironmentVariables["SystemRoot"] = Environment.GetEnvironmentVariable("SystemRoot");
        worker = Process.Start(start);
        Starts++;
        return worker;
    }

    internal static Task<T> Exchange<T>(object input, Func<string, object[], CancellationToken, Task<string>> complete,
        bool native, CancellationToken cancel, int timeoutMs = 55000)
    {
        return Task.Run(async () => {
            await Gate.WaitAsync(cancel).ConfigureAwait(false);
            try
            {
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                {
                    deadline.CancelAfter(timeoutMs);
                    var token = deadline.Token;
                    try
                    {
                        var process = Worker();
                        using (token.Register(() => Stop(process)))
                        {
                            var json = new JavaScriptSerializer();
                            Write(process, json.Serialize(new { protocol = 2, payload = input }));
                            if (complete != null)
                            {
                                var request = json.Deserialize<System.Collections.Generic.Dictionary<string, object>>(Read(process));
                                object prompt;
                                if (request == null || !request.TryGetValue("prompt", out prompt) || String.IsNullOrWhiteSpace(prompt as string))
                                    throw new FormatException();
                                var tools = native ? json.ConvertToType<object[]>(request["functions"]) : null;
                                if (native && (tools == null || tools.Length != DesktopActions.Catalog.Length + 2)) throw new FormatException();
                                token.ThrowIfCancellationRequested();
                                string answer = await complete((string)prompt, tools, token).ConfigureAwait(false);
                                token.ThrowIfCancellationRequested();
                                if (String.IsNullOrWhiteSpace(answer) || answer.Length > 20000) throw new FormatException();
                                Write(process, json.Serialize(new { answer }));
                            }
                            string response = Read(process);
                            token.ThrowIfCancellationRequested();
                            if (response.Contains("\"worker_failure\"") && response.StartsWith("{\"error\":", StringComparison.Ordinal))
                                throw new IOException();
                            if (response.StartsWith("{\"error\":", StringComparison.Ordinal)) throw new FormatException();
                            return json.Deserialize<T>(response);
                        }
                    }
                    catch (Exception error)
                    {
                        Shutdown();
                        cancel.ThrowIfCancellationRequested();
                        if (error is OutboundDenied || error is PythonPlannerException) throw;
                        if (token.IsCancellationRequested || error is OperationCanceledException)
                            throw new PythonPlannerException("Python 规划或模型响应超时，已停止。");
                        if (error is FormatException || error is ArgumentException)
                            throw new PythonPlannerException("模型或 Python 返回的计划无效，未执行该步。");
                        throw new PythonPlannerException("Python 进程、任务记录或模型请求失败，已停止。");
                    }
                }
            }
            finally { Gate.Release(); }
        }, cancel);
    }

    internal static async Task<AgentStepPlan> RunAsync(AgentPlanContext ctx,
        Func<string, object[], CancellationToken, Task<string>> complete, CancellationToken cancel, int timeoutMs = 55000,
        bool native = false, string[] notes = null)
    {
        var input = new {
            goal = PersonalityStore.Limit(ctx.Goal, 400), step = ctx.StepIndex, limit = ctx.MaxSteps,
            history = AgentLoopRunner.Compact(ctx.HistoryText),
            desktop = ctx.Snapshot == null ? "" : PersonalityStore.Limit(ctx.Snapshot.ToModelContextText(), 3200),
            native, notes = notes ?? new string[0], catalog = ctx.ToolCatalogText,
            tools = DesktopActions.Catalog.Select(t => t.Name).ToArray(),
            specs = DesktopActions.Catalog.Select(t => new { name = t.Name, description = t.Description, example = t.ParametersHint, required = t.Required }).ToArray()
        };
        var plan = await Exchange<AgentStepPlan>(input, complete, native, cancel, timeoutMs).ConfigureAwait(false);
        if (plan == null) throw new PythonPlannerException("规划无效。");
        plan.Normalize();
        if (plan.Done ? plan.Tool.Length != 0 || plan.Reply.Length == 0 : DesktopActions.FindSpec(plan.Tool) == null)
            throw new PythonPlannerException("工具或完成回执无效。");
        return plan;
    }

    private static void Write(Process process, string line)
    {
        byte[] bytes = Utf8.GetBytes(line + "\n");
        process.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
        process.StandardInput.BaseStream.Flush();
    }

    private static string Read(Process process)
    {
        var line = new StringBuilder();
        while (line.Length < 262144)
        {
            int value = process.StandardOutput.Read();
            if (value < 0) throw new EndOfStreamException();
            if (value == '\n') return line.ToString();
            line.Append((char)value);
        }
        throw new FormatException();
    }

    private static void Stop(Process process)
    {
        try
        {
            if (process.HasExited) return;
            try { process.StandardInput.Close(); } catch (IOException) { }
            if (!process.WaitForExit(150)) process.Kill();
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
}

internal sealed class SavedTask
{
    public string id { get; set; }
    public string profile { get; set; }
    public string goal { get; set; }
    public string phase { get; set; }
    public string hint { get; set; }
    public int next { get; set; }
    public int revision { get; set; }
    public bool wrote { get; set; }
    public bool resumed { get; set; }
    public SavedReceipt[] steps { get; set; }
    public override string ToString() { return "第 " + next + " 步 · " + goal; }
}

internal sealed class SavedReceipt
{
    public string tool { get; set; }
    public string result { get; set; }
}

internal sealed class AgentSession
{
    internal volatile bool Pause;
    internal SavedTask State;
    internal readonly string Prior;
    internal AgentSession(string profile, string goal, SavedTask saved = null)
    {
        State = saved ?? new SavedTask { id = Guid.NewGuid().ToString("N"), profile = profile, goal = goal };
        Prior = saved == null ? "" : "已确认恢复。以下是本机已有回执，不要重复提交：" +
            String.Join("，", saved.steps.Select(s => s.tool + " " + s.result)) + "\n";
    }

    internal async Task Update(string action, string tool = "", bool readOnly = true,
        string reason = "", bool verified = false, long ms = 0, int? tokens = null, string[][] required = null)
    {
        State = await PythonPlanner.Exchange<SavedTask>(new {
            op = "journal", @event = action, State.id, State.profile, State.goal, State.revision,
            tool, readOnly, reason, verified, ms, tokens, required
        }, null, false, CancellationToken.None, 12000).ConfigureAwait(false);
    }
}
