using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

public sealed class ScheduledAgentTask
{
    public string Id { get; set; }
    public string Name { get; set; }
    public string Goal { get; set; }
    public string Mode { get; set; } // "notify", "observe", "agent"
    public int Hour { get; set; }
    public int Minute { get; set; }
    public bool Enabled { get; set; }
    public string LastRunDate { get; set; }

    public ScheduledAgentTask()
    {
        Id = Guid.NewGuid().ToString("N").Substring(0, 8);
        Mode = "notify";
        Enabled = true;
        LastRunDate = "";
    }

    public void Normalize()
    {
        if (String.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N").Substring(0, 8);
        Name = PersonalityStore.Limit((Name ?? "").Trim(), 40);
        if (Name.Length == 0) Name = "定时任务";
        Goal = PersonalityStore.Limit((Goal ?? "").Trim(), 240);
        string m = (Mode ?? "").Trim().ToLowerInvariant();
        Mode = (m == "observe" || m == "agent" || m == "notify") ? m : "notify";
        Hour = PersonalityStore.Bound(Hour, 0, 23);
        Minute = PersonalityStore.Bound(Minute, 0, 59);
        LastRunDate = (LastRunDate ?? "").Trim();
    }

    public string TimeLabel
    {
        get { return Hour.ToString("00", CultureInfo.InvariantCulture) + ":" + Minute.ToString("00", CultureInfo.InvariantCulture); }
    }

    public string ModeLabel
    {
        get
        {
            if (Mode == "agent") return "自主执行";
            if (Mode == "observe") return "读屏分析";
            return "气泡提醒";
        }
    }

    public override string ToString()
    {
        return (Enabled ? "[开] " : "[关] ") + TimeLabel + " · " + Name + "（" + ModeLabel + "）";
    }
}

internal sealed class AgentTaskScheduler
{
    private const int MaxTasks = 30;
    private const int TriggerWindowMinutes = 5;

    private readonly string path;
    private readonly object gate = new object();
    private readonly JavaScriptSerializer json = new JavaScriptSerializer();
    private List<ScheduledAgentTask> tasks = new List<ScheduledAgentTask>();

    public AgentTaskScheduler(string directory)
    {
        path = Path.Combine(directory, "agent-schedules.json");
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
                    var loaded = json.Deserialize<List<ScheduledAgentTask>>(File.ReadAllText(path, Encoding.UTF8));
                    if (loaded != null)
                    {
                        tasks = loaded.Where(t => t != null).Take(MaxTasks).ToList();
                        foreach (var t in tasks) t.Normalize();
                    }
                }
            }
            catch (Exception)
            {
                tasks = new List<ScheduledAgentTask>();
            }
        }
    }

    private void SaveLocked()
    {
        try
        {
            string stage = path + ".pending";
            File.WriteAllText(stage, json.Serialize(tasks), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(stage, path, null);
            else File.Move(stage, path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public ScheduledAgentTask[] List()
    {
        lock (gate)
        {
            return tasks.OrderBy(t => t.Hour * 60 + t.Minute).ThenBy(t => t.Name).ToArray();
        }
    }

    public ScheduledAgentTask Add(string name, int hour, int minute, string mode, string goal)
    {
        lock (gate)
        {
            if (tasks.Count >= MaxTasks)
                throw new InvalidOperationException("最多只能保存 " + MaxTasks + " 条定时自主任务。");
            var task = new ScheduledAgentTask
            {
                Name = name,
                Hour = hour,
                Minute = minute,
                Mode = mode,
                Goal = goal,
                Enabled = true
            };
            task.Normalize();
            tasks.Add(task);
            SaveLocked();
            return task;
        }
    }

    public bool SetEnabled(string id, bool enabled)
    {
        lock (gate)
        {
            var item = tasks.FirstOrDefault(t => t.Id == id);
            if (item == null) return false;
            item.Enabled = enabled;
            SaveLocked();
            return true;
        }
    }

    public bool Remove(string id)
    {
        lock (gate)
        {
            int removed = tasks.RemoveAll(t => t.Id == id);
            if (removed > 0) SaveLocked();
            return removed > 0;
        }
    }

    public ScheduledAgentTask[] PollDueTasks(DateTime localNow)
    {
        string today = localNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var due = new List<ScheduledAgentTask>();
        lock (gate)
        {
            bool changed = false;
            foreach (var task in tasks)
            {
                if (!task.Enabled) continue;
                if (String.Equals(task.LastRunDate, today, StringComparison.Ordinal)) continue;

                var scheduled = new DateTime(localNow.Year, localNow.Month, localNow.Day, task.Hour, task.Minute, 0, localNow.Kind);
                TimeSpan diff = localNow - scheduled;
                if (diff.TotalSeconds >= 0 && diff.TotalMinutes < TriggerWindowMinutes)
                {
                    task.LastRunDate = today;
                    due.Add(task);
                    changed = true;
                }
            }
            if (changed) SaveLocked();
        }
        return due.ToArray();
    }

    public string FormatSummary()
    {
        var items = List();
        if (items.Length == 0) return "当前没有配置任何定时自主任务。";
        var sb = new StringBuilder();
        sb.Append("定时自主任务（共 ").Append(items.Length).AppendLine(" 条）：");
        foreach (var t in items)
        {
            sb.Append("  - ").Append(t.ToString());
            if (!String.IsNullOrEmpty(t.Goal))
                sb.Append("：").Append(t.Goal);
            sb.AppendLine();
        }
        return sb.ToString().Trim();
    }

    public static bool TryParseTime(string text, out int hour, out int minute)
    {
        hour = 0;
        minute = 0;
        if (String.IsNullOrWhiteSpace(text)) return false;
        string[] parts = text.Trim().Replace('：', ':').Split(':');
        if (parts.Length != 2) return false;
        return Int32.TryParse(parts[0], out hour) && Int32.TryParse(parts[1], out minute) &&
            hour >= 0 && hour <= 23 && minute >= 0 && minute <= 59;
    }
}
