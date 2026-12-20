using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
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

internal enum ToolAccess { ReadOnly, Write }
internal enum ToolStatus { Success, Denied, UnknownTool, InvalidArguments, Failed, ResultUnknown, NoChange }

internal class ToolResult
{
    public readonly ToolStatus Status;
    public readonly string Text;

    public ToolResult(ToolStatus status, string text)
    {
        Status = status;
        Text = text;
    }
}

internal enum ToolIntent { TodayTasks, CreateTodo, ListTodos, GetFocusStatus, CompleteTodo, StartFocus, UpdateTodo, OpenUrl, OpenApp, ListDir, ReadTextFile, SearchTextFiles }

internal sealed class ToolMetadata
{
    public readonly string Name;
    public readonly string Description;
    public readonly ToolAccess Access;
    public readonly bool CanReturnResultToModel;

    internal static readonly ToolMetadata TodayTasks = new ToolMetadata(TodayTaskQuery.ToolName, "读取今天尚未完成的学习任务。", ToolAccess.ReadOnly, false);
    internal static readonly ToolMetadata FocusStatus = new ToolMetadata(FocusStatusQuery.ToolName, "读取当前专注阶段和剩余秒数。", ToolAccess.ReadOnly, false);
    internal static readonly ToolMetadata StartFocus = new ToolMetadata(StartFocusTool.Name, "预览并确认开始一轮专注。", ToolAccess.Write, false);
    internal static readonly ToolMetadata CompleteTodo = new ToolMetadata(CompleteTodoTool.Name, "预览并确认完成一条独立待办。", ToolAccess.Write, false);
    internal static readonly ToolMetadata UpdateTodo = new ToolMetadata(UpdateTodoTool.Name, "预览并确认修改一条待办的标题。", ToolAccess.Write, false);
    internal static readonly ToolMetadata ListTodos = new ToolMetadata(TodoListQuery.ToolName, "读取今天未完成的独立待办。", ToolAccess.ReadOnly, false);
    internal static readonly ToolMetadata CreateTodo = new ToolMetadata(TodoTool.Name, "预览并确认一条明日待办。", ToolAccess.Write, false);
    internal static readonly ToolMetadata OpenUrl = new ToolMetadata(LaunchPresets.OpenUrl, "预览并确认打开一条本地网页预设。", ToolAccess.Write, false);
    internal static readonly ToolMetadata OpenApp = new ToolMetadata(LaunchPresets.OpenApp, "预览并确认打开一条本地应用预设。", ToolAccess.Write, false);
    internal static readonly ToolMetadata ListDir = new ToolMetadata(FileTools.ListDir, "列出从本地白名单选择的当前目录。", ToolAccess.ReadOnly, false);
    internal static readonly ToolMetadata ReadTextFile = new ToolMetadata(FileTools.ReadText, "预览从本地白名单目录选择的文本文件。", ToolAccess.ReadOnly, false);
    internal static readonly ToolMetadata SearchTextFiles = new ToolMetadata(FileSearchEngine.ToolName, "在本地白名单目录内按关键字搜索文本文件。", ToolAccess.ReadOnly, false);
    private static readonly ToolMetadata[] builtIn = { TodayTasks, FocusStatus, StartFocus, CompleteTodo, UpdateTodo, ListTodos, CreateTodo, OpenUrl, OpenApp, ListDir, ReadTextFile, SearchTextFiles };
    internal static bool IsBuiltIn(ToolMetadata item) { return Array.IndexOf(builtIn, item) >= 0; }

    public ToolMetadata(string name, string description, ToolAccess access, bool canReturnResultToModel)
    {
        Name = name;
        Description = description;
        Access = access;
        CanReturnResultToModel = canReturnResultToModel;
    }
}

internal sealed class AgentTools
{
    private sealed class Registration
    {
        public ToolMetadata Metadata;
        public Func<IDictionary<string, object>, bool> Validate;
        public Func<Guid, IDictionary<string, object>, Func<bool>, Task<ToolResult>> RunAsync;
        public Func<Guid, IDictionary<string, object>, Func<bool>, Func<Action, bool>, Task<ToolResult>> CommitWrite;
        public bool Enabled = true;
        public int EnableVersion;
    }

    public sealed class Request
    {
        internal readonly AgentTools Owner;
        internal readonly ToolIntent Intent;
        internal readonly int PersonaVersion, EnableVersion;
        internal readonly string ToolName, PersonaId;
        internal readonly bool RequiresProposal;
        internal bool ProposalAccepted;
        public readonly Guid RequestId;
        public readonly string IntentText;
        public readonly ReadOnlyCollection<ToolMetadata> Catalog;

        internal Request(AgentTools owner, ToolIntent intent, Guid requestId, string toolName, string intentText,
            string personaId, int personaVersion, int enableVersion, bool requiresProposal, ToolMetadata[] catalog)
        {
            Owner = owner;
            Intent = intent;
            RequestId = requestId;
            ToolName = toolName;
            IntentText = intentText;
            PersonaId = personaId;
            PersonaVersion = personaVersion;
            EnableVersion = enableVersion;
            RequiresProposal = requiresProposal;
            Catalog = Array.AsReadOnly(catalog);
        }
    }

    private readonly object gate = new object();
    private readonly Dictionary<string, Registration> tools = new Dictionary<string, Registration>(StringComparer.Ordinal);
    private readonly Func<string> personaId;
    private readonly Func<int> personaVersion;
    private readonly AgentAudit audit;

    public AgentTools(Func<string> personaId, Func<int> personaVersion, AgentAudit audit = null)
    {
        this.personaId = personaId;
        this.personaVersion = personaVersion;
        this.audit = audit;
    }

    public void RegisterRead(ToolMetadata metadata, Func<IDictionary<string, object>, bool> validate,
        Func<IDictionary<string, object>, ToolResult> read)
    {
        RegisterReadAsync(metadata, validate, (args, begin) => Task.FromResult(begin() ? read(args) : Denied()));
    }

    public void RegisterReadAsync(ToolMetadata metadata, Func<IDictionary<string, object>, bool> validate,
        Func<IDictionary<string, object>, Func<bool>, Task<ToolResult>> read)
    {
        if (metadata.Access != ToolAccess.ReadOnly) throw new ArgumentException("Read-only metadata required.");
        Register(metadata, validate, (id, args, begin) => read(args, begin));
    }

    public void RegisterWrite(ToolMetadata metadata, Func<IDictionary<string, object>, bool> validate,
        Func<Guid, IDictionary<string, object>, Func<bool>, Task<ToolResult>> write)
    {
        if (metadata.Access != ToolAccess.Write) throw new ArgumentException("Write metadata required.");
        Register(metadata, validate, write);
    }

    internal void RegisterCommitWrite(ToolMetadata metadata, Func<IDictionary<string, object>, bool> validate,
        Func<Guid, IDictionary<string, object>, Func<bool>, Func<Action, bool>, Task<ToolResult>> write)
    {
        if (metadata.Access != ToolAccess.Write) throw new ArgumentException("Write metadata required.");
        lock (gate)
        {
            Register(metadata, validate, null);
            tools[metadata.Name].CommitWrite = write;
        }
    }

    private void Register(ToolMetadata metadata, Func<IDictionary<string, object>, bool> validate,
        Func<Guid, IDictionary<string, object>, Func<bool>, Task<ToolResult>> run)
    {
        if (!Regex.IsMatch(metadata.Name, @"\A[a-z][a-z0-9_]{0,49}\z"))
            throw new ArgumentException("Invalid tool name.");
        lock (gate) tools.Add(metadata.Name, new Registration { Metadata = metadata, Validate = validate, RunAsync = run });
    }

    public Request BeginRequest(ToolIntent intent, bool requiresProposal = false, Guid? requestId = null)
    {
        string name, text;
        ResolveIntent(intent, out name, out text);
        lock (gate)
        {
            Registration tool;
            tools.TryGetValue(name, out tool);
            var catalog = !suspended && tool != null && tool.Enabled ? new[] { tool.Metadata } : new ToolMetadata[0];
            return new Request(this, intent, requestId ?? Guid.NewGuid(), name, text, personaId(), personaVersion(),
                tool == null ? -1 : tool.EnableVersion, requiresProposal, catalog);
        }
    }

    internal static bool IsFixedIntent(Request request)
    {
        string name, text;
        ResolveIntent(request.Intent, out name, out text);
        return name == request.ToolName && text == request.IntentText;
    }

    private static void ResolveIntent(ToolIntent intent, out string name, out string text)
    {
        switch (intent)
        {
            case ToolIntent.ListDir:
                name = FileTools.ListDir;
                text = FileTools.ListIntent;
                break;
            case ToolIntent.ReadTextFile:
                name = FileTools.ReadText;
                text = FileTools.ReadIntent;
                break;
            case ToolIntent.SearchTextFiles:
                name = FileSearchEngine.ToolName;
                text = FileSearchEngine.SearchIntent;
                break;
            case ToolIntent.OpenUrl:
                name = LaunchPresets.OpenUrl;
                text = LaunchPresets.UrlIntent;
                break;
            case ToolIntent.OpenApp:
                name = LaunchPresets.OpenApp;
                text = LaunchPresets.AppIntent;
                break;
            case ToolIntent.TodayTasks:
                name = TodayTaskQuery.ToolName;
                text = TodayTaskQuery.UserQuestion;
                break;
            case ToolIntent.UpdateTodo:
                name = UpdateTodoTool.Name;
                text = UpdateTodoTool.Question;
                break;
            case ToolIntent.CompleteTodo:
                name = CompleteTodoTool.Name;
                text = CompleteTodoTool.Question;
                break;
            case ToolIntent.CreateTodo:
                name = TodoTool.Name;
                text = "添加一条明日待办";
                break;
            case ToolIntent.ListTodos:
                name = TodoListQuery.ToolName;
                text = TodoListQuery.UserQuestion;
                break;
            case ToolIntent.StartFocus:
                name = StartFocusTool.Name;
                text = StartFocusTool.Question;
                break;
            case ToolIntent.GetFocusStatus:
                name = FocusStatusQuery.ToolName;
                text = FocusStatusQuery.UserQuestion;
                break;
            default: throw new ArgumentOutOfRangeException("intent");
        }
    }

    private bool suspended;
    internal void Suspend(bool value)
    {
        lock (gate)
        {
            suspended = value;
            foreach (var tool in tools.Values) tool.EnableVersion++;
        }
    }

    public void ChangePersonaVersion(Action update)
    {
        lock (gate) update();
    }

    public bool SetEnabled(string name, bool enabled)
    {
        lock (gate)
        {
            Registration tool;
            if (!tools.TryGetValue(name, out tool)) return false;
            if (tool.Enabled != enabled)
            {
                tool.Enabled = enabled;
                tool.EnableVersion++;
            }
            return true;
        }
    }

    public ToolResult ValidateProposal(Request request, AgentToolCall proposal)
    {
        lock (gate)
        {
            Registration tool;
            var error = CheckTool(request, proposal, out tool);
            if (request != null && request.Owner == this) request.ProposalAccepted = false;
            if (error == null && (proposal.Arguments == null || proposal.Arguments.Count != 0))
                error = InvalidArguments();
            if (error != null) return Reject(request, tool, error);
            request.ProposalAccepted = true;
            return null;
        }
    }

    internal bool CurrentPersona(Request request)
    {
        lock (gate) return request.Owner == this && request.PersonaId == personaId() &&
            request.PersonaVersion == personaVersion();
    }

    public bool TryPresent(Request request, ToolAccess access, Action present)
    {
        lock (gate)
        {
            Registration tool;
            if (request == null || request.Owner != this || !tools.TryGetValue(request.ToolName, out tool) ||
                tool.Metadata.Access != access || !IsCurrent(request, tool)) return false;

            // Keep permission checking and UI publication together.
            present();
            return true;
        }
    }

    public Task<ToolResult> ExecuteAsync(Request request, AgentToolCall call, ToolApproval.Grant grant = null)
    {
        return ExecuteAsync(request, call, grant, null);
    }

    internal async Task<ToolResult> ExecuteAsync(Request request, AgentToolCall call, ToolApproval.Grant grant,
        Action appLaunchStarted, Func<bool> allowRead = null)
    {
        Registration tool;
        AgentToolCall approved;
        lock (gate)
        {
            var error = CheckTool(request, call, out tool);
            if (error == null && request.RequiresProposal && !request.ProposalAccepted) error = Denied();
            if (error != null) return Reject(request, tool, error);
            if (call.Arguments == null || !tool.Validate(call.Arguments)) return Reject(request, tool, InvalidArguments());
            approved = tool.Metadata.Access == ToolAccess.ReadOnly ? call :
                grant == null ? null : grant.Match(request.RequestId, call);
            if (approved == null) return Reject(request, tool, Denied());
            if (!tool.Validate(approved.Arguments)) return Reject(request, tool, InvalidArguments());
        }

        bool began = false;
        Func<bool> tryBegin = delegate {
            lock (gate)
            {
                if (began || !IsCurrent(request, tool) || (allowRead != null && !allowRead()) ||
                    (request.RequiresProposal && !request.ProposalAccepted) ||
                    (tool.Metadata.Access == ToolAccess.Write && !grant.Consume())) return false;
                began = true;
            }
            if (request.Intent == ToolIntent.OpenApp && appLaunchStarted != null) appLaunchStarted();
            return true;
        };

        ToolResult result;
        AgentAuditOutcome outcome;
        try
        {
            bool committed = false;
            Func<Action, bool> commit = publish => {
                lock (gate)
                {
                    if (!began || committed || !IsCurrent(request, tool)) return false;
                    committed = true;
                    return grant.Publish(publish);
                }
            };
            result = await (tool.CommitWrite == null
                ? tool.RunAsync(request.RequestId, approved.Arguments, tryBegin)
                : tool.CommitWrite(request.RequestId, approved.Arguments, tryBegin, commit)).ConfigureAwait(false);
            outcome = result.Status == ToolStatus.Success ? AgentAuditOutcome.Success : AgentAuditOutcome.Failed;
        }
        catch (OperationCanceledException)
        {
            result = began ? new ToolResult(appLaunchStarted != null && request.Intent == ToolIntent.OpenApp
                ? ToolStatus.ResultUnknown : ToolStatus.Failed, "工具执行中断，结果未知。") : Denied();
            outcome = began ? AgentAuditOutcome.InterruptedUnknown : AgentAuditOutcome.Failed;
        }
        catch (Exception)
        {
            result = began && appLaunchStarted != null && request.Intent == ToolIntent.OpenApp
                ? new ToolResult(ToolStatus.ResultUnknown, "无法确认系统调用结果。")
                : new ToolResult(ToolStatus.Failed, "工具执行失败。");
            outcome = AgentAuditOutcome.Failed;
        }

        if (audit != null)
            audit.Record(tool.Metadata, request.RequestId, began
                ? (tool.Metadata.Access == ToolAccess.ReadOnly ? AgentAuditDecision.LocalIntent : AgentAuditDecision.Confirmed)
                : AgentAuditDecision.Denied, outcome);
        return result;
    }

    public ToolResult Reject(Request request)
    {
        lock (gate)
        {
            Registration tool = null;
            if (request != null && request.Owner == this) tools.TryGetValue(request.ToolName, out tool);
            return Reject(request, tool, Denied());
        }
    }

    private ToolResult CheckTool(Request request, AgentToolCall call, out Registration tool)
    {
        tool = null;
        if (request == null || request.Owner != this) return Denied();
        if (call == null || String.IsNullOrEmpty(call.Name) || !tools.TryGetValue(call.Name, out tool))
            return new ToolResult(ToolStatus.UnknownTool, "请求了未注册的工具，操作没有执行。");
        if (call.Name != request.ToolName || !IsCurrent(request, tool)) return Denied();
        return null;
    }

    private bool IsCurrent(Request request, Registration tool)
    {
        return !suspended && request.PersonaId == personaId() && request.PersonaVersion == personaVersion() && tool.Enabled &&
            request.EnableVersion == tool.EnableVersion && request.Catalog.Contains(tool.Metadata);
    }

    private ToolResult Reject(Request request, Registration tool, ToolResult result)
    {
        if (audit != null && request != null && request.Owner == this)
            audit.Record(tool == null ? null : tool.Metadata, request.RequestId, AgentAuditDecision.Denied, AgentAuditOutcome.Failed);
        return result;
    }

    internal static ToolResult Denied()
    {
        return new ToolResult(ToolStatus.Denied, "这次互动没有该工具的执行授权。");
    }

    private static ToolResult InvalidArguments()
    {
        return new ToolResult(ToolStatus.InvalidArguments, "工具参数无效，操作没有执行。");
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
        tools.RegisterRead(ToolMetadata.TodayTasks,
            arguments => arguments.Count == 0, arguments => read());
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

internal enum FocusState { Idle, Focusing, Break, PausedFocus, PausedBreak }

internal static class FocusStatusQuery
{
    public const string ToolName = "get_focus_status";
    public const string UserQuestion = "查看专注状态";

    public static bool Matches(string text)
    {
        switch ((text ?? "").Trim().TrimEnd('?', '？', '。'))
        {
            case UserQuestion:
            case "现在是什么专注状态":
            case "番茄钟还剩多久": return true;
            default: return false;
        }
    }

    public static void Register(AgentTools tools, Func<ToolResult> read)
    {
        tools.RegisterRead(ToolMetadata.FocusStatus,
            arguments => arguments.Count == 0, arguments => read());
    }

    internal sealed class LocalResult : ToolResult
    {
        internal readonly bool Idle;

        internal LocalResult(FocusState state, string text) : base(ToolStatus.Success, text)
        {
            Idle = state == FocusState.Idle;
        }
    }

    public sealed class Snapshot
    {
        public readonly FocusState State;
        public readonly int RemainingSeconds;

        public Snapshot(FocusState state, int remainingSeconds)
        {
            State = state;
            RemainingSeconds = remainingSeconds;
        }

        public ToolResult ToLocalResult()
        {
            string label;
            switch (State)
            {
                case FocusState.Focusing: label = "专注中"; break;
                case FocusState.Break: label = "休息中"; break;
                case FocusState.PausedFocus: label = "专注已暂停"; break;
                case FocusState.PausedBreak: label = "休息已暂停"; break;
                case FocusState.Idle: label = "空闲"; break;
                default: return new ToolResult(ToolStatus.ResultUnknown, "专注状态未知。");
            }
            return new LocalResult(State, label + " · 剩余 " + RemainingSeconds + " 秒");
        }
    }

    public static Snapshot Read(DateTime utc, DateTime until, int pausedSeconds, bool breakTime)
    {
        if (pausedSeconds > 0)
            return new Snapshot(breakTime ? FocusState.PausedBreak : FocusState.PausedFocus, pausedSeconds);
        if (until == DateTime.MinValue) return new Snapshot(FocusState.Idle, 0);
        int remaining = Math.Max(0, (int)Math.Ceiling((until - utc).TotalSeconds));
        return new Snapshot(breakTime ? FocusState.Break : FocusState.Focusing, remaining);
    }
}

internal static class StartFocusTool
{
    public const string Name = "start_focus", Question = "开始专注";
    public const int DefaultMinutes = 25;
    public static readonly ReadOnlyCollection<int> Durations = Array.AsReadOnly(new[] { 15, DefaultMinutes, 45 });

    public static bool Matches(string text)
    {
        return (text ?? "").Trim().TrimEnd('。', '？', '?') == Question;
    }

    public static AgentToolCall Preview(int minutes, int stateVersion)
    {
        return new AgentToolCall(Name, new Dictionary<string, object> {
            { "minutes", minutes }, { "stateVersion", stateVersion }
        });
    }

    public static void Register(AgentTools tools, Func<int, int, Func<bool>, Task<ToolResult>> start)
    {
        tools.RegisterWrite(ToolMetadata.StartFocus,
            args => {
                object minutes, version;
                return args.Count == 2 && args.TryGetValue("minutes", out minutes) && minutes is int &&
                    Durations.Contains((int)minutes) && args.TryGetValue("stateVersion", out version) && version is int;
            }, (id, args, begin) => start((int)args["minutes"], (int)args["stateVersion"], begin));
    }
}
