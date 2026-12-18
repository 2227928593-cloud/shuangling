using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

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
            AuditCases(root).GetAwaiter().GetResult();
            RecheckAtStorage(root).GetAwaiter().GetResult();
            ListToday(root).GetAwaiter().GetResult();
            CompleteTodo(root).GetAwaiter().GetResult();
            UpdateTodo(root).GetAwaiter().GetResult();
            Console.WriteLine("PASS: local approval, immutable date and params, rejection, idempotency, independent store, failure, draft recovery, final authorization recheck and audit");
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

    private static async Task RecheckAtStorage(string root)
    {
        var store = new TodoStore(root);
        var log = new AgentAudit(root);
        var file = Path.Combine(root, "todos.json");
        string original = File.ReadAllText(file);
        int personalityVersion = 0;
        var tools = new AgentTools(() => "test-persona", () => personalityVersion, log);
        TodoTool.Register(tools, store);
        var gate = typeof(TodoStore).GetField("gate", System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic).GetValue(store);
        var date = new DateTime(2026, 12, 4);

        for (int scenario = 0; scenario < 3; scenario++)
        {
            var request = tools.BeginRequest(ToolIntent.CreateTodo);
            var call = TodoTool.Preview("blocked", date);
            var approval = new ToolApproval(request.RequestId);
            approval.Update(call);
            Task<ToolResult> pending;
            lock (gate)
            {
                pending = tools.ExecuteAsync(request, call, approval.Confirm());
                Check(!pending.IsCompleted, "approved write is waiting for the actual storage lock");
                switch (scenario)
                {
                    case 0:
                        tools.ChangePersonaVersion(() => personalityVersion++);
                        tools.ChangePersonaVersion(() => personalityVersion++);
                        break;
                    case 1:
                        tools.SetEnabled(TodoTool.Name, false);
                        tools.SetEnabled(TodoTool.Name, true);
                        break;
                    case 2:
                        approval.Revoke();
                        break;
                }
            }
            Check((await pending).Status == ToolStatus.Denied && File.ReadAllText(file) == original,
                "revocation, personality version or disable/enable blocks commit after approval: " + scenario);
        }

        var stale = tools.BeginRequest(ToolIntent.CreateTodo);
        var staleCall = TodoTool.Preview("halted", date);
        var staleApproval = new ToolApproval(stale.RequestId);
        staleApproval.Update(staleCall);
        tools.Suspend(true);
        Check(tools.BeginRequest(ToolIntent.CreateTodo).Catalog.Count == 0, "halted tools unavailable");
        tools.Suspend(false);
        Check((await tools.ExecuteAsync(stale, staleCall, staleApproval.Confirm())).Status == ToolStatus.Denied,
            "halt invalidates pending authorizations after resume");

        var staged = new AgentTools(() => "test-persona", () => personalityVersion);
        var stagedRequest = new ToolApproval();
        var stagedCall = TodoTool.Preview("revoked before publish", date);
        stagedRequest.Update(stagedCall);
        staged.RegisterCommitWrite(ToolMetadata.CreateTodo, args => true, (id, args, begin, publish) =>
            store.CreateAsync(id, args, begin, action => {
                stagedRequest.Revoke();
                return publish(action);
            }));
        var refused = await staged.ExecuteAsync(staged.BeginRequest(ToolIntent.CreateTodo, false, stagedRequest.RequestId),
            stagedCall, stagedRequest.Confirm());
        Check(refused.Status == ToolStatus.Denied && File.ReadAllText(file) == original && !File.Exists(file + ".pending"),
            "revoke after staging prevents publication");

        // U-011: CompleteTodo & UpdateTodo before-publish invalidation + after-publish non-rollback
        var existingRow = (await store.ListAsync())[0];
        foreach (int kind in new[] { 0, 1 })
        {
            for (int mode = 0; mode < 3; mode++)
            {
                int v = 0;
                var u11Tools = new AgentTools(() => "test-persona", () => v);
                var reqApproval = new ToolApproval();
                AgentToolCall u11Call = kind == 0 ? CompleteTodoTool.Preview(existingRow) : UpdateTodoTool.Preview(existingRow, "改名失败-" + mode);
                reqApproval.Update(u11Call);
                if (kind == 0)
                {
                    u11Tools.RegisterCommitWrite(ToolMetadata.CompleteTodo, args => true, (id, args, begin, publish) =>
                        store.CompleteAsync(id, args, begin, action => {
                            if (mode == 0) reqApproval.Revoke();
                            else if (mode == 1) u11Tools.ChangePersonaVersion(() => v++);
                            else { u11Tools.SetEnabled(CompleteTodoTool.Name, false); u11Tools.SetEnabled(CompleteTodoTool.Name, true); }
                            return publish(action);
                        }));
                }
                else
                {
                    u11Tools.RegisterCommitWrite(ToolMetadata.UpdateTodo, args => true, (id, args, begin, publish) =>
                        store.UpdateTitleAsync(id, args, begin, action => {
                            if (mode == 0) reqApproval.Revoke();
                            else if (mode == 1) u11Tools.ChangePersonaVersion(() => v++);
                            else { u11Tools.SetEnabled(UpdateTodoTool.Name, false); u11Tools.SetEnabled(UpdateTodoTool.Name, true); }
                            return publish(action);
                        }));
                }
                var u11Res = await u11Tools.ExecuteAsync(u11Tools.BeginRequest(kind == 0 ? ToolIntent.CompleteTodo : ToolIntent.UpdateTodo, false, reqApproval.RequestId),
                    u11Call, reqApproval.Confirm());
                Check(u11Res.Status == ToolStatus.Denied && File.ReadAllText(file) == original && !File.Exists(file + ".pending"),
                    "before-publish invalidation blocks " + (kind == 0 ? "complete" : "update") + " mode=" + mode);
            }
        }

        int postVersion = 0;
        var postTools = new AgentTools(() => "test-persona", () => postVersion);
        var postApproval = new ToolApproval();
        var postCall = TodoTool.Preview("committed before revoke", date);
        postApproval.Update(postCall);
        postTools.RegisterCommitWrite(ToolMetadata.CreateTodo, args => true, (id, args, begin, publish) =>
            store.CreateAsync(id, args, begin, action => {
                bool ok = publish(action);
                postApproval.Revoke();
                postTools.ChangePersonaVersion(() => postVersion++);
                return ok;
            }));
        var postResult = await postTools.ExecuteAsync(postTools.BeginRequest(ToolIntent.CreateTodo, false, postApproval.RequestId),
            postCall, postApproval.Confirm());
        Check(postResult.Status == ToolStatus.Success &&
            (await store.ListAsync()).Any(item => item.RequestId == postApproval.RequestId && item.Title == "committed before revoke"),
            "invalidation after publish does not undo or deny committed write");
        File.WriteAllText(file, original);

        var control = tools.BeginRequest(ToolIntent.CreateTodo);
        var candidate = TodoTool.Preview("original approved title", date);
        var confirmation = new ToolApproval(control.RequestId);
        confirmation.Update(candidate);
        Task<ToolResult> commit;
        lock (gate)
        {
            commit = tools.ExecuteAsync(control, candidate, confirmation.Confirm());
            candidate.Arguments["title"] = "unapproved mutation after queuing";
        }
        Check((await commit).Status == ToolStatus.Success &&
            (await store.ListAsync()).Single(item => item.RequestId == control.RequestId).Title == "original approved title",
            "storage receives the exact confirmed snapshot after waiting");
        await log.DrainAsync();
        var decisions = File.ReadAllLines(Path.Combine(root, "agent-audit.log")).SkipWhile(line => !line.Contains("\"tool\":\"create_todo\"")).ToArray();
        Check(decisions.Length == 5 && decisions.Take(4).All(line => line.Contains("\"decision\":\"denied\"")) &&
            decisions[4].Contains("\"decision\":\"approved_confirmation\""), "final permission outcomes are audited");
    }

    private static async Task CompleteTodo(string root)
    {
        var store = new TodoStore(root);
        var log = new AgentAudit(root);
        int version = 0;
        var tools = new AgentTools(() => "persona", () => version, log);
        CompleteTodoTool.Register(tools, store);
        string file = Path.Combine(root, "todos.json");
        var json = new JavaScriptSerializer();
        var a = new { RequestId = Guid.NewGuid(), Title = "同名", Date = "2026-12-04" };
        var b = new { RequestId = Guid.NewGuid(), a.Title, a.Date };
        string original = json.Serialize(new[] { a, b });
        File.WriteAllText(file, original);
        var items = await store.ListAsync();
        Check(items.All(i => !i.Completed) && File.ReadAllText(file) == original, "legacy read without migration");
        string mixed = json.Serialize(new object[] { a, new { b.RequestId, b.Title, b.Date, Completed = true } });
        File.WriteAllText(file, mixed);
        var mixedItems = await store.ListAsync();
        Check(!mixedItems[0].Completed && mixedItems[1].Completed && File.ReadAllText(file) == mixed, "mixed formats read without migration");
        File.WriteAllText(file, original);
        var call = CompleteTodoTool.Preview(items[1]);
        var other = CompleteTodoTool.Preview(items[0]);
        Func<AgentTools.Request> request = () => tools.BeginRequest(ToolIntent.CompleteTodo);
        Func<AgentTools.Request, ToolApproval> approve = op => {
            var approval = new ToolApproval(op.RequestId);
            approval.Update(call);
            return approval;
        };
        var first = request();
        var second = request();
        var grant = approve(first).Confirm();
        var duplicate = approve(second).Confirm();
        Check((await tools.ExecuteAsync(first, other, grant)).Status == ToolStatus.Denied, "target ID bound even for identical titles");
        Check((await tools.ExecuteAsync(first, call, grant)).Status == ToolStatus.Success, "completion saved");
        string saved = File.ReadAllText(file);
        DateTime timestamp = File.GetLastWriteTimeUtc(file);
        items = await store.ListAsync();
        Check(!items[0].Completed && items[1].Completed && (await store.ListTodayAsync(() => true, () => DateTime.Parse(a.Date))).Text ==
            "今日未完成待办 1 条\n• 同名", "only selected ID completed and filtered");
        Check((await tools.ExecuteAsync(second, call, duplicate)).Status == ToolStatus.Success &&
            File.ReadAllText(file) == saved && File.GetLastWriteTimeUtc(file) == timestamp, "repeat completion does not replace file");
        Check((await tools.ExecuteAsync(first, call, grant)).Status == ToolStatus.Denied, "consumed grant cannot replay");

        foreach (var changed in new[] { original.Replace("同名", "变更"), original.Replace(a.Date, "2026-12-05"),
            json.Serialize(new[] { a }), json.Serialize(new[] { b, b }), saved.Replace("同名", "已变更") })
        {
            var op = request();
            var approved = approve(op).Confirm();
            File.WriteAllText(file, changed);
            var result = await tools.ExecuteAsync(op, call, approved);
            Check(result.Status == ToolStatus.Failed && result.Text.Contains("重新预览") && File.ReadAllText(file) == changed,
                "stale, missing or ambiguous target refuses without replacing file");
        }

        foreach (string invalid in new[] { "null", "\"false\"", "1" })
        {
            var damaged = original.Replace("\"Title\"", "\"Completed\":" + invalid + ",\"Title\"");
            File.WriteAllText(file, damaged);
            var op = request();
            Check((await tools.ExecuteAsync(op, call, approve(op).Confirm())).Status == ToolStatus.Failed &&
                File.ReadAllText(file) == damaged, "reject malformed completion flag");
        }

        File.WriteAllText(file, original);
        var gate = typeof(TodoStore).GetField("gate", System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic).GetValue(store);
        for (int n = 0; n < 3; n++)
        {
            var op = request();
            var approval = approve(op);
            Task<ToolResult> pending;
            lock (gate)
            {
                pending = tools.ExecuteAsync(op, call, approval.Confirm());
                Check(!pending.IsCompleted, "pending completion queued behind storage lock");
                if (n == 0) approval.Revoke();
                if (n == 1) tools.ChangePersonaVersion(() => version++);
                if (n == 2) { tools.SetEnabled(call.Name, false); tools.SetEnabled(call.Name, true); }
            }
            Check((await pending).Status == ToolStatus.Denied && File.ReadAllText(file) == original, "lock-time recheck");
        }
        await log.DrainAsync();
        var entries = File.ReadAllLines(Path.Combine(root, "agent-audit.log")).Select(line =>
            json.Deserialize<Dictionary<string,string>>(line)).Where(e => e["tool"] == call.Name).ToArray();
        Check(entries.All(e => e.Count == 6 && e["access"] == "write") &&
            entries.Count(e => e["decision"] == "approved_confirmation" && e["result"] == "success") == 2 &&
            entries.Count(e => e["decision"] == "approved_confirmation" && e["result"] == "failed") == 8 &&
            entries.Count(e => e["decision"] == "denied" && e["result"] == "failed") == 5, "actual completion outcomes audited");
    }

    private static async Task UpdateTodo(string root)
    {
        var store = new TodoStore(root);
        var log = new AgentAudit(root);
        var tools = new AgentTools(() => "persona", () => 0, log);
        TodoTool.Register(tools, store);
        CompleteTodoTool.Register(tools, store);
        UpdateTodoTool.Register(tools, store);
        var json = new JavaScriptSerializer();
        var date = new DateTime(2026, 12, 4);
        var id = Guid.NewGuid();
        const string original = "原始测试标题", renamed = "修改测试标题";
        var other = new TodoItem { RequestId = Guid.NewGuid(), Date = "2026-12-05", Title = "已完成的测试事项", Completed = true };
        string file = Path.Combine(root, "todos.json");
        File.WriteAllText(file, json.Serialize(new object[] {
            new { RequestId = id, Title = original, Date = "2026-12-04" }, other
        }));
        var initial = (await store.ListAsync())[0];
        Check(initial.TitleRevision == 0 && initial.CreatedTitle == null, "legacy title starts at revision zero");

        var firstRename = UpdateTodoTool.Preview(initial, renamed);
        var oldComplete = CompleteTodoTool.Preview(initial);
        var staleRename = tools.BeginRequest(ToolIntent.UpdateTodo);
        var staleComplete = tools.BeginRequest(ToolIntent.CompleteTodo);
        var earlierComplete = tools.BeginRequest(ToolIntent.CompleteTodo);
        var staleRenameGrant = Approve(staleRename, firstRename);
        var staleCompleteGrant = Approve(staleComplete, oldComplete);
        var earlierCompleteGrant = Approve(earlierComplete, oldComplete);
        Func<ToolIntent, AgentToolCall, Task<ToolResult>> run = (intent, call) => {
            var request = tools.BeginRequest(intent);
            return tools.ExecuteAsync(request, call, Approve(request, call));
        };

        foreach (string invalid in new[] { "", "两行\n标题", new string('字', 201), original })
            Check((await run(ToolIntent.UpdateTodo, UpdateTodoTool.Preview(initial, invalid))).Status == ToolStatus.InvalidArguments,
                "invalid or unchanged approved title is rejected");
        var verifyGrant = tools.BeginRequest(ToolIntent.UpdateTodo);
        Check((await tools.ExecuteAsync(verifyGrant, UpdateTodoTool.Preview(initial, "未批准的标题"), Approve(verifyGrant, firstRename))).Status == ToolStatus.Denied,
            "new title is bound to the grant");

        var winner = tools.BeginRequest(ToolIntent.UpdateTodo);
        var grant = Approve(winner, firstRename);
        Check((await tools.ExecuteAsync(winner, firstRename, grant)).Status == ToolStatus.Success, "rename succeeds");
        string renamedContent = File.ReadAllText(file);
        var items = await new TodoStore(root).ListAsync();
        Check(items.Length == 2 && items[0].RequestId == id && items[0].Date == initial.Date && !items[0].Completed &&
            items[0].Title == renamed && items[0].TitleRevision == 1 && items[0].CreatedTitle == original &&
            items[1].RequestId == other.RequestId && items[1].Completed && items[1].Title == other.Title,
            "rename persists new title and revision while preserving identity, other rows, order and creation title");
        var sameDestination = await run(ToolIntent.UpdateTodo, firstRename);
        Check(sameDestination.Status == ToolStatus.Failed && sameDestination.Text.Contains("重新预览"),
            "live title matching the proposed title does not make an old preview successful");
        Check((await tools.ExecuteAsync(winner, firstRename, grant)).Status == ToolStatus.Denied, "rename grant cannot replay");
        var afterRename = await tools.ExecuteAsync(earlierComplete, oldComplete, earlierCompleteGrant);
        Check(afterRename.Status == ToolStatus.Failed && afterRename.Text.Contains("重新预览"), "completion opened before rename is rejected");

        foreach (var retry in new[] { TodoTool.Preview(original, date), TodoTool.Preview(renamed, date), TodoTool.Preview(original, date.AddDays(1)) })
        {
            var request = tools.BeginRequest(ToolIntent.CreateTodo, requestId: id);
            var result = await tools.ExecuteAsync(request, retry, Approve(request, retry));
            bool same = (string)retry.Arguments["title"] == original && (string)retry.Arguments["date"] == initial.Date;
            Check(result.Status == (same ? ToolStatus.Success : ToolStatus.Failed) && File.ReadAllText(file) == renamedContent,
                "create retries match only the original creation title and date without writing");
        }

        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
            Check((await run(ToolIntent.UpdateTodo, UpdateTodoTool.Preview(items[0], "失败测试"))).Status == ToolStatus.Failed,
                "locked file cannot change the title");
        Check(File.ReadAllText(file) == renamedContent, "failed writes, stale requests and the original create retry preserve the file");
        Check((await run(ToolIntent.UpdateTodo, UpdateTodoTool.Preview(items[0], original))).Status == ToolStatus.Success,
            "fresh preview can change title back");
        string restoredContent = File.ReadAllText(file);
        var restored = (await store.ListAsync())[0];
        Check(restored.Title == original && restored.CreatedTitle == original && restored.TitleRevision == 2, "revert advances revision again");

        var stale = await tools.ExecuteAsync(staleRename, firstRename, staleRenameGrant);
        var staleCompletion = await tools.ExecuteAsync(staleComplete, oldComplete, staleCompleteGrant);
        var completedTarget = await run(ToolIntent.UpdateTodo, UpdateTodoTool.Preview(items[1], "已完成事项不得改名"));
        Check(new[] { stale, staleCompletion, completedTarget }.All(result =>
            result.Status == ToolStatus.Failed && result.Text.Contains("重新预览")) && File.ReadAllText(file) == restoredContent,
            "restored original title does not revive old rename or complete snapshots, and completed rows cannot be renamed");

        var secondAfterRevert = UpdateTodoTool.Preview(restored, renamed);
        var pendingRequest = tools.BeginRequest(ToolIntent.UpdateTodo);
        var pendingApproval = new ToolApproval(pendingRequest.RequestId);
        pendingApproval.Update(secondAfterRevert);
        var gate = typeof(TodoStore).GetField("gate", System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic).GetValue(store);
        Task<ToolResult> pending;
        lock (gate)
        {
            pending = tools.ExecuteAsync(pendingRequest, secondAfterRevert, pendingApproval.Confirm());
            Check(!pending.IsCompleted, "title change waits for the storage lock");
            pendingApproval.Revoke();
        }
        Check((await pending).Status == ToolStatus.Denied && File.ReadAllText(file) == restoredContent,
            "revoked while waiting for lock cannot rename");

        await log.DrainAsync();
        var entries = File.ReadAllLines(Path.Combine(root, "agent-audit.log")).Select(line =>
            json.Deserialize<Dictionary<string, string>>(line)).Where(entry => entry["tool"] == UpdateTodoTool.Name).ToArray();
        var fields = new[] { "time", "tool", "access", "decision", "result", "requestId" };
        Check(entries.All(entry => entry.Count == 6 && fields.All(entry.ContainsKey) && entry["access"] == "write") &&
            entries.Count(entry => entry["decision"] == "approved_confirmation" && entry["result"] == "success") == 2,
            "audit records actual writes without title or revision data");
    }

    private static ToolApproval.Grant Approve(AgentTools.Request request, AgentToolCall call)
    {
        var approval = new ToolApproval(request.RequestId);
        approval.Update(call);
        return approval.Confirm();
    }

    private static async Task ListToday(string root)
    {
        string file = Path.Combine(root, "todos.json");
        string logFile = Path.Combine(root, "agent-audit.log");
        int priorEntries = File.ReadAllLines(logFile).Length;
        File.Delete(file);
        var store = new TodoStore(root);
        var audit = new AgentAudit(root);
        int personalityVersion = 0, dateReads = 0;
        var today = new DateTime(2026, 12, 4);
        var tools = new AgentTools(() => "test-persona", () => personalityVersion, audit);
        TodoListQuery.Register(tools, store, () => { dateReads++; return today; });
        var call = new AgentToolCall(TodoListQuery.ToolName, new Dictionary<string, object>());
        Func<Task<ToolResult>> query = () => tools.ExecuteAsync(tools.BeginRequest(ToolIntent.ListTodos), call);
        var missing = await query();
        Check(missing.Status == ToolStatus.Success && missing.Text == "今日未完成待办 0 条" && !File.Exists(file),
            "missing store reads zero without creating it");
        File.WriteAllText(file, "[]");
        Check((await query()).Text == missing.Text && File.ReadAllText(file) == "[]", "empty store remains unchanged");

        var json = new JavaScriptSerializer();
        var rows = new[] {
            new TodoItem { RequestId = Guid.NewGuid(), Title = "昨日", Date = "2026-12-03" },
            new TodoItem { RequestId = Guid.NewGuid(), Title = "完整标题", Date = "2026-12-04" },
            new TodoItem { RequestId = Guid.NewGuid(), Title = "完整标题", Date = "2026-12-04" },
            new TodoItem { RequestId = Guid.NewGuid(), Title = "其他今日标题", Date = "2026-12-04" },
            new TodoItem { RequestId = Guid.NewGuid(), Title = "明日", Date = "2026-12-05" }
        };
        string contents = json.Serialize(rows);
        File.WriteAllText(file, contents);
        var draft = new TodoItem { RequestId = Guid.NewGuid(), Title = "草稿", Date = "2026-12-04" };
        Check(await store.SaveDraftAsync("another-persona", draft), "isolated draft prepared");
        var listed = await query();
        Check(listed.Text == "今日未完成待办 3 条\n• 完整标题\n• 完整标题\n• 其他今日标题" &&
            File.ReadAllText(file) == contents && (await store.LoadDraftAsync("another-persona")).Title == draft.Title,
            "stored date, order and duplicates are preserved and drafts are excluded");

        var gate = typeof(TodoStore).GetField("gate", System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic).GetValue(store);
        Task<ToolResult> pending;
        lock (gate)
        {
            pending = query();
            Check(!pending.IsCompleted, "read waits for the store lock");
            today = today.AddDays(1);
        }
        Check((await pending).Text == "今日未完成待办 1 条\n• 明日", "date is captured after the lock and recheck");
        today = today.AddDays(1);
        Check((await query()).Text == missing.Text, "store without a matching date reads zero");

        File.WriteAllText(file, "{");
        Check((await query()).Status == ToolStatus.Failed && File.ReadAllText(file) == "{", "corrupt data is not reported as zero or repaired");
        File.WriteAllText(file, contents);
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
            Check((await query()).Status == ToolStatus.Failed, "unreadable data is not reported as zero");

        int before = dateReads;
        foreach (Action invalidate in new Action[] {
            () => { tools.ChangePersonaVersion(() => personalityVersion++); tools.ChangePersonaVersion(() => personalityVersion++); },
            () => { tools.SetEnabled(call.Name, false); tools.SetEnabled(call.Name, true); } })
        {
            lock (gate)
            {
                pending = query();
                Check(!pending.IsCompleted, "read waits before final admission");
                invalidate();
            }
            Check((await pending).Status == ToolStatus.Denied && dateReads == before && File.ReadAllText(file) == contents,
                "stale queued query is denied before the date and file read");
        }

        await audit.DrainAsync();
        var entries = File.ReadAllLines(logFile).Skip(priorEntries)
            .Select(line => json.Deserialize<Dictionary<string, string>>(line)).ToArray();
        var fields = new[] { "time", "tool", "access", "decision", "result", "requestId" };
        Check(entries.Length == 9 && entries.All(entry => entry.Count == fields.Length &&
            fields.All(entry.ContainsKey) && entry["tool"] == call.Name && entry["access"] == "read_only") &&
            entries.Take(7).All(entry => entry["decision"] == "approved_local_intent") &&
            entries.Skip(7).All(entry => entry["decision"] == "denied") &&
            entries.Take(5).All(entry => entry["result"] == "success") &&
            entries.Skip(5).All(entry => entry["result"] == "failed"), "audit records actual read outcomes in six fields");
    }

    private static async Task AuditCases(string root)
    {
        var log = new AgentAudit(root);
        var tools = new AgentTools(() => "test-persona", () => 0, log);
        TodayTaskQuery.Register(tools, () => new ToolResult(ToolStatus.Success, "PRIVATE_RESULT C:\\PRIVATE_PATH"));
        tools.RegisterWrite(new ToolMetadata(TodoTool.Name, "预览明日待办。", ToolAccess.Write, false), args => true,
            (id, args, begin) => {
                if (!begin()) return Task.FromResult(AgentTools.Denied());
                if ((string)args["title"] == "interrupt") throw new OperationCanceledException("PRIVATE_EXCEPTION");
                return Task.FromResult(new ToolResult(ToolStatus.Failed, "PRIVATE_FAILURE https://example.test"));
            });
        var read = tools.BeginRequest(ToolIntent.TodayTasks);
        Check((await tools.ExecuteAsync(read, TodayTaskQuery.LocalCall())).Status == ToolStatus.Success, "audited read succeeds");
        var invalid = new AgentToolCall("https://example.test/PRIVATE_NAME", new Dictionary<string, object>());
        Check((await tools.ExecuteAsync(read, invalid)).Status == ToolStatus.UnknownTool, "unknown tool rejected");
        foreach (string title in new[] { "PRIVATE_TODO", "interrupt" })
        {
            var request = tools.BeginRequest(ToolIntent.CreateTodo);
            var call = TodoTool.Preview(title, new DateTime(2026, 12, 4));
            var approval = new ToolApproval(request.RequestId);
            approval.Update(call);
            Check((await tools.ExecuteAsync(request, call, approval.Confirm())).Status == ToolStatus.Failed, "write failure or observed interruption reported");
        }
        await log.DrainAsync();

        string path = Path.Combine(root, "agent-audit.log");
        var lines = File.ReadAllLines(path);
        Check(lines.Length == 4 && lines[0].Contains("approved_local_intent") && lines[0].Contains("\"result\":\"success\"") &&
            lines[1].Contains("\"tool\":\"unknown\"") && lines[1].Contains("\"decision\":\"denied\"") &&
            lines[2].Contains("approved_confirmation") && lines[2].Contains("\"result\":\"failed\"") &&
            lines[3].Contains("\"result\":\"interrupted_unknown\""), "audit distinguishes local intent, confirmation and observed interruption");
        var json = new JavaScriptSerializer();
        var expected = new[] { "time", "tool", "access", "decision", "result", "requestId" };
        foreach (string line in lines)
        {
            var entry = json.Deserialize<Dictionary<string, string>>(line);
            Check(entry.Count == expected.Length && expected.All(entry.ContainsKey) &&
                System.Text.RegularExpressions.Regex.IsMatch(entry["requestId"], "^[0-9a-f]{8}$") &&
                !line.Contains("PRIVATE") && !line.Contains("https:"), "audit line contains only the six allowed fields and a short ID");
        }
        Check(lines[0].Contains(read.RequestId.ToString("N").Substring(0, 8)) &&
            !lines[0].Contains(read.RequestId.ToString("N")), "only the first eight request ID digits are logged");

        var warned = new TaskCompletionSource<bool>();
        log.OnFailure = () => warned.TrySetResult(true);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Check((await tools.ExecuteAsync(read, TodayTaskQuery.LocalCall())).Status == ToolStatus.Success,
                "a locked audit log cannot block the tool result");
            await log.DrainAsync();
        }
        Check(await Task.WhenAny(warned.Task, Task.Delay(3000)) == warned.Task, "audit failure warning");
        Check(File.ReadAllLines(path).Length == 4, "audit failure leaves the locked log intact");

        File.Delete(path);
        var small = new AgentAudit(root, 300);
        var metadata = read.Catalog[0];
        for (int i = 0; i < 10; i++) small.Record(metadata, Guid.NewGuid(), AgentAuditDecision.LocalIntent, AgentAuditOutcome.Success);
        await small.DrainAsync();
        Check(new FileInfo(path).Length <= 300 && new FileInfo(path + ".1").Length <= 300 &&
            Directory.GetFiles(root, "agent-audit.log*").Length == 2, "audit rotates with one bounded backup");
        File.Delete(path);
        File.Delete(path + ".1");

        var overflowWarned = new TaskCompletionSource<bool>();
        var overflowAudit = new AgentAudit(root);
        overflowAudit.OnFailure = () => overflowWarned.TrySetResult(true);
        var overflowTools = new AgentTools(() => "test-persona", () => 0, overflowAudit);
        TodayTaskQuery.Register(overflowTools, () => new ToolResult(ToolStatus.Success, "今日有 1 项未完成"));
        var overflowReq = overflowTools.BeginRequest(ToolIntent.TodayTasks);
        var queueGate = typeof(AgentAudit).GetField("gate", System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic).GetValue(overflowAudit);
        lock (queueGate)
        {
            for (int i = 0; i < 300; i++) overflowAudit.Record(metadata, Guid.NewGuid(), AgentAuditDecision.LocalIntent, AgentAuditOutcome.Success);
            var overflow = overflowTools.ExecuteAsync(overflowReq, TodayTaskQuery.LocalCall());
            Check(overflow.IsCompleted && overflow.GetAwaiter().GetResult().Status == ToolStatus.Success,
                "a full audit queue leaves the synchronous read available");
        }
        Check(await Task.WhenAny(overflowWarned.Task, Task.Delay(3000)) == overflowWarned.Task,
            "fresh audit instance reports queue overflow failure");
        await overflowAudit.DrainAsync();
        Check(File.ReadAllLines(path).Length == 256, "audit drops entries when the non-blocking queue is full");
        File.Delete(path);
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
        var tools = new AgentTools(() => "test-persona", () => 0);
        TodoTool.Register(tools, reopened);
        var approval = new ToolApproval(restored.RequestId);
        var call = TodoTool.Preview(restored.Title, DateTime.ParseExact(restored.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture));
        approval.Update(call);
        Check((await tools.ExecuteAsync(tools.BeginRequest(ToolIntent.CreateTodo, false, restored.RequestId), call, null)).Status == ToolStatus.Denied, "restart restores no approval");
        Check((await tools.ExecuteAsync(tools.BeginRequest(ToolIntent.CreateTodo, false, restored.RequestId), call, approval.Confirm())).Status == ToolStatus.Success,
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
        var tools = new AgentTools(() => "test-persona", () => 0);
        TodoTool.Register(tools, store);
        TodayTaskQuery.Register(tools, () => { throw new InvalidOperationException("Unexpected read."); });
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
        Check((await tools.ExecuteAsync(tools.BeginRequest(ToolIntent.CreateTodo, false, session.RequestId), original, null)).Status == ToolStatus.Denied &&
            (await tools.ExecuteAsync(tools.BeginRequest(ToolIntent.TodayTasks), original)).Status == ToolStatus.Denied &&
            (await tools.ExecuteAsync(null, original)).Status == ToolStatus.Denied, "write cannot bypass approval through either entry");
        var unknown = new AgentToolCall("unknown", new Dictionary<string, object>());
        var bad = new AgentToolCall(TodoTool.Name, new Dictionary<string, object> { { "title", "Test" }, { "date", "2026-02-30" } });
        Check((await tools.ExecuteAsync(tools.BeginRequest(ToolIntent.CreateTodo, false, session.RequestId), unknown, null)).Status == ToolStatus.UnknownTool &&
            (await tools.ExecuteAsync(tools.BeginRequest(ToolIntent.CreateTodo, false, session.RequestId), bad, null)).Status == ToolStatus.InvalidArguments, "unknown tools and illegal dates rejected");

        var stale = session.Confirm();
        session.Update(edited);
        Check((await tools.ExecuteAsync(tools.BeginRequest(ToolIntent.CreateTodo, false, session.RequestId), original, stale)).Status == ToolStatus.Denied, "editing invalidates previous confirmation");
        var cancel = session.Confirm();
        session.Update(null);
        Check((await tools.ExecuteAsync(tools.BeginRequest(ToolIntent.CreateTodo, false, session.RequestId), edited, cancel)).Status == ToolStatus.Denied && !File.Exists(file),
            "cancelling or closing invalidates confirmation without writing");

        session.Update(edited);
        var grant = session.Confirm();
        Check((await tools.ExecuteAsync(tools.BeginRequest(ToolIntent.CreateTodo, false, Guid.NewGuid()), edited, grant)).Status == ToolStatus.Denied, "approval bound to request ID");
        Check((await tools.ExecuteAsync(tools.BeginRequest(ToolIntent.CreateTodo, false, session.RequestId), original, grant)).Status == ToolStatus.Denied, "approval bound to title");
        var afterMidnight = TodoTool.Preview("复习 C#", tomorrow.AddDays(1));
        Check((await tools.ExecuteAsync(tools.BeginRequest(ToolIntent.CreateTodo, false, session.RequestId), afterMidnight, grant)).Status == ToolStatus.Denied, "approval bound to fixed date");
        var first = tools.ExecuteAsync(tools.BeginRequest(ToolIntent.CreateTodo, false, session.RequestId), edited, grant);
        var doubleClick = tools.ExecuteAsync(tools.BeginRequest(ToolIntent.CreateTodo, false, session.RequestId), edited, grant);
        Check((await first).Status == ToolStatus.Success && (await doubleClick).Status == ToolStatus.Denied, "approval is single-use");
        var retry = session.Confirm();
        Check((await tools.ExecuteAsync(tools.BeginRequest(ToolIntent.CreateTodo, false, session.RequestId), edited, retry)).Status == ToolStatus.Success, "same request can be retried idempotently");
        var other = new TodoStore(root);
        var items = await other.ListAsync();
        Check(items.Length == 1 && items[0].RequestId == session.RequestId && items[0].Title == "复习 C#" && items[0].Date == date,
            "restart keeps one row and the originally confirmed actual date");
        var conflicting = TodoTool.Preview("different", tomorrow);
        session.Update(conflicting);
        Check((await tools.ExecuteAsync(tools.BeginRequest(ToolIntent.CreateTodo, false, session.RequestId), conflicting,
            session.Confirm())).Status == ToolStatus.Failed, "same request ID refuses different content");

        var companion = Path.Combine(root, "companion.json");
        File.WriteAllText(companion, "{\"Tasks\":[]}");
        Check((await other.ListAsync()).Length == 1, "regenerating companion tasks does not trip todo storage");
        var second = new ToolApproval();
        second.Update(original);
        Check((await tools.ExecuteAsync(tools.BeginRequest(ToolIntent.CreateTodo, false, second.RequestId), original, second.Confirm())).Status == ToolStatus.Success &&
            (await other.ListAsync()).Length == 2, "new request can atomically replace the existing list");
        string saved = File.ReadAllText(file);
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var blocked = new ToolApproval();
            blocked.Update(original);
            Check((await tools.ExecuteAsync(tools.BeginRequest(ToolIntent.CreateTodo, false, blocked.RequestId), original, blocked.Confirm())).Status == ToolStatus.Failed,
                "failure to commit the replacement is reported");
        }
        Check(File.ReadAllText(file) == saved && !File.Exists(file + ".pending"), "failed replacement preserves committed list");

        File.WriteAllText(file, "invalid data");
        var failed = new ToolApproval();
        failed.Update(original);
        Check((await tools.ExecuteAsync(tools.BeginRequest(ToolIntent.CreateTodo, false, failed.RequestId), original, failed.Confirm())).Status == ToolStatus.Failed &&
            File.ReadAllText(file) == "invalid data", "read failure preserves file and does not report success");
        File.Delete(file);
        Directory.CreateDirectory(file);
        Check((await tools.ExecuteAsync(tools.BeginRequest(ToolIntent.CreateTodo, false, failed.RequestId), original, failed.Confirm())).Status == ToolStatus.Failed,
            "filesystem failure does not report success");
    }
}
