using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

public sealed class WorkflowStep
{
    public string Tool { get; set; }
    public Dictionary<string, object> Arguments { get; set; }

    public WorkflowStep()
    {
        Tool = "";
        Arguments = new Dictionary<string, object>();
    }

    public WorkflowStep(string tool, Dictionary<string, object> arguments = null)
    {
        Tool = (tool ?? "").Trim();
        Arguments = arguments ?? new Dictionary<string, object>();
    }

    public void Normalize()
    {
        Tool = (Tool ?? "").Trim();
        if (Arguments == null) Arguments = new Dictionary<string, object>();
    }
}

public sealed class AgentWorkflow
{
    public string Id { get; set; }
    public string Name { get; set; }
    public string Description { get; set; }
    public bool BuiltIn { get; set; }
    public List<WorkflowStep> Steps { get; set; }

    public AgentWorkflow()
    {
        Id = Guid.NewGuid().ToString("N").Substring(0, 8);
        Steps = new List<WorkflowStep>();
    }

    public void Normalize()
    {
        if (String.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N").Substring(0, 8);
        Name = PersonalityStore.Limit((Name ?? "").Trim(), 40);
        if (Name.Length == 0) Name = "未命名工作流";
        Description = PersonalityStore.Limit((Description ?? "").Trim(), 160);
        Steps = (Steps ?? new List<WorkflowStep>()).Where(s => s != null && !String.IsNullOrWhiteSpace(s.Tool)).Take(10).ToList();
        foreach (var step in Steps) step.Normalize();
    }

    public override string ToString()
    {
        return (BuiltIn ? "[内置] " : "[自定义] ") + Name + "（" + (Steps == null ? 0 : Steps.Count) + " 步）";
    }
}

internal sealed class WorkflowRunResult
{
    public readonly bool Completed;
    public readonly string Summary;
    public readonly string Reason;
    public readonly string[] StepLines;

    public WorkflowRunResult(bool completed, string summary, string[] stepLines, string reason = "failed")
    {
        Reason = completed ? "completed" : reason;
        Completed = completed;
        Summary = summary ?? "";
        StepLines = stepLines ?? new string[0];
    }
}

internal sealed class AgentWorkflowStore
{
    private const int MaxCustomWorkflows = 30;
    private readonly string path;
    private readonly object gate = new object();
    private readonly JavaScriptSerializer json = new JavaScriptSerializer();
    private List<AgentWorkflow> custom = new List<AgentWorkflow>();

    public AgentWorkflowStore(string directory)
    {
        path = Path.Combine(directory, "agent-workflows.json");
        Load();
    }

    private void Load()
    {
        lock (gate)
        {
            try
            {
                if (File.Exists(path) && new FileInfo(path).Length <= 262144)
                {
                    var loaded = json.Deserialize<List<AgentWorkflow>>(File.ReadAllText(path, Encoding.UTF8));
                    if (loaded != null)
                    {
                        custom = loaded.Where(w => w != null && !w.BuiltIn).Take(MaxCustomWorkflows).ToList();
                        foreach (var w in custom) { w.BuiltIn = false; w.Normalize(); }
                    }
                }
            }
            catch (Exception)
            {
                custom = new List<AgentWorkflow>();
            }
        }
    }

    private bool SaveLocked()
    {
        try
        {
            string stage = path + ".pending";
            File.WriteAllText(stage, json.Serialize(custom), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(stage, path, null);
            else File.Move(stage, path);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public static AgentWorkflow[] BuiltIns()
    {
        return new[] {
            new AgentWorkflow
            {
                Id = "builtin-code",
                Name = "编程准备 · VS Code",
                Description = "检查内存与磁盘，列出 Code 进程，切换到已打开的 Visual Studio Code 窗口。",
                BuiltIn = true,
                Steps = new List<WorkflowStep> {
                    new WorkflowStep("system_resources"),
                    new WorkflowStep("list_processes", new Dictionary<string, object> { { "query", "Code" }, { "limit", 5 } }),
                    new WorkflowStep("focus_window", new Dictionary<string, object> { { "query", "Visual Studio Code" } })
                }
            },
            new AgentWorkflow
            {
                Id = "builtin-health",
                Name = "电脑体检快照",
                Description = "一键读取电量、内存、磁盘空间与内存占用前 8 的进程（纯只读）。",
                BuiltIn = true,
                Steps = new List<WorkflowStep> {
                    new WorkflowStep("system_status"),
                    new WorkflowStep("system_resources"),
                    new WorkflowStep("list_processes", new Dictionary<string, object> { { "limit", 8 } })
                }
            },
            new AgentWorkflow
            {
                Id = "builtin-desktop-preview",
                Name = "桌面整理预览",
                Description = "列出桌面文件并预览按类型归类方案（不实际移动文件）。",
                BuiltIn = true,
                Steps = new List<WorkflowStep> {
                    new WorkflowStep("list_desktop_files", new Dictionary<string, object> { { "area", "desktop" } }),
                    new WorkflowStep("organize_files", new Dictionary<string, object> { { "area", "desktop" }, { "dryRun", true } })
                }
            },
            new AgentWorkflow
            {
                Id = "builtin-capture-pin",
                Name = "当前画面存档",
                Description = "记录当前桌面窗口并高清截屏保存到 桌面\\霜铃截图。",
                BuiltIn = true,
                Steps = new List<WorkflowStep> {
                    new WorkflowStep("observe_desktop", new Dictionary<string, object> { { "screenshot", false } }),
                    new WorkflowStep("save_screenshot", new Dictionary<string, object> { { "area", "desktop" } })
                }
            }
        };
    }

    public AgentWorkflow[] List()
    {
        lock (gate)
        {
            return BuiltIns().Concat(custom).ToArray();
        }
    }

    public AgentWorkflow FindByNameOrId(string query)
    {
        if (String.IsNullOrWhiteSpace(query)) return null;
        string needle = query.Trim();
        var all = List();
        return all.FirstOrDefault(w => String.Equals(w.Id, needle, StringComparison.OrdinalIgnoreCase) ||
            String.Equals(w.Name, needle, StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(w => w.Name.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0);
    }

    public AgentWorkflow SaveCustom(string name, string description, List<WorkflowStep> steps)
    {
        if (steps == null || steps.Count == 0)
            throw new ArgumentException("工作流至少需要 1 个步骤。");
        lock (gate)
        {
            if (custom.Count >= MaxCustomWorkflows)
                throw new InvalidOperationException("最多保存 " + MaxCustomWorkflows + " 条自定义工作流。");
            var wf = new AgentWorkflow
            {
                Name = name,
                Description = description,
                BuiltIn = false,
                Steps = steps
            };
            wf.Normalize();
            if (wf.Steps.Count == 0) throw new ArgumentException("工作流步骤无效。");
            custom.Add(wf);
            if (!SaveLocked())
            {
                custom.Remove(wf);
                throw new InvalidOperationException("工作流保存失败，请检查目录写入权限和磁盘空间。");
            }
            return wf;
        }
    }

    public bool RemoveCustom(string id)
    {
        lock (gate)
        {
            int index = custom.FindIndex(w => w.Id == id && !w.BuiltIn);
            if (index < 0) return false;
            var item = custom[index];
            custom.RemoveAt(index);
            if (SaveLocked()) return true;
            custom.Insert(index, item);
            return false;
        }
    }

    public string FormatSummary()
    {
        var items = List();
        var sb = new StringBuilder();
        sb.Append("可用个人工作流（共 ").Append(items.Length).AppendLine(" 条）：");
        foreach (var w in items)
        {
            sb.Append("  - ").Append(w.ToString());
            if (!String.IsNullOrEmpty(w.Description))
                sb.Append("：").Append(w.Description);
            sb.AppendLine();
        }
        return sb.ToString().Trim();
    }

    public static async Task<WorkflowRunResult> RunAsync(AgentWorkflow workflow, DesktopActions actions,
        bool autoApproveStandard,
        Func<int, ActionRiskLevel, string, string, Task<bool>> confirmAsync,
        Action<string> onStepLine,
        CancellationToken cancel, TaskRun run = null)
    {
        if (workflow == null || workflow.Steps == null || workflow.Steps.Count == 0)
            return new WorkflowRunResult(false, "工作流为空，无法执行。", new string[0]);

        var lines = new List<string>();
        var serializer = new JavaScriptSerializer();
        int index = 0;

        foreach (var step in workflow.Steps)
        {
            cancel.ThrowIfCancellationRequested();
            index++;
            if (String.Equals(step.Tool, "run_workflow", StringComparison.OrdinalIgnoreCase))
            {
                string blockLine = "[步骤 " + index + "] 已拦截递归调用 run_workflow。";
                lines.Add(blockLine);
                if (onStepLine != null) onStepLine(blockLine);
                return new WorkflowRunResult(false, String.Join("\n", lines), lines.ToArray());
            }

            ActionRiskLevel risk = DesktopActions.ClassifyRisk(step.Tool, step.Arguments);
            bool needsConfirm = risk == ActionRiskLevel.HighRisk || (risk == ActionRiskLevel.Standard && !autoApproveStandard);
            string argsText = "{}";
            try { argsText = serializer.Serialize(step.Arguments ?? new Dictionary<string, object>()); }
            catch (Exception) { argsText = "{...}"; }

            if (needsConfirm)
            {
                if (run != null) run.Phase = RunPhase.WaitingApproval;
                bool ok = confirmAsync != null && await confirmAsync(index, risk, step.Tool, argsText).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
                if (!ok)
                {
                    string denyLine = "[步骤 " + index + "] " + step.Tool + " → 用户未确认，工作流已中止。";
                    lines.Add(denyLine);
                    if (onStepLine != null) onStepLine(denyLine);
                    return new WorkflowRunResult(false, String.Join("\n", lines), lines.ToArray(), "user_denied");
                }
            }

            cancel.ThrowIfCancellationRequested();
            if (run != null)
            {
                run.Phase = RunPhase.Submitted;
                if (run.Source == RunSource.Workflow) run.Step = index;
            }
            var outcome = await actions.ExecuteAsync(step.Tool, step.Arguments, false, cancel).ConfigureAwait(false);
            if (run != null)
            {
                run.Phase = RunPhase.Verifying;
                run.Wrote |= outcome.Success && risk != ActionRiskLevel.ReadOnly;
                if (run.Source == RunSource.Workflow) run.Checkpoint = index;
            }
            string line = "[步骤 " + index + "] " + step.Tool + " → " + AgentRunLog.Status(outcome.Reason) + "\n" + outcome.Summary;
            lines.Add(line);
            if (onStepLine != null) onStepLine(line);
            if (!outcome.Success)
                return new WorkflowRunResult(false, String.Join("\n\n", lines), lines.ToArray(), outcome.Reason);
        }

        return new WorkflowRunResult(true, String.Join("\n\n", lines), lines.ToArray());
    }
}
