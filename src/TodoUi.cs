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

    private async void RequestTodo(string title)
    {
        if (socialRequest != null) { SocialStatus("她还在处理上一条消息。"); return; }
        DateTime date = DateTime.Today.AddDays(1);
        if (!PersonaModel.Configured(identities.Data))
        {
            ShowTodoApproval(title, date);
            return;
        }

        var owner = personalityWindow;
        int revision = personalityVersion;
        var request = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        socialRequest = request;
        try
        {
            SocialStatus("正在准备待办预览…");
            var proposal = await personaModel.ProposeTodoToolAsync(identities.Data, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (owner != personalityWindow || revision != personalityVersion) return;
            if (proposal.Name != TodoTool.Name || proposal.Arguments.Count != 0)
            {
                SocialStatus("模型建议无效。可以点击「添加明日待办」手动填写。");
                return;
            }
        }
        catch (Exception)
        {
            if (owner == personalityWindow && revision == personalityVersion)
                SocialStatus("无法获取模型建议。可以点击「添加明日待办」手动填写。");
            return;
        }
        finally { socialRequest = null; request.Dispose(); }
        SocialStatus("");
        ShowTodoApproval(title, date);
    }

    private void ShowTodoApproval(string title, DateTime date)
    {
        var approval = new ToolApproval();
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
        buttons.Children.Add(save);
        buttons.Children.Add(reject);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        panel.Children.Add(status);

        AgentToolCall preview = null;
        Action update = delegate {
            string value = entry.Text.Trim();
            preview = TodoTool.ValidTitle(value) ? TodoTool.Preview(value, date) : null;
            approval.Update(preview);
            save.IsEnabled = preview != null;
            status.Text = preview == null ? "请输入 1–200 字的单行事项。" : "";
        };
        entry.TextChanged += delegate { update(); };
        update();

        bool saving = false;
        window.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs args) {
            if (saving) args.Cancel = true;
        };
        window.Closed += delegate { preview = null; approval.Update(null); };
        window.Loaded += delegate { entry.Focus(); };

        save.Click += async delegate {
            if (saving || preview == null) return;
            var grant = approval.Confirm();
            saving = true;
            entry.IsEnabled = save.IsEnabled = reject.IsEnabled = cancel.IsEnabled = false;
            status.Text = "正在保存…";
            ToolResult result;
            try
            {
                todoWrite = agentTools.ExecuteWriteAsync(approval.RequestId, preview, grant);
                result = await todoWrite;
            }
            catch (Exception)
            {
                result = new ToolResult(ToolStatus.Failed, "待办保存失败，请稍后重试。");
            }
            finally { todoWrite = null; saving = false; }
            if (result.Status == ToolStatus.Success)
            {
                ShowTaskResult(result.Text);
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
                items.OrderBy(item => item.Date).Select(item => item.Date + "  " + item.Title));
        }
        catch (Exception) { list.Text = "无法读取独立待办，请检查存储权限或稍后重试。"; }
    }
}
