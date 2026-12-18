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
    private readonly HashSet<string> waiting = new HashSet<string>();
    private DateTime lastPoll;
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

    private bool SaveLocked()
    {
        try
        {
            string stage = path + ".pending";
            File.WriteAllText(stage, json.Serialize(tasks), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(stage, path, null);
            else File.Move(stage, path);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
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
            if (!SaveLocked())
            {
                tasks.Remove(task);
                throw new InvalidOperationException("定时任务保存失败，请检查目录写入权限和磁盘空间。");
            }
            return task;
        }
    }

    public bool SetEnabled(string id, bool enabled)
    {
        lock (gate)
        {
            var item = tasks.FirstOrDefault(t => t.Id == id);
            if (item == null) return false;
            bool previous = item.Enabled;
            item.Enabled = enabled;
            if (!SaveLocked()) { item.Enabled = previous; return false; }
            if (!enabled) waiting.Remove(id);
            return true;
        }
    }

    public bool Remove(string id)
    {
        lock (gate)
        {
            int index = tasks.FindIndex(t => t.Id == id);
            if (index < 0) return false;
            var item = tasks[index];
            tasks.RemoveAt(index);
            if (!SaveLocked()) { tasks.Insert(index, item); return false; }
            waiting.Remove(id);
            return true;
        }
    }

    private DateTime suppressedThrough;

    public void Suspend(DateTime now)
    {
        lock (gate)
        {
            waiting.Clear();
            suppressedThrough = now;
        }
    }

    internal bool HasWaiting { get { lock (gate) return waiting.Count > 0; } }

    public void ClearWaiting()
    {
        lock (gate) waiting.Clear();
    }

    public ScheduledAgentTask TakeDue(DateTime localNow, bool busy = false)
    {
        string today = localNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        lock (gate)
        {
            if (lastPoll.Date != localNow.Date || localNow < lastPoll || (localNow - lastPoll).TotalMinutes >= TriggerWindowMinutes)
                waiting.Clear();
            lastPoll = localNow;
            foreach (var task in tasks)
            {
                if (!task.Enabled) continue;
                if (String.Equals(task.LastRunDate, today, StringComparison.Ordinal)) continue;

                var scheduled = new DateTime(localNow.Year, localNow.Month, localNow.Day, task.Hour, task.Minute, 0, localNow.Kind);
                if (scheduled <= suppressedThrough) continue;
                TimeSpan diff = localNow - scheduled;
                if (diff.TotalSeconds >= 0 && diff.TotalMinutes < TriggerWindowMinutes)
                    waiting.Add(task.Id);
            }
            if (busy) return null;
            var next = tasks.Where(t => t.Enabled && waiting.Contains(t.Id))
                .OrderBy(t => t.Hour * 60 + t.Minute).FirstOrDefault();
            if (next == null) return null;
            string previous = next.LastRunDate;
            next.LastRunDate = today;
            if (!SaveLocked())
            {
                next.LastRunDate = previous;
                throw new InvalidOperationException("无法保存定时任务领取记录，本次未执行。");
            }
            waiting.Remove(next.Id);
            return next;
        }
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
