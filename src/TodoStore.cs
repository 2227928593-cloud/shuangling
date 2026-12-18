using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

public sealed class TodoItem
{
    public Guid RequestId { get; set; }
    public string Title { get; set; }
    public string Date { get; set; }
    public bool Completed { get; set; }
    public int TitleRevision { get; set; }
    public string CreatedTitle { get; set; }
}

internal sealed class TodoStore
{
    private readonly string path, directory;
    private readonly object gate = new object();
    private readonly object draftQueue = new object();
    private Task draftWork = Task.FromResult(false);

    public TodoStore(string directory)
    {
        path = Path.Combine(directory, "todos.json");
        this.directory = directory;
    }

    public Task<TodoItem[]> ListAsync()
    {
        return Task.Run(() => { lock (gate) return Read().ToArray(); });
    }

    public Task<ToolResult> ListTodayAsync(Func<bool> tryBegin, Func<DateTime> today)
    {
        return Task.Run(delegate {
            lock (gate)
            {
                if (!tryBegin()) return AgentTools.Denied();
                string date = today().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var titles = Read().Where(item => item.Date == date && !item.Completed).Select(item => "• " + item.Title).ToArray();
                string summary = "今日未完成待办 " + titles.Length + " 条";
                return new ToolResult(ToolStatus.Success, titles.Length == 0 ? summary :
                    summary + "\n" + String.Join("\n", titles));
            }
        });
    }

    public Task<TodoItem> LoadDraftAsync(string personaId)
    {
        string draftPath = DraftPath(personaId);
        return QueueDraftWork(delegate {
            lock (gate)
            {
                string content;
                try { content = File.ReadAllText(draftPath); }
                catch (FileNotFoundException) { return null; }
                var draft = new JavaScriptSerializer().Deserialize<TodoItem>(content);
                if (!ValidItem(draft) || draft.Completed || draft.TitleRevision != 0) throw new InvalidDataException("Invalid todo draft.");
                if (!Read().Any(item => item.RequestId == draft.RequestId)) return draft;
                File.Delete(draftPath);
                return null;
            }
        });
    }

    public Task<bool> SaveDraftAsync(string personaId, TodoItem draft)
    {
        string draftPath = DraftPath(personaId);
        return QueueDraftWork(delegate {
            lock (gate)
            {
                try
                {
                    if (draft == null) File.Delete(draftPath);
                    else if (ValidItem(draft)) WriteJson(draftPath, new { draft.RequestId, draft.Title, draft.Date });
                    else return false;
                    return true;
                }
                catch (Exception) { return false; }
            }
        });
    }

    private string DraftPath(string personaId)
    {
        if (String.IsNullOrWhiteSpace(personaId)) throw new ArgumentException("Missing persona ID.", "personaId");
        using (var sha = SHA256.Create())
        {
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(personaId));
            return Path.Combine(directory, "todo-draft-" + BitConverter.ToString(hash).Replace("-", "") + ".json");
        }
    }

    public void FlushDrafts()
    {
        Task pending;
        lock (draftQueue) pending = draftWork;
        try { pending.GetAwaiter().GetResult(); }
        catch (Exception) { /* The open preview reports draft loading failures. */ }
    }

    private Task<T> QueueDraftWork<T>(Func<T> action)
    {
        lock (draftQueue)
        {
            var next = draftWork.ContinueWith(_ => action(), TaskScheduler.Default);
            draftWork = next;
            return next;
        }
    }

    public Task<ToolResult> CreateAsync(Guid requestId, IDictionary<string, object> approved, Func<bool> tryBegin, Func<Action, bool> commit)
    {
        return Task.Run(delegate {
            lock (gate)
            {
                try
                {
                    if (!tryBegin()) return AgentTools.Denied();
                    string title = (string)approved["title"], date = (string)approved["date"];
                    var items = Read();
                    var existing = items.FirstOrDefault(item => item.RequestId == requestId);
                    if (existing != null)
                        return (existing.CreatedTitle ?? existing.Title) == title && existing.Date == date
                            ? new ToolResult(ToolStatus.Success, "这条待办已保存。")
                            : new ToolResult(ToolStatus.Failed, "保存失败，当前请求编号已用于其他内容。");

                    items.Add(new TodoItem { RequestId = requestId, Title = title, Date = date });
                    if (!WriteJson(path, items, commit)) return AgentTools.Denied();
                    return new ToolResult(ToolStatus.Success, "已保存待办（" + date + "）。");
                }
                catch (Exception)
                {
                    return new ToolResult(ToolStatus.Failed, "待办保存失败，请检查存储权限或稍后重试。");
                }
            }
        });
    }

    public Task<ToolResult> CompleteAsync(Guid operationId, IDictionary<string, object> approved, Func<bool> tryBegin, Func<Action, bool> commit)
    {
        return Task.Run(delegate {
            lock (gate)
            {
                if (!tryBegin()) return AgentTools.Denied();
                var items = Read();
                var target = FindApprovedTarget(items, approved);
                if (target == null) return StaleTarget();
                if (!target.Completed)
                {
                    target.Completed = true;
                    if (!WriteJson(path, items, commit)) return AgentTools.Denied();
                }
                return new ToolResult(ToolStatus.Success, "这条待办已完成。");
            }
        });
    }

    public Task<ToolResult> UpdateTitleAsync(Guid operationId, IDictionary<string, object> approved, Func<bool> tryBegin, Func<Action, bool> commit)
    {
        return Task.Run(delegate {
            lock (gate)
            {
                if (!tryBegin()) return AgentTools.Denied();
                var items = Read();
                var target = FindApprovedTarget(items, approved);
                if (target == null || target.Completed) return StaleTarget();

                target.TitleRevision = checked(target.TitleRevision + 1);
                target.CreatedTitle = target.CreatedTitle ?? target.Title;
                target.Title = (string)approved["newTitle"];
                if (!WriteJson(path, items, commit)) return AgentTools.Denied();
                return new ToolResult(ToolStatus.Success, "已修改待办标题。");
            }
        });
    }

    private static TodoItem FindApprovedTarget(List<TodoItem> items, IDictionary<string, object> approved)
    {
        var id = Guid.Parse((string)approved["targetId"]);
        var matches = items.Where(item => item.RequestId == id).ToArray();
        if (matches.Length != 1) return null;
        var target = matches[0];
        return target.Title == (string)approved["title"] && target.Date == (string)approved["date"] &&
            target.TitleRevision == (int)approved["titleRevision"] ? target : null;
    }

    private static ToolResult StaleTarget()
    {
        return new ToolResult(ToolStatus.Failed, "目标待办已变化或无法唯一确定，请重新预览。");
    }

    private static bool WriteJson(string file, object data, Func<Action, bool> commit = null)
    {
        string stage = file + ".pending";
        try
        {
            File.WriteAllText(stage, new JavaScriptSerializer().Serialize(data), new UTF8Encoding(false));
            Action publish = () => {
                if (File.Exists(file)) File.Replace(stage, file, null);
                else File.Move(stage, file);
            };
            if (commit != null) return commit(publish);
            publish();
            return true;
        }
        finally
        {
            try { if (File.Exists(stage)) File.Delete(stage); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static bool ValidItem(TodoItem item)
    {
        return item != null && item.RequestId != Guid.Empty && TodoTool.ValidTitle(item.Title) && TodoTool.ValidDate(item.Date) &&
            item.TitleRevision >= 0 && (item.TitleRevision == 0 ? item.CreatedTitle == null : TodoTool.ValidTitle(item.CreatedTitle));
    }

    private List<TodoItem> Read()
    {
        string content;
        try { content = File.ReadAllText(path); }
        catch (FileNotFoundException) { return new List<TodoItem>(); }
        var json = new JavaScriptSerializer();
        var rows = json.DeserializeObject(content) as object[];
        if (rows == null) throw new InvalidDataException("Invalid todo list.");
        var items = new List<TodoItem>();
        foreach (var row in rows)
        {
            var fields = row as IDictionary<string, object>;
            if (fields == null || fields.Any(field => !ValidStoredField(field)))
                throw new InvalidDataException("Invalid todo metadata.");
            items.Add(json.ConvertToType<TodoItem>(fields));
        }
        if (items.Any(item => !ValidItem(item)))
            throw new InvalidDataException("Invalid todo list.");
        return items;
    }

    private static bool ValidStoredField(KeyValuePair<string, object> field)
    {
        switch (field.Key.ToUpperInvariant())
        {
            case "COMPLETED": return field.Key == "Completed" && field.Value is bool;
            case "TITLEREVISION": return field.Key == "TitleRevision" && field.Value is int;
            case "CREATEDTITLE": return field.Key == "CreatedTitle" && (field.Value == null || field.Value is string);
            default: return true;
        }
    }
}

internal static class TodoTarget
{
    public static Dictionary<string, object> Snapshot(TodoItem target)
    {
        return new Dictionary<string, object> {
            { "targetId", target.RequestId.ToString("D") }, { "title", target.Title }, { "date", target.Date },
            { "titleRevision", target.TitleRevision }
        };
    }

    public static bool ValidArguments(IDictionary<string, object> args)
    {
        object id, title, date, revision;
        Guid parsed;
        return args.TryGetValue("targetId", out id) && Guid.TryParseExact(id as string, "D", out parsed) &&
            parsed != Guid.Empty && args.TryGetValue("title", out title) && TodoTool.ValidTitle(title as string) &&
            args.TryGetValue("date", out date) && TodoTool.ValidDate(date as string) &&
            args.TryGetValue("titleRevision", out revision) && revision is int && (int)revision >= 0;
    }
}

internal static class CompleteTodoTool
{
    public const string Name = "complete_todo", Question = "完成待办";

    public static bool Matches(string text)
    {
        return (text ?? "").Trim().TrimEnd('。', '？', '?') == Question;
    }

    public static AgentToolCall Preview(TodoItem target)
    {
        return new AgentToolCall(Name, TodoTarget.Snapshot(target));
    }

    public static void Register(AgentTools tools, TodoStore store)
    {
        tools.RegisterCommitWrite(ToolMetadata.CompleteTodo,
            args => args.Count == 4 && TodoTarget.ValidArguments(args), store.CompleteAsync);
    }
}

internal static class UpdateTodoTool
{
    public const string Name = "update_todo", Question = "修改待办标题";

    public static bool Matches(string text)
    {
        return (text ?? "").Trim().TrimEnd('。', '？', '?') == Question;
    }

    public static bool ValidChange(string original, string newTitle)
    {
        return TodoTool.ValidTitle(newTitle) && original != newTitle;
    }

    public static AgentToolCall Preview(TodoItem target, string newTitle)
    {
        var args = TodoTarget.Snapshot(target);
        args.Add("newTitle", newTitle);
        return new AgentToolCall(Name, args);
    }

    public static void Register(AgentTools tools, TodoStore store)
    {
        tools.RegisterCommitWrite(ToolMetadata.UpdateTodo,
            args => {
                object newTitle;
                return args.Count == 5 && TodoTarget.ValidArguments(args) && args.TryGetValue("newTitle", out newTitle) &&
                    ValidChange((string)args["title"], newTitle as string);
            }, store.UpdateTitleAsync);
    }
}

internal static class TodoListQuery
{
    public const string ToolName = "list_todos";
    public const string UserQuestion = "查看今日待办";

    public static bool Matches(string text)
    {
        switch ((text ?? "").Trim().TrimEnd('?', '？', '。'))
        {
            case UserQuestion:
            case "今天有哪些待办":
            case "今天有几条待办": return true;
            default: return false;
        }
    }

    public static void Register(AgentTools tools, TodoStore store, Func<DateTime> today)
    {
        tools.RegisterReadAsync(ToolMetadata.ListTodos,
            arguments => arguments.Count == 0, (arguments, begin) => store.ListTodayAsync(begin, today));
    }
}

internal static class TodoTool
{
    public const string Name = "create_todo";
    public const int TitleLimit = 200;
    private static readonly Regex Request = new Regex(
        @"\A(?:请|帮我|请帮我)?(?:(?:把|将)\s*(?<title>.+?)\s*(?:加入|加到|添加到|记入)\s*(?:明日|明天)(?:的)?待办|(?:添加|加入|新建)(?:明日|明天)(?:的)?待办\s*[:：]?\s*(?<title>.*?))\s*[。！!？?]*\z",
        RegexOptions.CultureInvariant | RegexOptions.Singleline);

    public static bool TryReadIntent(string text, out string title)
    {
        var match = Request.Match(text ?? "");
        title = match.Groups["title"].Value.Trim();
        if (title == "这件事" || title == "这个") title = "";
        return match.Success;
    }

    public static AgentToolCall Preview(string title, DateTime date)
    {
        return new AgentToolCall(Name, new Dictionary<string, object> {
            { "title", title.Trim() }, { "date", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) }
        });
    }

    public static void Register(AgentTools tools, TodoStore store)
    {
        tools.RegisterCommitWrite(ToolMetadata.CreateTodo,
            ValidArguments, store.CreateAsync);
    }

    public static bool ValidTitle(string title)
    {
        return !String.IsNullOrWhiteSpace(title) && title.Length <= TitleLimit && title == title.Trim() &&
            !title.Any(Char.IsControl);
    }

    public static bool ValidDate(string date)
    {
        DateTime parsed;
        return DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed);
    }

    private static bool ValidArguments(IDictionary<string, object> args)
    {
        object title, date;
        return args.Count == 2 && args.TryGetValue("title", out title) && args.TryGetValue("date", out date) &&
            ValidTitle(title as string) && ValidDate(date as string);
    }
}
