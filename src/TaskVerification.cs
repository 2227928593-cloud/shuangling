using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

// These requirements are derived locally, never from the model's finish message.
internal sealed class TaskSpec
{
    private static readonly Dictionary<string, string> Rules = new Dictionary<string, string> {
        { "切到|切换到|切换至|带到前台", "focus_window" }, { "最大化", "maximize_window" },
        { "等待", "wait" }, { "输入(?!框)|填入|键入", "ui_type" },
        { "(?<!截图)保存(?!截图)", "ui_click" }, { "保存截图|截图保存", "save_screenshot" },
        { "写入剪贴板", "write_clipboard" }, { "读回剪贴板|读取剪贴板", "read_clipboard" },
        { "电量|电池", "system_status" }, { "进程", "list_processes" },
        { "打开应用|启动应用|打开测试编辑器", "open_app" },
        { "当前时间|几点|星期", "mcp_local_time|system_status" },
        { "磁盘空间|开机时长", "system_resources" }, { "整理文件", "organize_files" },
        { "运行工作流|执行工作流", "run_workflow" }, { "列出工作流", "list_workflows" },
        { "列出定时任务", "list_scheduled_tasks" }, { "观察桌面|读取桌面", "observe_desktop" }
    };
    private readonly List<string[]> required = new List<string[]>();
    public TaskSpec(string goal)
    {
        foreach (var part in Regex.Split(goal, "然后|接着|之后|再帮我|[；;。]|[，,]最后"))
        {
            if (String.IsNullOrWhiteSpace(part) || Regex.IsMatch(part, @"^\s*(如果|若)查询暂时失败[，,]?请?重试\s*$")) continue;
            // TaskEvidence checks the reply against the successful read receipt.
            if (Regex.IsMatch(part, @"^[，,\s]*(?:最后)?(?:请)?(?:回复原文|原文回给我)[。！!\s]*$") &&
                required.Any(x => x.Contains("read_clipboard"))) continue;
            var matches = Rules.Select(r => new { Match = Regex.Match(part, r.Key), Tool = r.Value })
                .Where(r => r.Match.Success).OrderBy(r => r.Match.Index).Select(r => r.Tool).ToList();
            if (matches.Count == 0) required.Add(new string[0]);
            foreach (string tool in matches)
            {
                if (tool == "system_status" && Regex.IsMatch(part, "告诉我|回复") && required.Any(x => x.Contains(tool))) continue;
                required.Add(tool.Split('|'));
            }
        }
    }

    // Only the runtime supplies this contract. No model output is used to construct it.
    public string[][] Requirements { get { return required.ToArray(); } }

    public bool SatisfiedBy(IEnumerable<string> tools)
    {
        using (var steps = tools.GetEnumerator())
        {
            foreach (var choices in required)
            {
                do { if (!steps.MoveNext()) return false; } while (!choices.Contains(steps.Current));
            }
        }
        return required.Count > 0;
    }
}

internal interface IVerifier
{
    string Check(string goal, string reply, DesktopSnapshot fresh);
}

internal sealed class TaskEvidence : IVerifier
{
    private string written, readBack, inputSource, typed, field;
    private DesktopWindowInfo editor;
    private bool saveClicked;
    private string[] battery, process;

    public void Observe(AgentStepPlan plan, DesktopActionOutcome outcome, DesktopSnapshot before)
    {
        var args = plan.Arguments;
        switch (plan.Tool)
        {
            case "write_clipboard":
                written = DesktopActions.ReadString(args, "text");
                readBack = null;
                break;
            case "read_clipboard":
                inputSource = null;
                readBack = outcome.Facts == null ? null : outcome.Facts.FirstOrDefault(); break;
            case "system_status": battery = outcome.Facts; break;
            case "list_processes": process = outcome.Facts; break;
            case "ui_type":
                editor = before.Foreground;
                inputSource = readBack;
                typed = DesktopActions.ReadString(args, "text");
                field = DesktopActions.ReadString(args, "name");
                saveClicked = false;
                break;
            case "ui_click":
                if (DesktopActions.ReadString(args, "name") == "保存")
                {
                    if (editor == null) editor = before.Foreground;
                    saveClicked = SameEditor(before.Foreground) && !before.Foreground.Title.Contains("已保存");
                }
                break;
        }
    }

    private bool SameEditor(DesktopWindowInfo window)
    {
        return editor != null && window != null && !window.IsSelf && window.Handle == editor.Handle &&
            window.ProcessId == editor.ProcessId;
    }

    public string Check(string goal, string reply, DesktopSnapshot fresh)
    {
        if (goal.Contains("写入剪贴板") && (String.IsNullOrEmpty(written) || !goal.Contains(written)))
            return "剪贴板写入内容与目标不符。";
        if ((goal.Contains("读回剪贴板") || goal.Contains("读取剪贴板")) && (String.IsNullOrEmpty(readBack) ||
            (written != null && readBack != written) || (goal.Contains("原文") && !reply.Contains(readBack))))
            return "剪贴板读回内容、写入值或回复不一致。";
        if (goal.Contains("告诉我") && goal.Contains("电量") &&
            (battery == null || battery.Length == 0 || String.IsNullOrEmpty(battery[0]) || !Regex.IsMatch(reply, @"(?<![\d.])" + Regex.Escape(battery[0]))))
            return "回复缺少已查到的电量。";
        if (goal.Contains("进程") && goal.Contains("内存") && goal.Contains("最高") &&
            (process == null || process.Length < 2 || String.IsNullOrEmpty(process[0]) || String.IsNullOrEmpty(process[1]) || reply.IndexOf(process[0], StringComparison.OrdinalIgnoreCase) < 0 ||
             !Regex.IsMatch(reply, @"(?<![\d.])" + Regex.Escape(process[1]) + @"\s*MB", RegexOptions.IgnoreCase)))
            return "回复与内存排名首位的进程或用量不符。";
        var fromRead = Regex.Match(goal, @"(?:读回|读取)剪贴板.*?所读内容(?:输入|填入|键入)([^，,。；;]+?)框");
        if (fromRead.Success && (inputSource != typed || readBack != typed ||
            field != fromRead.Groups[1].Value))
            return "输入来源或目标控件与读取任务不符。";
        if (Regex.IsMatch(goal, "输入(?!框)|填入|键入") && (!SameEditor(fresh.Foreground) ||
            String.IsNullOrEmpty(typed) || (!fromRead.Success && !goal.Contains(typed)) ||
            !fresh.ForegroundElements.Any(e => e.Value == typed && (field == "" || field == e.Name))))
            return "无法在原窗口确认输入内容。";
        if (Regex.IsMatch(goal, "(?<!截图)保存(?!截图)") && (!saveClicked || !SameEditor(fresh.Foreground) ||
            !fresh.Foreground.Title.Contains("已保存")))
            return "未在原窗口观察到新的已保存状态。";
        return "";
    }
}

