using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

public sealed class TodoItem
{
    public Guid RequestId { get; set; }
    public string Title { get; set; }
    public string Date { get; set; }
}

internal sealed class TodoStore
{
    private readonly string path;
    private readonly object gate = new object();

    public TodoStore(string directory)
    {
        path = Path.Combine(directory, "todos.json");
    }

    public Task<TodoItem[]> ListAsync()
    {
        return Task.Run(() => { lock (gate) return Read().ToArray(); });
    }

    public Task<ToolResult> CreateAsync(Guid requestId, string title, string date)
    {
        return Task.Run(delegate {
            lock (gate)
            {
                string stage = path + ".pending";
                try
                {
                    var items = Read();
                    var existing = items.FirstOrDefault(item => item.RequestId == requestId);
                    if (existing != null)
                        return existing.Title == title && existing.Date == date
                            ? new ToolResult(ToolStatus.Success, "这条待办已保存。")
                            : new ToolResult(ToolStatus.Failed, "保存失败，当前请求编号已用于其他内容。");

                    items.Add(new TodoItem { RequestId = requestId, Title = title, Date = date });
                    File.WriteAllText(stage, new JavaScriptSerializer().Serialize(items), new UTF8Encoding(false));
                    if (File.Exists(path)) File.Replace(stage, path, null);
                    else File.Move(stage, path);
                    return new ToolResult(ToolStatus.Success, "已保存待办（" + date + "）。");
                }
                catch (Exception)
                {
                    return new ToolResult(ToolStatus.Failed, "待办保存失败，请检查存储权限或稍后重试。");
                }
                finally
                {
                    try { if (File.Exists(stage)) File.Delete(stage); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        });
    }

    private List<TodoItem> Read()
    {
        string content;
        try { content = File.ReadAllText(path); }
        catch (FileNotFoundException) { return new List<TodoItem>(); }
        var items = new JavaScriptSerializer().Deserialize<List<TodoItem>>(content);
        if (items == null || items.Any(item => item == null || item.RequestId == Guid.Empty ||
            !TodoTool.ValidTitle(item.Title) || !TodoTool.ValidDate(item.Date)))
            throw new InvalidDataException("Invalid todo list.");
        return items;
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
        tools.RegisterWrite(Name, ValidArguments, (id, args) => store.CreateAsync(id, (string)args["title"], (string)args["date"]));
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
