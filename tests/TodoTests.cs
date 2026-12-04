using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

internal static class TodoTests
{
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
    }

    public static int Main()
    {
        var root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "shuangling-todo-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Verify(root).GetAwaiter().GetResult();
            Directory.Delete(Path.Combine(root, "todos.json"));
            Recovery(root).GetAwaiter().GetResult();
            Console.WriteLine("PASS: local approval, immutable date and params, rejection, idempotency, independent store, failure and draft recovery");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        finally
        {
            var path = Path.Combine(root, "todos.json");
            if (Directory.Exists(path)) Directory.Delete(path);
            foreach (var file in Directory.GetFiles(root)) File.Delete(file);
            Directory.Delete(root);
        }
    }

    private static async Task Recovery(string root)
    {
        const string persona = "preset-cute", otherPersona = "preset-energy";
        string legacy = Path.Combine(root, "todo-draft.json");
        File.WriteAllText(legacy, "legacy unbound draft");
        var original = new TodoStore(root);
        Check(await original.LoadDraftAsync(persona) == null && File.ReadAllText(legacy) == "legacy unbound draft",
            "unowned legacy draft is preserved without assigning it to a persona");
        var draft = new TodoItem { RequestId = Guid.NewGuid(), Title = "旧内容", Date = "2026-12-04" };
        var first = original.SaveDraftAsync(persona, draft);
        var updated = new TodoItem { RequestId = draft.RequestId, Title = "最后一次编辑", Date = draft.Date };
        var last = original.SaveDraftAsync(persona, updated);
        Check(await first && await last, "draft writes finish");
        var reopened = new TodoStore(root);
        Check(await reopened.LoadDraftAsync(otherPersona) == null, "switching persona cannot read the first draft");
        var other = new TodoItem { RequestId = Guid.NewGuid(), Title = "第二人格", Date = draft.Date };
        Check(await reopened.SaveDraftAsync(otherPersona, other), "other persona can create its own draft");
        var restored = await reopened.LoadDraftAsync(persona);
        Check(restored.RequestId == draft.RequestId && restored.Title == updated.Title && restored.Date == draft.Date &&
            (await reopened.ListAsync()).Length == 0, "latest draft resumes without writing a todo");
        var tools = new AgentTools();
        TodoTool.Register(tools, reopened);
        var approval = new ToolApproval(restored.RequestId);
        var call = TodoTool.Preview(restored.Title, DateTime.ParseExact(restored.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture));
        approval.Update(call);
        Check((await tools.ExecuteWriteAsync(restored.RequestId, call, null)).Status == ToolStatus.Denied, "restart restores no approval");
        Check((await tools.ExecuteWriteAsync(restored.RequestId, call, approval.Confirm())).Status == ToolStatus.Success,
            "explicitly confirming the restored preview writes one record");
        reopened = new TodoStore(root);
        Check(await reopened.LoadDraftAsync(persona) == null && (await reopened.ListAsync()).Length == 1,
            "restart after commit but before draft cleanup never asks to replay the write");
        draft.RequestId = Guid.NewGuid();
        Check(await reopened.SaveDraftAsync(persona, draft) && await reopened.SaveDraftAsync(persona, null) &&
            await new TodoStore(root).LoadDraftAsync(persona) == null, "discarded draft does not return");
        Check((await reopened.LoadDraftAsync(otherPersona)).RequestId == other.RequestId,
            "committing or clearing one persona leaves the other intact");
    }


    private static async Task Verify(string root)
    {
        var file = Path.Combine(root, "todos.json");
        var store = new TodoStore(root);
        var tools = new AgentTools();
        TodoTool.Register(tools, store);
        var tomorrow = new DateTime(2026, 12, 4);
        string date = tomorrow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var original = TodoTool.Preview("复习 WPF", tomorrow);
        var edited = TodoTool.Preview("复习 C#", tomorrow);
        var session = new ToolApproval();
        session.Update(original);

        string title;
        Check(TodoTool.TryReadIntent("把复习 WPF 加入明日待办", out title) && title == "复习 WPF" &&
            TodoTool.TryReadIntent("把这件事加入明日待办", out title) && title == "" &&
            !TodoTool.TryReadIntent("不要把复习加入明日待办", out title), "explicit commands only");
        Check(!File.Exists(file) && (await store.ListAsync()).Length == 0, "preview and empty list do not create storage");
        Check((await tools.ExecuteWriteAsync(session.RequestId, original, null)).Status == ToolStatus.Denied &&
            tools.Execute(original, TodoTool.Name, ToolAccess.ReadOnly).Status == ToolStatus.Denied &&
            tools.Execute(original, TodoTool.Name, ToolAccess.Write).Status == ToolStatus.Denied, "write cannot bypass approval through either entry");
        var unknown = new AgentToolCall("unknown", new Dictionary<string, object>());
        var bad = new AgentToolCall(TodoTool.Name, new Dictionary<string, object> { { "title", "Test" }, { "date", "2026-02-30" } });
        Check((await tools.ExecuteWriteAsync(session.RequestId, unknown, null)).Status == ToolStatus.UnknownTool &&
            (await tools.ExecuteWriteAsync(session.RequestId, bad, null)).Status == ToolStatus.InvalidArguments, "unknown tools and illegal dates rejected");

        var stale = session.Confirm();
        session.Update(edited);
        Check((await tools.ExecuteWriteAsync(session.RequestId, original, stale)).Status == ToolStatus.Denied, "editing invalidates previous confirmation");
        var cancel = session.Confirm();
        session.Update(null);
        Check((await tools.ExecuteWriteAsync(session.RequestId, edited, cancel)).Status == ToolStatus.Denied && !File.Exists(file),
            "cancelling or closing invalidates confirmation without writing");

        session.Update(edited);
        var grant = session.Confirm();
        Check((await tools.ExecuteWriteAsync(Guid.NewGuid(), edited, grant)).Status == ToolStatus.Denied, "approval bound to request ID");
        Check((await tools.ExecuteWriteAsync(session.RequestId, original, grant)).Status == ToolStatus.Denied, "approval bound to title");
        var afterMidnight = TodoTool.Preview("复习 C#", tomorrow.AddDays(1));
        Check((await tools.ExecuteWriteAsync(session.RequestId, afterMidnight, grant)).Status == ToolStatus.Denied, "approval bound to fixed date");
        var first = tools.ExecuteWriteAsync(session.RequestId, edited, grant);
        var doubleClick = tools.ExecuteWriteAsync(session.RequestId, edited, grant);
        Check((await first).Status == ToolStatus.Success && (await doubleClick).Status == ToolStatus.Denied, "approval is single-use");
        var retry = session.Confirm();
        Check((await tools.ExecuteWriteAsync(session.RequestId, edited, retry)).Status == ToolStatus.Success, "same request can be retried idempotently");
        var other = new TodoStore(root);
        var items = await other.ListAsync();
        Check(items.Length == 1 && items[0].RequestId == session.RequestId && items[0].Title == "复习 C#" && items[0].Date == date,
            "restart keeps one row and the originally confirmed actual date");
        Check((await other.CreateAsync(session.RequestId, "different", date)).Status == ToolStatus.Failed, "same request ID refuses different content");

        var companion = Path.Combine(root, "companion.json");
        File.WriteAllText(companion, "{\"Tasks\":[]}");
        Check((await other.ListAsync()).Length == 1, "regenerating companion tasks does not trip todo storage");
        var second = new ToolApproval();
        second.Update(original);
        Check((await tools.ExecuteWriteAsync(second.RequestId, original, second.Confirm())).Status == ToolStatus.Success &&
            (await other.ListAsync()).Length == 2, "new request can atomically replace the existing list");
        string saved = File.ReadAllText(file);
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var blocked = new ToolApproval();
            blocked.Update(original);
            Check((await tools.ExecuteWriteAsync(blocked.RequestId, original, blocked.Confirm())).Status == ToolStatus.Failed,
                "failure to commit the replacement is reported");
        }
        Check(File.ReadAllText(file) == saved && !File.Exists(file + ".pending"), "failed replacement preserves committed list");

        File.WriteAllText(file, "invalid data");
        var failed = new ToolApproval();
        failed.Update(original);
        Check((await tools.ExecuteWriteAsync(failed.RequestId, original, failed.Confirm())).Status == ToolStatus.Failed &&
            File.ReadAllText(file) == "invalid data", "read failure preserves file and does not report success");
        File.Delete(file);
        Directory.CreateDirectory(file);
        Check((await tools.ExecuteWriteAsync(failed.RequestId, original, failed.Confirm())).Status == ToolStatus.Failed,
            "filesystem failure does not report success");
    }
}
