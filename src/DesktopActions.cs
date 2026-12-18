using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Forms;

internal enum ActionRiskLevel
{
    ReadOnly,
    Standard,
    HighRisk
}

internal sealed class DesktopActionSpec
{
    public readonly string Name;
    public readonly string Description;
    public readonly string ParametersHint;
    public readonly ActionRiskLevel Risk;
    public readonly string[] Required;
    private readonly Dictionary<string, object> types;

    public bool Accepts(IDictionary<string, object> args)
    {
        foreach (string key in Required)
            if (!args.ContainsKey(key) || args[key] == null || (args[key] is string && String.IsNullOrWhiteSpace((string)args[key])))
                return false;
        foreach (var pair in args)
        {
            if (Name == "open_url" && pair.Key == "urls")
            {
                var urls = pair.Value as System.Collections.IList;
                if (args.ContainsKey("url") || urls == null || urls.Count == 0 || urls.Count > 5 || urls.Cast<object>().Any(x => !(x is string)))
                    return false;
                continue;
            }
            object example;
            if (!types.TryGetValue(pair.Key, out example) || pair.Value == null || example.GetType() != pair.Value.GetType()) return false;
        }
        if (Name == "open_url" && !args.ContainsKey("url") && !args.ContainsKey("urls")) return false;
        if (Name == "wait" && args.ContainsKey("ms") && ((int)args["ms"] < 100 || (int)args["ms"] > 5000)) return false;
        return true;
    }

    public DesktopActionSpec(string name, string description, string parametersHint, ActionRiskLevel risk, string required = "")
    {
        Name = name;
        Description = description;
        ParametersHint = parametersHint;
        Required = required.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        types = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Dictionary<string, object>>(parametersHint);
        Risk = risk;
    }
}

internal sealed class DesktopActionOutcome
{
    public readonly bool Success;
    public readonly string Summary;
    public readonly string Reason;
    public readonly DesktopSnapshot UpdatedSnapshot;
    // Exact observations for local checks only. Never copied to the task journal.
    public readonly string[] Facts;

    public DesktopActionOutcome(bool success, string summary, DesktopSnapshot updatedSnapshot = null, string reason = "failed", string[] facts = null)
    {
        Facts = facts;
        Reason = success ? "completed" : reason;
        Success = success;
        Summary = summary ?? "";
        UpdatedSnapshot = updatedSnapshot;
    }
}

internal partial class DesktopActions
{
    private readonly WindowSystem windows;
    private readonly DesktopPerception perception;
    private readonly WindowAutomation automation;
    private AgentTaskScheduler scheduler;
    private AgentWorkflowStore workflows;

    public static readonly DesktopActionSpec[] Catalog = {
        new DesktopActionSpec("observe_desktop", "重新采集当前桌面窗口、前台 UI 元素与可选截图。", "{\"screenshot\": true}", ActionRiskLevel.ReadOnly),
        new DesktopActionSpec("focus_window", "按进程名或标题关键词将已打开的外部窗口切到前台。", "{\"query\": \"关键词\"}", ActionRiskLevel.Standard, "query"),
        new DesktopActionSpec("maximize_window", "将匹配的外部窗口最大化。", "{\"query\": \"关键词\"}", ActionRiskLevel.Standard, "query"),
        new DesktopActionSpec("window_state", "调整匹配窗口状态或分屏（state: minimize/restore/snap_left/snap_right/close）。", "{\"query\": \"关键词\", \"state\": \"snap_left\"}", ActionRiskLevel.Standard, "query state"),
        new DesktopActionSpec("ui_click", "通过 UI Automation 点击当前前台窗口中匹配名称的按钮或控件。", "{\"name\": \"控件名称\", \"controlType\": \"可选\"}", ActionRiskLevel.Standard, "name"),
        new DesktopActionSpec("ui_type", "向前台窗口中匹配名称的输入框写入文本（或直接向当前焦点输入）。", "{\"name\": \"可选控件名\", \"text\": \"要输入的文本\", \"submit\": false}", ActionRiskLevel.Standard, "text"),
        new DesktopActionSpec("mouse_click", "在屏幕指定坐标执行鼠标点击（button: left/right/double）。", "{\"x\": 500, \"y\": 300, \"button\": \"left\"}", ActionRiskLevel.Standard, "x y"),
        new DesktopActionSpec("mouse_scroll", "发送鼠标垂直滚轮（lines 正数向上、负数向下，可选坐标 x/y）。", "{\"lines\": -5, \"x\": -1, \"y\": -1}", ActionRiskLevel.Standard, "lines"),
        new DesktopActionSpec("press_keys", "发送键盘按键或组合键（如 {ENTER}、^c、^v、^s、{TAB}）。", "{\"keys\": \"{ENTER}\"}", ActionRiskLevel.Standard, "keys"),
        new DesktopActionSpec("open_app", "按名称或路径打开本地应用或网页。", "{\"target\": \"notepad 或 https://...\"}", ActionRiskLevel.Standard, "target"),
        new DesktopActionSpec("web_search", "在默认浏览器执行网页搜索（engine: bing/google/baidu/github/bilibili/zhihu）。", "{\"query\": \"关键词\", \"engine\": \"bing\"}", ActionRiskLevel.Standard, "query"),
        new DesktopActionSpec("open_url", "安全打开单个或一组 http/https 网页（支持 url 或 urls 数组，最多 5 个）。", "{\"url\": \"https://github.com\"}", ActionRiskLevel.Standard),
        new DesktopActionSpec("read_browser_url", "只读获取当前已打开浏览器窗口的标题与地址栏 URL。", "{\"browser\": \"\"}", ActionRiskLevel.ReadOnly),
        new DesktopActionSpec("browser_action", "操控当前浏览器标签页与导航（action: new_tab/close_tab/reopen_tab/next_tab/prev_tab/refresh/back/forward/focus_address/find/navigate）。", "{\"action\": \"new_tab\", \"browser\": \"\", \"text\": \"\"}", ActionRiskLevel.Standard, "action"),
        new DesktopActionSpec("read_clipboard", "读取当前 Windows 剪贴板中的文本内容。", "{}", ActionRiskLevel.ReadOnly),
        new DesktopActionSpec("write_clipboard", "将文本写入 Windows 剪贴板，方便粘贴。", "{\"text\": \"要复制的文本\"}", ActionRiskLevel.Standard, "text"),
        new DesktopActionSpec("list_desktop_files", "列出桌面/文档/下载目录（area: desktop/documents/downloads）中的文件和文件夹。", "{\"area\": \"desktop\", \"subdir\": \"\"}", ActionRiskLevel.ReadOnly),
        new DesktopActionSpec("read_text_snippet", "读取桌面/文档/下载目录中的纯文本文件内容（自动跳过敏感与二进制文件）。", "{\"area\": \"desktop\", \"path\": \"notes.md\"}", ActionRiskLevel.ReadOnly, "area path"),
        new DesktopActionSpec("write_text_note", "在桌面或文档目录下新建或追加 .txt / .md 笔记文件。", "{\"area\": \"desktop\", \"path\": \"今日总结.md\", \"content\": \"...\", \"append\": false}", ActionRiskLevel.Standard, "area path content"),
        new DesktopActionSpec("organize_files", "按扩展名将桌面/下载/文档顶层的散落文件归类到子文件夹（跳过快捷方式，支持 dryRun 预览）。", "{\"area\": \"desktop\", \"dryRun\": true}", ActionRiskLevel.Standard, "area dryRun"),
        new DesktopActionSpec("save_screenshot", "截取当前屏幕高清 PNG 保存到桌面或文档的「霜铃截图」目录。", "{\"area\": \"desktop\", \"label\": \"note\"}", ActionRiskLevel.Standard),
        new DesktopActionSpec("list_workflows", "查看所有内置及自定义的个人一键工作流。", "{}", ActionRiskLevel.ReadOnly),
        new DesktopActionSpec("run_workflow", "按名称运行一条已保存的个人工作流（支持多步确定性连跑）。", "{\"name\": \"电脑体检快照\"}", ActionRiskLevel.Standard, "name"),
        new DesktopActionSpec("media_control", "控制系统媒体播放或音量（command: play_pause/next/prev/mute/volume_up/volume_down，可选 steps）。", "{\"command\": \"play_pause\", \"steps\": 1}", ActionRiskLevel.Standard, "command"),
        new DesktopActionSpec("system_status", "读取当前电脑电量、充电状态、屏幕分辨率、网络接口与本地时间。", "{}", ActionRiskLevel.ReadOnly),
        new DesktopActionSpec("system_resources", "读取物理内存使用率、磁盘可用空间、开机时长与运行进程总数。", "{}", ActionRiskLevel.ReadOnly),
        new DesktopActionSpec("list_processes", "按内存占用降序列出运行中进程（支持 query 按名称过滤，limit 最多 25）。", "{\"query\": \"\", \"limit\": 10}", ActionRiskLevel.ReadOnly),
        new DesktopActionSpec("stop_process", "温和关闭或结束指定 PID 的外部进程（高风险，系统关键进程受保护且始终需确认）。", "{\"pid\": 1234, \"force\": false}", ActionRiskLevel.HighRisk, "pid"),
        new DesktopActionSpec("list_scheduled_tasks", "查看当前已配置的每日定时自主任务列表。", "{}", ActionRiskLevel.ReadOnly),
        new DesktopActionSpec("schedule_task", "创建一条每日定时自主任务（mode: notify/observe/agent，time: HH:mm）。", "{\"name\": \"晚间整理\", \"time\": \"21:00\", \"mode\": \"notify\", \"goal\": \"提醒整理桌面\"}", ActionRiskLevel.Standard, "time mode goal"),
        new DesktopActionSpec("mcp_local_time", "通过本地只读 MCP 查询当前时间、星期和时区。", "{}", ActionRiskLevel.ReadOnly),
        new DesktopActionSpec("wait", "等待指定毫秒数（最多 5000ms），用于等待界面加载。", "{\"ms\": 1000}", ActionRiskLevel.ReadOnly)
    };

    public DesktopActions(WindowSystem windows = null, DesktopPerception perception = null, WindowAutomation automation = null, AgentTaskScheduler scheduler = null)
    {
        this.windows = windows ?? new WindowSystem();
        this.perception = perception ?? new DesktopPerception(this.windows);
        this.automation = automation ?? new WindowAutomation();
        this.scheduler = scheduler;
    }

    public void SetScheduler(AgentTaskScheduler taskScheduler) { scheduler = taskScheduler; }
    public void SetWorkflows(AgentWorkflowStore workflowStore) { workflows = workflowStore; }

    public static DesktopActionSpec FindSpec(string name)
    {
        if (String.IsNullOrWhiteSpace(name)) return null;
        string target = name.Trim();
        return Catalog.FirstOrDefault(s => String.Equals(s.Name, target, StringComparison.OrdinalIgnoreCase));
    }

    public static ActionRiskLevel ClassifyRisk(string toolName, IDictionary<string, object> args)
    {
        var spec = FindSpec(toolName);
        if (spec == null) return ActionRiskLevel.HighRisk;
        if (String.Equals(spec.Name, "press_keys", StringComparison.OrdinalIgnoreCase))
        {
            string keys = ReadString(args, "keys");
            if (IsDangerousShortcut(keys)) return ActionRiskLevel.HighRisk;
        }
        if (String.Equals(spec.Name, "open_app", StringComparison.OrdinalIgnoreCase))
        {
            string target = ReadString(args, "target");
            if (IsDangerousLaunchTarget(target)) return ActionRiskLevel.HighRisk;
        }
        if (String.Equals(spec.Name, "window_state", StringComparison.OrdinalIgnoreCase))
        {
            string state = ReadString(args, "state").Trim().ToLowerInvariant();
            if (state == "close") return ActionRiskLevel.HighRisk;
        }
        if (String.Equals(spec.Name, "organize_files", StringComparison.OrdinalIgnoreCase))
        {
            if (ReadBool(args, "dryRun", false)) return ActionRiskLevel.ReadOnly;
        }
        return spec.Risk;
    }

    public static bool IsDangerousShortcut(string keys)
    {
        if (String.IsNullOrWhiteSpace(keys)) return false;
        string lower = keys.Trim().ToLowerInvariant();
        return lower.Contains("%{f4}") || lower.Contains("+{del}") || lower.Contains("^{esc}");
    }

    public static bool IsDangerousLaunchTarget(string target)
    {
        if (String.IsNullOrWhiteSpace(target)) return true;
        string lower = target.Trim().ToLowerInvariant();
        string[] blocked = { "cmd", "cmd.exe", "powershell", "powershell.exe", "pwsh", "wscript", "cscript", "mshta", "regedit", "format", "shutdown" };
        foreach (string item in blocked)
        {
            if (lower == item || lower.EndsWith("\\" + item) || lower.StartsWith(item + " "))
                return true;
        }
        return false;
    }

    public virtual async Task<DesktopActionOutcome> ExecuteAsync(string toolName, IDictionary<string, object> args,
        bool allowScreenshot, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var spec = FindSpec(toolName);
        if (spec == null)
            return new DesktopActionOutcome(false, "未知动作：" + (toolName ?? "(空)"));

        var safeArgs = args ?? new Dictionary<string, object>();
        object binding;
        var expected = safeArgs.TryGetValue("__window", out binding) ? binding as DesktopWindowInfo : null;
        switch (spec.Name)
        {
            case "observe_desktop":
            {
                bool wantShot = allowScreenshot && ReadBool(safeArgs, "screenshot", true);
                var snap = await perception.CaptureAsync(wantShot, true, 1280, cancel).ConfigureAwait(false);
                return new DesktopActionOutcome(true, "已重新采集桌面：" + (snap.Foreground != null ? snap.Foreground.ProcessName + " — " + snap.Foreground.Title : "无外部前台窗口"), snap);
            }
            case "mcp_local_time":
                try
                {
                    string time = await PythonPlanner.Exchange<string>(new { op = "clock" }, null, false, cancel, 15000).ConfigureAwait(false);
                    return new DesktopActionOutcome(true, time);
                }
                catch (PythonPlannerException) { return new DesktopActionOutcome(false, "本地时钟暂不可用。", reason: "transient"); }
            case "wait":
            {
                int ms = Math.Max(100, Math.Min(5000, ReadInt(safeArgs, "ms", 1000)));
                await Task.Delay(ms, cancel).ConfigureAwait(false);
                return new DesktopActionOutcome(true, "已等待 " + ms + " ms。");
            }
            case "focus_window":
                return await RunOnMtaAsync(() => ExecuteFocusWindow(expected, ReadString(safeArgs, "query")), cancel).ConfigureAwait(false);
            case "maximize_window":
                return await RunOnMtaAsync(() => ExecuteMaximizeWindow(expected, ReadString(safeArgs, "query")), cancel).ConfigureAwait(false);
            case "window_state":
                return await RunOnMtaAsync(() => ExecuteWindowState(ReadString(safeArgs, "query"), ReadString(safeArgs, "state")), cancel).ConfigureAwait(false);
            case "ui_click":
                return await RunOnMtaAsync(() => ExecuteUiClick(expected, ReadString(safeArgs, "name"), ReadString(safeArgs, "controlType")), cancel).ConfigureAwait(false);
            case "ui_type":
                return await RunOnMtaAsync(() => ExecuteUiType(expected, ReadString(safeArgs, "name"), ReadString(safeArgs, "text"), ReadBool(safeArgs, "submit", false)), cancel).ConfigureAwait(false);
            case "mouse_click":
                return await RunOnMtaAsync(() => ExecuteMouseClick(ReadInt(safeArgs, "x", -1), ReadInt(safeArgs, "y", -1), ReadString(safeArgs, "button")), cancel).ConfigureAwait(false);
            case "mouse_scroll":
                return await RunOnMtaAsync(() => ExecuteMouseScroll(ReadInt(safeArgs, "lines", -3), ReadInt(safeArgs, "x", -1), ReadInt(safeArgs, "y", -1)), cancel).ConfigureAwait(false);
            case "press_keys":
                return await RunOnMtaAsync(() => ExecutePressKeys(ReadString(safeArgs, "keys")), cancel).ConfigureAwait(false);
            case "open_app":
                return await RunOnMtaAsync(() => ExecuteOpenApp(ReadString(safeArgs, "target")), cancel).ConfigureAwait(false);
            case "web_search":
                return await RunOnMtaAsync(() => ExecuteWebSearch(ReadString(safeArgs, "query"), ReadString(safeArgs, "engine")), cancel).ConfigureAwait(false);
            case "open_url":
            {
                object urlsVal;
                safeArgs.TryGetValue("urls", out urlsVal);
                return await RunOnMtaAsync(() => ExecuteOpenUrl(ReadString(safeArgs, "url"), urlsVal, cancel), cancel).ConfigureAwait(false);
            }
            case "read_browser_url":
                return await RunOnMtaAsync(() => ExecuteReadBrowserUrl(ReadString(safeArgs, "browser")), cancel).ConfigureAwait(false);
            case "browser_action":
                return await RunOnMtaAsync(() => ExecuteBrowserAction(ReadString(safeArgs, "action"), ReadString(safeArgs, "browser"), ReadString(safeArgs, "text")), cancel).ConfigureAwait(false);
            case "read_clipboard":
                return await RunOnStaAsync(() => ExecuteReadClipboard(), cancel).ConfigureAwait(false);
            case "write_clipboard":
                return await RunOnStaAsync(() => ExecuteWriteClipboard(ReadString(safeArgs, "text")), cancel).ConfigureAwait(false);
            case "list_desktop_files":
                return await RunOnMtaAsync(() => ExecuteListDesktopFiles(ReadString(safeArgs, "area"), ReadString(safeArgs, "subdir")), cancel).ConfigureAwait(false);
            case "read_text_snippet":
                return await RunOnMtaAsync(() => ExecuteReadTextSnippet(ReadString(safeArgs, "area"), ReadString(safeArgs, "path")), cancel).ConfigureAwait(false);
            case "write_text_note":
                return await RunOnMtaAsync(() => ExecuteWriteTextNote(ReadString(safeArgs, "area"), ReadString(safeArgs, "path"), ReadString(safeArgs, "content"), ReadBool(safeArgs, "append", false)), cancel).ConfigureAwait(false);
            case "organize_files":
                return await RunOnMtaAsync(() => ExecuteOrganizeFiles(ReadString(safeArgs, "area"), ReadBool(safeArgs, "dryRun", false), cancel), cancel).ConfigureAwait(false);
            case "save_screenshot":
                return await RunOnMtaAsync(() => ExecuteSaveScreenshot(ReadString(safeArgs, "area"), ReadString(safeArgs, "label")), cancel).ConfigureAwait(false);
            case "list_workflows":
                return ExecuteListWorkflows();
            case "run_workflow":
                return await ExecuteRunWorkflowAsync(ReadString(safeArgs, "name"), cancel).ConfigureAwait(false);
            case "media_control":
                return await RunOnMtaAsync(() => ExecuteMediaControl(ReadString(safeArgs, "command"), ReadInt(safeArgs, "steps", 1)), cancel).ConfigureAwait(false);
            case "system_status":
                return await RunOnMtaAsync(() => ExecuteSystemStatus(), cancel).ConfigureAwait(false);
            case "system_resources":
                return await RunOnMtaAsync(() => ExecuteSystemResources(), cancel).ConfigureAwait(false);
            case "list_processes":
                return await RunOnMtaAsync(() => ExecuteListProcesses(ReadString(safeArgs, "query"), ReadInt(safeArgs, "limit", 10)), cancel).ConfigureAwait(false);
            case "stop_process":
                return await RunOnMtaAsync(() => ExecuteStopProcess(ReadInt(safeArgs, "pid", 0), ReadBool(safeArgs, "force", false)), cancel).ConfigureAwait(false);
            case "list_scheduled_tasks":
                return ExecuteListScheduledTasks();
            case "schedule_task":
                return ExecuteScheduleTask(ReadString(safeArgs, "name"), ReadString(safeArgs, "time"), ReadString(safeArgs, "mode"), ReadString(safeArgs, "goal"));
            default:
                return new DesktopActionOutcome(false, "暂不支持的动作：" + spec.Name);
        }
    }

    private DesktopActionOutcome ExecuteListWorkflows()
    {
        if (workflows == null) return new DesktopActionOutcome(false, "工作流存储未初始化。");
        return new DesktopActionOutcome(true, workflows.FormatSummary());
    }

    internal async Task<DesktopActionOutcome> ExecuteRunWorkflowAsync(string name, CancellationToken cancel,
        bool autoApproveStandard = false, Func<int, ActionRiskLevel, string, string, Task<bool>> confirmAsync = null,
        int remaining = Int32.MaxValue, TaskRun parent = null)
    {
        if (workflows == null) return new DesktopActionOutcome(false, "工作流存储未初始化。");
        var wf = workflows.FindByNameOrId(name);
        if (wf == null) return new DesktopActionOutcome(false, "未找到名为「" + name + "」的工作流。");
        if (wf.Steps.Count > remaining || (parent != null && !parent.ReserveActions(wf.Steps.Count))) return new DesktopActionOutcome(false, "工作流超出剩余步骤预算，未执行。");
        var run = await AgentWorkflowStore.RunAsync(wf, this, autoApproveStandard, confirmAsync, null, cancel, parent).ConfigureAwait(false);
        return new DesktopActionOutcome(run.Completed, run.Summary, reason: run.Reason);
    }

    private DesktopActionOutcome ExecuteListScheduledTasks()
    {
        if (scheduler == null)
            return new DesktopActionOutcome(false, "定时调度器未初始化。");
        return new DesktopActionOutcome(true, scheduler.FormatSummary());
    }

    private DesktopActionOutcome ExecuteScheduleTask(string name, string timeText, string mode, string goal)
    {
        if (scheduler == null)
            return new DesktopActionOutcome(false, "定时调度器未初始化。");
        int hour, minute;
        if (!AgentTaskScheduler.TryParseTime(timeText, out hour, out minute))
            return new DesktopActionOutcome(false, "时间格式无效，请使用 HH:mm（例如 21:00）。");
        if (String.IsNullOrWhiteSpace(goal))
            return new DesktopActionOutcome(false, "请填写定时任务的执行目标或提醒内容 goal。");
        try
        {
            var created = scheduler.Add(name, hour, minute, mode, goal);
            return new DesktopActionOutcome(true, "已创建定时自主任务：" + created.ToString() + " — " + created.Goal);
        }
        catch (Exception error)
        {
            return new DesktopActionOutcome(false, "创建定时任务失败：" + error.Message);
        }
    }

    private DesktopActionOutcome ExecuteFocusWindow(DesktopWindowInfo expected, string query)
    {
        var matched = FindExternalWindow(query);
        if (expected != null && (matched == null || matched.Handle != expected.Handle || matched.ProcessId != expected.ProcessId))
            return new DesktopActionOutcome(false, "授权后目标窗口已变化，未执行。", reason: "unknown");
        if (matched == null)
            return new DesktopActionOutcome(false, "未找到匹配「" + query + "」的可见窗口。");

        if (!windows.RequestForeground(matched.Handle))
            return new DesktopActionOutcome(false, "Windows 拒绝将目标窗口前置。");

        Thread.Sleep(120);
        bool isFg = windows.Foreground() == matched.Handle && matched.Matches(windows.Read(matched.Handle));
        string caption = DesktopPerception.CleanText(windows.Caption(matched), 80);
        return new DesktopActionOutcome(isFg, isFg
            ? "已切换到窗口：" + caption
            : "已请求切换到窗口「" + caption + "」，但未能确认处于最前台。", reason: "unknown");
    }

    private DesktopActionOutcome ExecuteMaximizeWindow(DesktopWindowInfo expected, string query)
    {
        var matched = FindExternalWindow(query);
        if (expected != null && (matched == null || matched.Handle != expected.Handle || matched.ProcessId != expected.ProcessId))
            return new DesktopActionOutcome(false, "授权后目标窗口已变化，未执行。", reason: "unknown");
        if (matched == null)
            return new DesktopActionOutcome(false, "未找到匹配「" + query + "」的可见窗口。");

        var max = new AppWindowMaximize(windows, automation);
        var result = max.Execute(matched, windows.CurrentDesktop(), _ => new ToolResult(ToolStatus.Success, "ok"));
        bool ok = result.Status == ToolStatus.Success || result.Status == ToolStatus.NoChange;
        return new DesktopActionOutcome(ok, result.Text, reason: result.Status == ToolStatus.ResultUnknown ? "unknown" : "failed");
    }

    private DesktopActionOutcome ExecuteUiClick(DesktopWindowInfo expected, string name, string controlType)
    {
        if (String.IsNullOrWhiteSpace(name))
            return new DesktopActionOutcome(false, "ui_click 缺少控件名称 name。");

        IntPtr fg = ResolveTargetExternalForeground(expected);
        if (fg == IntPtr.Zero)
            return new DesktopActionOutcome(false, "当前没有可操作的外部前台窗口。");

        AutomationElement root = AutomationElement.FromHandle(fg);
        if (root == null)
            return new DesktopActionOutcome(false, "无法读取前台窗口的 UI Automation 树。");

        AutomationElement found = FindUiElement(root, name.Trim(), controlType, expected != null);
        if (found == null)
            return new DesktopActionOutcome(false, "未在前台窗口找到控件「" + name + "」。");

        object invokeObj;
        if (found.TryGetCurrentPattern(InvokePattern.Pattern, out invokeObj))
        {
            if (expected != null && windows.Foreground() != fg)
                return new DesktopActionOutcome(false, "窗口已改变，未点击。");
            ((InvokePattern)invokeObj).Invoke();
            return new DesktopActionOutcome(true, "已通过 UI Automation 点击控件「" + name + "」。");
        }

        if (expected != null) return new DesktopActionOutcome(false, "目标不支持可靠点击。");
        var rect = found.Current.BoundingRectangle;
        if (!rect.IsEmpty && !Double.IsInfinity(rect.Width) && rect.Width > 0 && rect.Height > 0)
        {
            int cx = (int)(rect.Left + rect.Width / 2);
            int cy = (int)(rect.Top + rect.Height / 2);
            return ExecuteMouseClick(cx, cy, "left");
        }

        return new DesktopActionOutcome(false, "控件「" + name + "」既不支持 Invoke 也无有效屏幕坐标。");
    }

    private DesktopActionOutcome ExecuteUiType(DesktopWindowInfo expected, string name, string text, bool submit)
    {
        if (text == null) text = "";
        if (text.Length > 500)
            return new DesktopActionOutcome(false, "单次输入文本超过 500 字上限。");

        IntPtr fg = ResolveTargetExternalForeground(expected);
        if (fg == IntPtr.Zero)
            return new DesktopActionOutcome(false, "当前没有可操作的外部前台窗口。");

        if (!String.IsNullOrWhiteSpace(name))
        {
            AutomationElement root = AutomationElement.FromHandle(fg);
            AutomationElement found = root != null ? FindUiElement(root, name.Trim(), null, expected != null) : null;
            if (found == null) return new DesktopActionOutcome(false, "未找到指定输入框，未输入。");
            if (found.Current.IsPassword)
                return new DesktopActionOutcome(false, "出于安全限制，不自动向密码框输入内容。");

            object valueObj;
            if (found.TryGetCurrentPattern(ValuePattern.Pattern, out valueObj))
            {
                var vp = (ValuePattern)valueObj;
                if (!vp.Current.IsReadOnly)
                {
                    if (expected != null && windows.Foreground() != fg)
                        return new DesktopActionOutcome(false, "窗口已改变，未输入。");
                    vp.SetValue(text);
                    if (submit && expected != null && (windows.Foreground() != fg || !found.Current.HasKeyboardFocus))
                        return new DesktopActionOutcome(false, "已填入文本，无法确认焦点，未回车。", reason: "unknown");
                    if (submit) SendKeys.SendWait("{ENTER}");
                    return new DesktopActionOutcome(true, "已向控件「" + name + "」填入文本" + (submit ? "并按回车。" : "。"));
                }
            }
            if (expected != null) return new DesktopActionOutcome(false, "目标不支持可靠输入。");
            found.SetFocus();
            Thread.Sleep(80);
            if (!found.Current.HasKeyboardFocus) return new DesktopActionOutcome(false, "输入框未获得焦点。");
        }

        SendUnicodeText(text);
        if (submit)
        {
            Thread.Sleep(50);
            SendKeys.SendWait("{ENTER}");
        }
        return new DesktopActionOutcome(true, "已输入 " + text.Length + " 个字符" + (submit ? "并按回车。" : "。"));
    }

    protected virtual DesktopActionOutcome ExecuteMouseClick(int x, int y, string button)
    {
        var virtualBounds = SystemInformation.VirtualScreen;
        if (x < virtualBounds.Left || y < virtualBounds.Top || x >= virtualBounds.Right || y >= virtualBounds.Bottom)
            return new DesktopActionOutcome(false, "坐标 (" + x + "," + y + ") 超出当前屏幕范围。");

        string kind = String.IsNullOrWhiteSpace(button) ? "left" : button.Trim().ToLowerInvariant();
        if (!SetCursorPos(x, y))
            return new DesktopActionOutcome(false, "无法移动鼠标到指定坐标。");

        Thread.Sleep(30);
        if (kind == "right")
        {
            SendMouseFlags(MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP);
        }
        else if (kind == "double")
        {
            SendMouseFlags(MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP);
            Thread.Sleep(60);
            SendMouseFlags(MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP);
        }
        else
        {
            SendMouseFlags(MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP);
        }
        return new DesktopActionOutcome(true, "已在 (" + x + ", " + y + ") 执行鼠标 " + kind + " 点击。");
    }

    protected virtual DesktopActionOutcome ExecutePressKeys(string keys)
    {
        if (String.IsNullOrWhiteSpace(keys) || keys.Length > 64)
            return new DesktopActionOutcome(false, "按键序列无效或过长。");
        SendKeys.SendWait(keys);
        return new DesktopActionOutcome(true, "已发送按键：" + keys);
    }

    protected virtual DesktopActionOutcome ExecuteOpenApp(string target)
    {
        if (String.IsNullOrWhiteSpace(target))
            return new DesktopActionOutcome(false, "open_app 缺少目标 target。");
        string clean = target.Trim();
        if (IsDangerousLaunchTarget(clean))
            return new DesktopActionOutcome(false, "安全策略阻止直接启动命令行或系统管理工具：" + clean);

        try
        {
            var psi = new ProcessStartInfo(clean) { UseShellExecute = true };
            using (var process = Process.Start(psi))
            {
                if (process != null)
                {
                    try
                    {
                        for (int i = 0; i < 10 && !process.HasExited; i++)
                        {
                            process.Refresh();
                            var handle = process.MainWindowHandle;
                            var window = handle == IntPtr.Zero ? null : windows.Read(handle);
                            if (window != null && window.ProcessId == process.Id && windows.IsExternal(window))
                                return new DesktopActionOutcome(true, "已核实新应用窗口：" + clean);
                            Thread.Sleep(100);
                        }
                    }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }
            }
            return new DesktopActionOutcome(false, "已请求打开，无法核实目标窗口，请手动检查：" + clean, reason: "unknown");
        }
        catch (Exception error)
        {
            return new DesktopActionOutcome(false, "打开失败：" + error.Message);
        }
    }

    private AppWindow FindExternalWindow(string query)
    {
        string needle = (query ?? "").Trim();
        AppWindow fallback = null;
        foreach (IntPtr handle in windows.TopLevel())
        {
            var win = windows.Read(handle);
            if (win == null || !windows.IsExternal(win)) continue;
            if (fallback == null) fallback = win;
            if (needle.Length == 0) return win;

            string caption = windows.Caption(win) ?? "";
            string proc = System.IO.Path.GetFileNameWithoutExtension(win.Path ?? "") ?? "";
            if (caption.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0 ||
                proc.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return win;
            }
        }
        return needle.Length == 0 ? fallback : null;
    }

    private IntPtr ResolveTargetExternalForeground(DesktopWindowInfo expected = null)
    {
        IntPtr fg = windows.Foreground();
        if (fg != IntPtr.Zero)
        {
            var current = windows.Read(fg);
            if (current != null && windows.IsExternal(current) &&
                (expected == null || (fg == expected.Handle && current.ProcessId == expected.ProcessId))) return fg;
        }
        if (expected != null) return IntPtr.Zero;
        var topExternal = FindExternalWindow("");
        return topExternal != null ? topExternal.Handle : IntPtr.Zero;
    }

    private static AutomationElement FindUiElement(AutomationElement root, string name, string controlType, bool exact = false)
    {
        var walker = TreeWalker.ControlViewWalker;
        var queue = new Queue<Tuple<AutomationElement, int>>();
        queue.Enqueue(Tuple.Create(root, 0));
        int visited = 0;

        while (queue.Count > 0 && visited < 300)
        {
            var pair = queue.Dequeue();
            var el = pair.Item1;
            int depth = pair.Item2;
            visited++;

            try
            {
                var info = el.Current;
                if (info.IsOffscreen || info.IsPassword) continue;
                string elName = DesktopPerception.CleanText(info.Name, 120);
                bool nameMatch = elName.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                    !exact && elName.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0;
                bool typeMatch = String.IsNullOrWhiteSpace(controlType) ||
                    (info.ControlType != null && info.ControlType.ProgrammaticName.IndexOf(controlType, StringComparison.OrdinalIgnoreCase) >= 0);

                if (depth > 0 && nameMatch && typeMatch) return el;

                if (depth < 6)
                {
                    var child = walker.GetFirstChild(el);
                    int siblings = 0;
                    while (child != null && siblings < 40)
                    {
                        queue.Enqueue(Tuple.Create(child, depth + 1));
                        child = walker.GetNextSibling(child);
                        siblings++;
                    }
                }
            }
            catch (Exception) { }
        }
        return null;
    }

    private static Task<T> RunOnMtaAsync<T>(Func<T> work, CancellationToken cancel)
    {
        var tcs = new TaskCompletionSource<T>();
        var thread = new Thread((ThreadStart)delegate {
            try
            {
                cancel.ThrowIfCancellationRequested();
                tcs.TrySetResult(work());
            }
            catch (OperationCanceledException) { tcs.TrySetCanceled(); }
            catch (Exception error) { tcs.TrySetException(error); }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        return tcs.Task;
    }

    private static void SendMouseFlags(uint downFlag, uint upFlag)
    {
        var inputs = new INPUT[2];
        inputs[0].type = INPUT_MOUSE;
        inputs[0].u.mi.dwFlags = downFlag;
        inputs[1].type = INPUT_MOUSE;
        inputs[1].u.mi.dwFlags = upFlag;
        SendInput(2, inputs, Marshal.SizeOf(typeof(INPUT)));
    }

    private static void SendUnicodeText(string text)
    {
        if (String.IsNullOrEmpty(text)) return;
        foreach (char ch in text)
        {
            var inputs = new INPUT[2];
            inputs[0].type = INPUT_KEYBOARD;
            inputs[0].u.ki.wScan = ch;
            inputs[0].u.ki.dwFlags = KEYEVENTF_UNICODE;
            inputs[1].type = INPUT_KEYBOARD;
            inputs[1].u.ki.wScan = ch;
            inputs[1].u.ki.dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP;
            SendInput(2, inputs, Marshal.SizeOf(typeof(INPUT)));
        }
    }

    internal static string ReadString(IDictionary<string, object> args, string key)
    {
        object val;
        if (args == null || !args.TryGetValue(key, out val) || val == null) return "";
        return Convert.ToString(val, CultureInfo.InvariantCulture) ?? "";
    }

    internal static int ReadInt(IDictionary<string, object> args, string key, int fallback)
    {
        object val;
        if (args == null || !args.TryGetValue(key, out val) || val == null) return fallback;
        int parsed;
        if (val is int) return (int)val;
        if (val is double) return (int)Math.Round((double)val);
        return Int32.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture), out parsed) ? parsed : fallback;
    }

    internal static bool ReadBool(IDictionary<string, object> args, string key, bool fallback)
    {
        object val;
        if (args == null || !args.TryGetValue(key, out val) || val == null) return fallback;
        if (val is bool) return (bool)val;
        bool parsed;
        return Boolean.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture), out parsed) ? parsed : fallback;
    }

    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public InputUnion u; }
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
}
