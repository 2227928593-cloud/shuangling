using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Xml;
using System.Xml.Linq;

internal sealed class AgentToolCall
{
    public readonly string Name;
    public readonly IDictionary<string, object> Arguments;

    public AgentToolCall(string name, IDictionary<string, object> arguments)
    {
        Name = name;
        Arguments = arguments;
    }

    public static AgentToolCall Parse(string raw)
    {
        if (String.IsNullOrWhiteSpace(raw) || raw.Length > 20000) throw new FormatException("invalid_tool_call");
        try
        {
            using (var reader = JsonReaderWriterFactory.CreateJsonReader(Encoding.UTF8.GetBytes(raw), XmlDictionaryReaderQuotas.Max))
            {
                var root = XElement.Load(reader);
                if ((string)root.Attribute("type") != "object" || root.Elements().Count() != 2)
                    throw new FormatException("invalid_tool_call");
            }
            var fields = new JavaScriptSerializer().DeserializeObject(raw) as IDictionary<string, object>;
            object name, value;
            if (fields == null || !fields.TryGetValue("name", out name) || !(name is string) ||
                String.IsNullOrWhiteSpace((string)name) || !fields.TryGetValue("arguments", out value) ||
                !(value is IDictionary<string, object>)) throw new FormatException("invalid_tool_call");
            return new AgentToolCall((string)name, (IDictionary<string, object>)value);
        }
        catch (XmlException error) { throw new FormatException("invalid_tool_call", error); }
        catch (ArgumentException error) { throw new FormatException("invalid_tool_call", error); }
        catch (InvalidOperationException error) { throw new FormatException("invalid_tool_call", error); }
    }
}

internal enum ToolAccess { ReadOnly }
internal enum ToolStatus { Success, Denied, UnknownTool, InvalidArguments }

internal sealed class ToolResult
{
    public readonly ToolStatus Status;
    public readonly string Text;

    public ToolResult(ToolStatus status, string text)
    {
        Status = status;
        Text = text;
    }
}

internal sealed class AgentTools
{
    private sealed class Registration
    {
        public ToolAccess Access;
        public Func<IDictionary<string, object>, bool> Validate;
        public Func<IDictionary<string, object>, ToolResult> Execute;
    }

    private readonly Dictionary<string, Registration> tools = new Dictionary<string, Registration>(StringComparer.Ordinal);

    public void Register(string name, ToolAccess access, Func<IDictionary<string, object>, bool> validate,
        Func<IDictionary<string, object>, ToolResult> execute)
    {
        tools.Add(name, new Registration { Access = access, Validate = validate, Execute = execute });
    }

    public ToolResult Execute(AgentToolCall call, string authorizedTool, ToolAccess allowedAccess)
    {
        if (String.IsNullOrEmpty(authorizedTool))
            return new ToolResult(ToolStatus.Denied, "这次互动没有查询工具的授权。");
        Registration tool;
        if (call == null || String.IsNullOrEmpty(call.Name) || !tools.TryGetValue(call.Name, out tool))
            return new ToolResult(ToolStatus.UnknownTool, "模型请求了未注册的工具，已跳过。");
        if (tool.Access != allowedAccess || call.Name != authorizedTool)
            return new ToolResult(ToolStatus.Denied, "这次查询未授权使用该工具。");
        if (call.Arguments == null || !tool.Validate(call.Arguments))
            return new ToolResult(ToolStatus.InvalidArguments, "工具参数无效，查询没有执行。");
        return tool.Execute(call.Arguments);
    }
}

internal static class TodayTaskQuery
{
    public const string ToolName = "get_today_tasks";
    public const string UserQuestion = "今天还有哪些学习任务没完成";
    private static readonly Regex Query = new Regex(
        @"\A(?:请|帮我|请帮我)?(?:查(?:询)?(?:一下)?|看看|告诉我)?今天(?:的)?(?:(?:还)?有(?:哪些|什么)(?:学习)?任务(?:还)?(?:没|未)完成|(?:的)?(?:学习)?任务(?:有)?哪些(?:还)?(?:没|未)完成|(?:还)?有(?:哪些|什么)(?:没|未)完成的(?:学习)?任务)(?:吗|呢)?[？?。！!]*\z",
        RegexOptions.CultureInvariant);

    public static bool Matches(string text)
    {
        return !String.IsNullOrEmpty(text) && Query.IsMatch(Regex.Replace(text, @"\s+", ""));
    }

    public static void Register(AgentTools tools, Func<ToolResult> read)
    {
        tools.Register(ToolName, ToolAccess.ReadOnly, arguments => arguments.Count == 0, arguments => read());
    }

    public static AgentToolCall LocalCall()
    {
        return new AgentToolCall(ToolName, new Dictionary<string, object>());
    }

    public static ToolResult Read(DateTime today, string savedDay, IEnumerable<DayTask> tasks)
    {
        if (savedDay != today.ToString("yyyy-MM-dd") || tasks == null)
            return new ToolResult(ToolStatus.Success, "今天还没有学习任务数据。");

        var entries = tasks.Where(task => task != null && !String.IsNullOrWhiteSpace(task.Text)).ToArray();
        if (entries.Length == 0) return new ToolResult(ToolStatus.Success, "今天还没有学习任务数据。");
        var remaining = entries.Where(task => !task.Done).Select(task => "• " + task.Text).ToArray();
        return new ToolResult(ToolStatus.Success, remaining.Length == 0 ? "今天的学习任务已全部完成。" :
            "今天尚未完成的学习任务\n" + String.Join("\n", remaining));
    }
}

public sealed class DayTask
{
    public string Text { get; set; }
    public bool Done { get; set; }
}
