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
        string image = includeShot && ctx.Snapshot != null ? ctx.Snapshot.ScreenshotJpegBase64 : null;
        return PythonPlanner.RunAsync(ctx,
            (prompt, tools, token) => OutboundPolicy.PythonCompletion(client, store, version, prompt, image, tools, token), cancel, native: native, notes: notes);
    }
}

internal static partial class OutboundPolicy
{
    internal static Task<string> PythonCompletion(HttpClient client, PersonalityStore store, long version,
        string prompt, string image, object[] tools, CancellationToken cancel)
    {
        var settings = store.Data;
        var profile = store.Active;
        if (profile == null || profile.Id != settings.Active || version != Version) throw Reject(OutboundUse.AgentLoop);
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
            () => !attach || settings.DesktopScreenshot, tools);
    }
}

internal static class PythonPlanner
{
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

    // One process per step. Only two JSON lines cross in each direction.
    internal static Task<AgentStepPlan> RunAsync(AgentPlanContext ctx,
        Func<string, object[], CancellationToken, Task<string>> complete, CancellationToken cancel, int timeoutMs = 55000,
        bool native = false, string[] notes = null)
    {
        return Task.Run(async () => {
            string root = Path.GetDirectoryName(Path.GetDirectoryName(typeof(PythonPlanner).Assembly.Location));
            string python = Path.Combine(root, @".venv\Scripts\python.exe");
            string script = Path.Combine(root, @"python\planner.py");
            if (!File.Exists(python) || !File.Exists(script))
                throw new PythonPlannerException("找不到 Python 环境或规划脚本。请在实验目录创建 .venv，并从 dist 启动。");
            var start = new ProcessStartInfo(python, "-I -X utf8 \"" + script + "\"") {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root,
                RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = Utf8
            };
            start.EnvironmentVariables.Clear();
            start.EnvironmentVariables["SystemRoot"] = Environment.GetEnvironmentVariable("SystemRoot");
            using (var process = new Process { StartInfo = start })
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                deadline.CancelAfter(timeoutMs);
                var token = deadline.Token;
                try
                {
                    token.ThrowIfCancellationRequested();
                    process.Start();
                    using (token.Register(() => Stop(process)))
                    {
                        var json = new JavaScriptSerializer();
                        var context = new {
                            goal = PersonalityStore.Limit(ctx.Goal, 400), step = ctx.StepIndex, limit = ctx.MaxSteps,
                            history = PersonalityStore.Limit(ctx.HistoryText ?? "", 2400),
                            desktop = ctx.Snapshot == null ? "" : PersonalityStore.Limit(ctx.Snapshot.ToModelContextText(), 3200),
                            native, notes = notes ?? new string[0], catalog = ctx.ToolCatalogText,
                            tools = DesktopActions.Catalog.Select(t => t.Name).ToArray(),
                            specs = DesktopActions.Catalog.Select(t => new { name = t.Name, description = t.Description, example = t.ParametersHint }).ToArray()
                        };
                        Write(process, json.Serialize(context));
                        var request = json.Deserialize<System.Collections.Generic.Dictionary<string, object>>(Read(process));
                        object prompt;
                        if (request == null || !request.TryGetValue("prompt", out prompt) || String.IsNullOrWhiteSpace(prompt as string))
                            throw new FormatException();
                        token.ThrowIfCancellationRequested();
                        object[] tools = native ? json.ConvertToType<object[]>(request["functions"]) : null;
                        if (native && (tools == null || tools.Length != DesktopActions.Catalog.Length + 2)) throw new FormatException();
                        string answer = await complete((string)prompt, tools, token).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        if (String.IsNullOrWhiteSpace(answer) || answer.Length > 20000) throw new FormatException();
                        Write(process, json.Serialize(new { answer }));
                        process.StandardInput.Close();
                        string response = Read(process);
                        if (process.StandardOutput.Read() != -1) throw new FormatException();
                        process.WaitForExit();
                        token.ThrowIfCancellationRequested();
                        if (process.ExitCode != 0) throw new IOException();
                        var plan = PersonaModel.Parse<AgentStepPlan>(response);
                        plan.Normalize();
                        if (plan.Done ? plan.Tool.Length != 0 || plan.Reply.Length == 0 : DesktopActions.FindSpec(plan.Tool) == null)
                            throw new FormatException();
                        return plan;
                    }
                }
                catch (OutboundDenied) { throw; }
                catch (Exception error)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (token.IsCancellationRequested || error is OperationCanceledException)
                        throw new PythonPlannerException("Python 规划或模型响应超时，已停止。");
                    if (error is FormatException || error is ArgumentException)
                        throw new PythonPlannerException("模型或 Python 返回的计划无效，未执行该步。");
                    throw new PythonPlannerException("Python 进程或模型请求失败，请检查实验环境和模型配置。");
                }
                finally { Stop(process); }
            }
        }, cancel);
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
        try { if (!process.HasExited) process.Kill(); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
