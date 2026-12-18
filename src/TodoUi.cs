using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

internal sealed partial class ShuanglingDesktop
{
    private readonly TodoStore todos = new TodoStore(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location));
    private Task<ToolResult> todoWrite;
    private bool todoPreviewOpen;

    private async void RequestTodo(string title, Action onPreview, bool allowModel = true)
    {
        if (todoPreviewOpen) return;
        if (socialRequest != null) { SocialStatus("她还在处理上一条消息。"); return; }
        todoPreviewOpen = true;
        DateTime date = DateTime.Today.AddDays(1);
        var owner = personalityWindow;
        string personaId = identities.Active.Id;
        int revision = personalityVersion;
        try
        {
            TodoItem draft;
            try { draft = await todos.LoadDraftAsync(personaId); }
            catch (Exception)
            {
                if (owner == personalityWindow && revision == personalityVersion) ShowTaskResult("无法读取待办草稿，现有草稿已保留。");
                return;
            }
            if (owner != personalityWindow || owner == null || revision != personalityVersion) return;
            if (draft != null)
            {
                if (title.Length != 0 && title != draft.Title)
                {
                    ShowTaskResult("当前人格有未完成的草稿。请点「添加明日待办」处理旧草稿，再发送新事项。输入已保留。");
                    return;
                }
                date = DateTime.ParseExact(draft.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                title = draft.Title;
            }

            bool useModel = allowModel && PersonaModel.Configured(identities.Data);
            var operation = agentTools.BeginRequest(ToolIntent.CreateTodo, useModel, draft == null ? (Guid?)null : draft.RequestId);
            if (operation.Catalog.Count == 0)
            {
                ShowTaskResult(agentTools.Reject(operation).Text);
                return;
            }
            if (useModel)
            {
                if (socialRequest != null) { SocialStatus("她还在处理上一条消息。"); return; }
                var request = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                socialRequest = request;
                try
                {
                    SocialStatus("正在准备待办预览…");
                    var proposal = await personaModel.ProposeToolAsync(identities.Data, operation, request.Token);
                    request.Token.ThrowIfCancellationRequested();
                    if (owner != personalityWindow || revision != personalityVersion)
                    {
                        agentTools.Reject(operation);
                        return;
                    }
                    var error = agentTools.ValidateProposal(operation, proposal);
                    if (error != null)
                    {
                        SocialStatus(error.Text);
                        return;
                    }
                }
                catch (OutboundDenied)
                {
                    agentTools.Reject(operation);
                    if (owner == personalityWindow && revision == personalityVersion) SocialStatus("本地数据政策已阻止请求。");
                    return;
                }
                catch (Exception)
                {
                    agentTools.Reject(operation);
                    if (owner == personalityWindow && revision == personalityVersion)
                        SocialStatus("无法获取模型建议。可以点击「添加明日待办」手动填写。");
                    return;
                }
                finally { socialRequest = null; request.Dispose(); }
                SocialStatus("");
            }
            if (onPreview != null) onPreview();
            ShowTodoPreview(personaId, title, date, draft, operation);
        }
        finally { todoPreviewOpen = false; }
    }

    private void ShowTodoPreview(string personaId, string title, DateTime date, TodoItem draft, AgentTools.Request operation)
    {
        var originalWindow = personalityWindow;
        var originalVersion = personalityVersion;
        var approval = new ToolApproval(operation.RequestId);
        var window = new Window {
            Title = "确认添加待办", Owner = personalityWindow, Width = 440,
            SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var panel = FormPanel();
        window.Content = panel;
        panel.Children.Add(Label("日期：" + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        panel.Children.Add(Label("待办事项"));
        var entry = SocialBox(TodoTool.TitleLimit);
        entry.Text = title;
        panel.Children.Add(entry);
        var status = Label("");
        var buttons = new WrapPanel();
        var save = new Button { Content = "确认添加", Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(0, 4, 7, 4) };
        var reject = FormButton("拒绝", delegate { SocialStatus("已拒绝添加待办。"); window.Close(); });
        var cancel = FormButton("取消", window.Close);
        var retry = new Button { Content = "重试保存草稿", Visibility = Visibility.Collapsed, Padding = new Thickness(9, 4, 9, 4) };
        buttons.Children.Add(save);
        buttons.Children.Add(reject);
        buttons.Children.Add(cancel);
        buttons.Children.Add(retry);
        panel.Children.Add(buttons);
        panel.Children.Add(status);

        AgentToolCall preview = null;
        Task<bool> checkpoint = null;
        bool closed = false;
        bool editing = false;
        Action update = async delegate {
            string value = entry.Text.Trim();
            preview = TodoTool.ValidTitle(value) ? TodoTool.Preview(value, date) : null;
            approval.Update(preview);
            save.IsEnabled = false;
            retry.Visibility = Visibility.Collapsed;
            status.Text = preview == null ? "请输入 1–200 字的单行事项。" : "正在保存草稿…";

            var pending = todos.SaveDraftAsync(personaId, preview == null ? null : new TodoItem {
                RequestId = approval.RequestId, Title = value, Date = (string)preview.Arguments["date"]
            });
            checkpoint = pending;
            bool saved = await pending;
            if (closed || pending != checkpoint) return;
            if (!saved)
            {
                status.Text = "草稿保存失败，重试成功后才能确认。";
                retry.Visibility = Visibility.Visible;
                return;
            }
            if (preview == null) return;
            save.IsEnabled = true;
            status.Text = draft != null && !editing ? "已恢复上次草稿，请重新确认。" : "";
        };
        entry.TextChanged += delegate { editing = true; update(); };
        retry.Click += delegate { update(); };
        update();

        bool saving = false, attempted = false;
        window.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs args) {
            if (saving) args.Cancel = true;
        };
        window.Closed += async delegate {
            closed = true;
            preview = null;
            approval.Revoke();
            if (!attempted) agentTools.Reject(operation);
            if (!await todos.SaveDraftAsync(personaId, null) && identities.Active.Id == personaId)
                ShowTaskResult("未能清除待办草稿，请检查存储权限。");
        };
        window.Loaded += delegate { entry.Focus(); };

        save.Click += async delegate {
            if (saving || preview == null || !save.IsEnabled || checkpoint == null ||
                checkpoint.Status != TaskStatus.RanToCompletion || !checkpoint.Result || identities.Active.Id != personaId) return;
            var grant = approval.Confirm();
            attempted = true;
            saving = true;
            entry.IsEnabled = save.IsEnabled = reject.IsEnabled = cancel.IsEnabled = false;
            status.Text = "正在保存…";
            ToolResult result;
            try
            {
                todoWrite = agentTools.ExecuteAsync(operation, preview, grant);
                result = await todoWrite;
            }
            catch (Exception)
            {
                result = new ToolResult(ToolStatus.Failed, "待办保存失败，请稍后重试。");
            }
            finally { todoWrite = null; saving = false; }
            if (result.Status == ToolStatus.Success)
            {
                if (originalWindow == personalityWindow && originalVersion == personalityVersion)
                    agentTools.TryPresent(operation, ToolAccess.Write, () => ShowTaskResult(result.Text));
                window.Close();
            }
            else
            {
                status.Text = result.Text;
                entry.IsEnabled = save.IsEnabled = reject.IsEnabled = cancel.IsEnabled = true;
            }
        };
        window.ShowDialog();
    }

    private async void RequestTodoChange(ToolIntent intent)
    {
        if (todoPreviewOpen || socialRequest != null) { SocialStatus("请先处理当前请求。"); return; }
        bool rename = intent == ToolIntent.UpdateTodo;
        string action = rename ? UpdateTodoTool.Question : CompleteTodoTool.Question;
        var owner = personalityWindow;
        int version = personalityVersion;
        bool useModel = PersonaModel.Configured(identities.Data);
        var operation = agentTools.BeginRequest(intent, useModel);
        todoPreviewOpen = true;
        var approval = new ToolApproval(operation.RequestId);
        bool opened = false, attempted = false;
        try
        {
            if (operation.Catalog.Count == 0) { ShowTaskResult(agentTools.Reject(operation).Text); return; }
            if (useModel)
            {
                using (var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
                {
                    socialRequest = cancel;
                    try
                    {
                        var proposal = await personaModel.ProposeToolAsync(identities.Data, operation, cancel.Token);
                        cancel.Token.ThrowIfCancellationRequested();
                        var error = agentTools.ValidateProposal(operation, proposal);
                        if (error != null)
                        {
                            if (owner == personalityWindow && version == personalityVersion) ShowTaskResult(error.Text);
                            return;
                        }
                    }
                    finally { socialRequest = null; }
                }
            }
            var items = (await todos.ListAsync()).Where(item => !item.Completed).OrderBy(item => item.Date).ToArray();
            if (owner != personalityWindow || version != personalityVersion) { agentTools.Reject(operation); return; }
            if (!agentTools.TryPresent(operation, ToolAccess.Write, delegate {
                if (items.Length == 0)
                {
                    agentTools.Reject(operation);
                    ShowTaskResult(rename ? "没有可修改标题的待办。" : "没有可完成的待办。");
                    return;
                }
                var window = new Window { Title = "确认" + action, Owner = owner, Width = 520,
                    SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner };
                var panel = FormPanel();
                window.Content = panel;
                panel.Children.Add(Label(rename ? "选择要修改标题的待办" : "选择要完成的待办"));
                var choices = new ListBox { MaxHeight = 250 };
                foreach (var item in items)
                    choices.Items.Add(item.Date + "  " + item.Title + "\n" + item.RequestId.ToString("D"));
                panel.Children.Add(choices);
                var original = rename ? Label("原标题与日期") : null;
                var entry = rename ? SocialBox(TodoTool.TitleLimit) : null;
                if (rename)
                {
                    panel.Children.Add(original);
                    panel.Children.Add(Label("新标题（1–200 字，单行）"));
                    entry.IsEnabled = false;
                    panel.Children.Add(entry);
                }
                var buttons = new WrapPanel();
                var confirm = new Button { Content = rename ? "确认修改" : "确认完成", IsEnabled = false };
                buttons.Children.Add(confirm);
                buttons.Children.Add(FormButton("拒绝", window.Close));
                buttons.Children.Add(FormButton("取消", window.Close));
                panel.Children.Add(buttons);
                AgentToolCall preview = null;
                TodoItem target = null;
                Action update = delegate {
                    preview = null;
                    if (target != null)
                    {
                        if (!rename) preview = CompleteTodoTool.Preview(target);
                        else
                        {
                            string title = entry.Text.Trim();
                            if (UpdateTodoTool.ValidChange(target.Title, title)) preview = UpdateTodoTool.Preview(target, title);
                        }
                    }
                    approval.Update(preview);
                    confirm.IsEnabled = preview != null;
                };
                if (rename) entry.TextChanged += delegate { update(); };
                choices.SelectionChanged += delegate {
                    target = choices.SelectedIndex < 0 ? null : items[choices.SelectedIndex];
                    if (rename)
                    {
                        original.Text = target == null ? "原标题与日期" : "原标题  " + target.Title + "\n日期  " + target.Date;
                        entry.IsEnabled = target != null;
                        entry.Text = target == null ? "" : target.Title;
                    }
                    update();
                };
                bool saving = false;
                window.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e) { e.Cancel = saving; };
                window.Closed += delegate {
                    approval.Revoke();
                    if (!attempted) agentTools.Reject(operation);
                    todoPreviewOpen = false;
                };
                confirm.Click += async delegate {
                    if (attempted || preview == null) return;
                    attempted = saving = true;
                    panel.IsEnabled = false;
                    ToolResult result;
                    try
                    {
                        todoWrite = agentTools.ExecuteAsync(operation, preview, approval.Confirm());
                        result = await todoWrite;
                    }
                    finally { todoWrite = null; saving = false; }
                    window.Close();
                    if (owner == personalityWindow && version == personalityVersion &&
                        !agentTools.TryPresent(operation, ToolAccess.Write, () => ShowTaskResult(result.Text)))
                        ShowTaskResult("工具权限已变更，请重新预览。");
                };
                window.Show();
                opened = true;
            }))
            {
                agentTools.Reject(operation);
                ShowTaskResult("工具权限已变更，请重新预览。");
            }
        }
        catch (OutboundDenied)
        {
            agentTools.Reject(operation);
            if (owner == personalityWindow && version == personalityVersion) ShowTaskResult("本地数据政策已阻止请求。");
        }
        catch (Exception)
        {
            agentTools.Reject(operation);
            if (owner == personalityWindow && version == personalityVersion) ShowTaskResult("无法准备" + action + "预览，请稍后重试。");
        }
        finally { if (!opened) todoPreviewOpen = false; }
    }

    private async void OpenTodoList()
    {
        var window = new Window {
            Title = "独立待办", Owner = companionWindow, Width = 425, Height = 380,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var list = new TextBox {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Text = "正在读取待办…"
        };
        window.Content = list;
        window.Show();
        try
        {
            var items = await todos.ListAsync();
            list.Text = items.Length == 0 ? "暂无独立待办。" : String.Join("\n\n",
                items.OrderBy(item => item.Date).Select(item => item.Date + (item.Completed ? "  [已完成] " : "  [未完成] ") + item.Title));
        }
        catch (Exception) { list.Text = "无法读取独立待办，请检查存储权限或稍后重试。"; }
    }
}
