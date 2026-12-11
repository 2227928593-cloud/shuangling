using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

internal sealed partial class ShuanglingDesktop
{
    private LaunchPresets launchPresets;
    private bool launchPreviewOpen;

    private bool HandleLaunchIntent(string input)
    {
        string command = input.TrimEnd('。', '？', '?');
        if (command == LaunchPresets.UrlIntent || command == LaunchPresets.AppIntent)
        {
            RequestLaunch(command == LaunchPresets.UrlIntent ? ToolIntent.OpenUrl : ToolIntent.OpenApp);
            return true;
        }
        if (!command.StartsWith(LaunchPresets.UrlIntent, StringComparison.Ordinal) &&
            !command.StartsWith(LaunchPresets.AppIntent, StringComparison.Ordinal)) return false;
        ShowTaskResult("请仅发送「打开网页」或「打开应用」，再从本地预设选择目标。");
        return true;
    }

    private async void RequestLaunch(ToolIntent intent)
    {
        if (launchPreviewOpen || activeLocalApp != null || socialRequest != null)
        {
            SocialStatus("请先处理当前请求。");
            return;
        }
        bool web = intent == ToolIntent.OpenUrl;
        var owner = personalityWindow;
        int version = personalityVersion;
        var run = web ? null : BeginLocalApp("打开预设应用");
        Func<bool> current = () => owner == personalityWindow && version == personalityVersion &&
            (web || IsCurrentLocalApp(run));
        bool useModel = PersonaModel.Configured(identities.Data);
        var operation = agentTools.BeginRequest(intent, useModel);
        if (operation.Catalog.Count == 0)
        {
            ShowLaunchPreparation(run, LocalAppState.NotExecuted, agentTools.Reject(operation).Text);
            if (!web) ReleaseLocalApp(run);
            return;
        }

        if (web) launchPreviewOpen = true;
        bool opened = false;
        try
        {
            var catalog = await launchPresets.LoadAsync();
            if (!current()) { agentTools.Reject(operation); return; }
            var entries = catalog.Entries.Where(entry => entry.Tool == operation.ToolName).ToArray();
            string notices = String.Join("\n", catalog.Notices);
            if (entries.Length == 0)
            {
                agentTools.Reject(operation);
                ShowLaunchPreparation(run, LocalAppState.NotExecuted,
                    notices.Length == 0 ? "没有可用的本地启动预设。" : notices);
                return;
            }

            if (useModel)
            {
                if (socialRequest != null)
                {
                    agentTools.Reject(operation);
                    if (!web) PublishLocalApp(run, LocalAppState.NotExecuted, "请先处理当前请求。");
                    return;
                }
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
                            if (current()) ShowLaunchPreparation(run, LocalAppState.NotExecuted, error.Text);
                            return;
                        }
                    }
                    finally { socialRequest = null; }
                }
            }

            if (!current()) { agentTools.Reject(operation); return; }
            opened = agentTools.TryPresent(operation, ToolAccess.Write,
                () => ShowLaunchPreview(owner, version, operation, web, catalog.Version, entries, notices, run));
            if (!opened)
            {
                agentTools.Reject(operation);
                ShowLaunchPreparation(run, LocalAppState.NotExecuted, "工具权限已变更，请重新预览。");
            }
        }
        catch (OutboundDenied)
        {
            agentTools.Reject(operation);
            if (current()) ShowLaunchPreparation(run, LocalAppState.NotExecuted, "本地数据政策已阻止请求。");
        }
        catch (Exception)
        {
            agentTools.Reject(operation);
            if (current()) ShowLaunchPreparation(run, LocalAppState.Failed, "无法准备启动预览，请稍后重试。");
        }
        finally
        {
            if (!opened)
            {
                if (web) launchPreviewOpen = false;
                else ReleaseLocalApp(run);
            }
        }
    }

    private void ShowLaunchPreparation(LocalAppRun run, LocalAppState state, string text)
    {
        if (run == null) ShowTaskResult(text);
        else PublishLocalApp(run, state, text);
    }

    private void ShowLaunchPreview(Window owner, int version, AgentTools.Request operation, bool web,
        string configVersion, LaunchPresets.Preset[] entries, string notices, LocalAppRun run)
    {
        var approval = new ToolApproval(operation.RequestId);
        var window = new Window {
            Title = web ? "确认打开网页" : "确认打开应用", Owner = owner, Width = 540,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var panel = FormPanel();
        window.Content = panel;
        panel.Children.Add(Label(web ? "网页审批只覆盖交给默认浏览器的初始 URL。" : "应用审批绑定路径而非二进制身份。"));
        var choices = new ListBox { MaxHeight = 220 };
        foreach (var entry in entries)
            choices.Items.Add(Label(entry.Name + "  [" + entry.Id + "]\n" + entry.Target));
        panel.Children.Add(choices);
        var target = new TextBox {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 100,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        panel.Children.Add(target);
        var buttons = new WrapPanel();
        var confirm = new Button { Content = "确认打开", IsEnabled = false };
        buttons.Children.Add(confirm);
        buttons.Children.Add(FormButton("拒绝", window.Close));
        buttons.Children.Add(FormButton("取消", window.Close));
        panel.Children.Add(buttons);
        if (notices.Length != 0)
            panel.Children.Add(new ScrollViewer { Content = Label(notices), MaxHeight = 110 });

        if (!web)
        {
            choices.SelectionChanged += delegate {
                target.Text = choices.SelectedIndex < 0 ? "" : entries[choices.SelectedIndex].Target;
            };
            BindLocalAppPreview(run, window, panel, choices, confirm, approval,
                index => entries[index].Preview(configVersion),
                (index, call, grant) => agentTools.ExecuteAsync(operation, call, grant, () => run.Started = true),
                () => agentTools.Reject(operation),
                publish => agentTools.TryPresent(operation, ToolAccess.Write, publish));
            return;
        }

        AgentToolCall preview = null;
        choices.SelectionChanged += delegate {
            var preset = choices.SelectedIndex < 0 ? null : entries[choices.SelectedIndex];
            target.Text = preset == null ? "" : preset.Target;
            preview = preset == null ? null : preset.Preview(configVersion);
            approval.Update(preview);
            confirm.IsEnabled = preview != null;
        };

        bool attempted = false, closed = false;
        window.Closed += delegate {
            closed = true;
            approval.Revoke();
            if (!attempted) agentTools.Reject(operation);
            launchPreviewOpen = false;
        };
        confirm.Click += async delegate {
            if (attempted || closed || preview == null) return;
            attempted = true;
            panel.IsEnabled = false;
            var result = await agentTools.ExecuteAsync(operation, preview, approval.Confirm());
            if (closed) return;
            window.Close();
            if (owner == personalityWindow && version == personalityVersion &&
                !agentTools.TryPresent(operation, ToolAccess.Write, () => ShowTaskResult(result.Text)))
                ShowTaskResult("工具权限已变更，请重新预览。");
        };
        window.Show();
    }
}
