using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

internal sealed partial class ShuanglingDesktop
{
    private bool focusPreviewOpen;

    private async void RequestStartFocus()
    {
        if (focusPreviewOpen || socialRequest != null) { SocialStatus("请先处理当前请求。"); return; }
        var owner = personalityWindow;
        int personaVersion = personalityVersion;
        bool useModel = PersonaModel.Configured(identities.Data);
        var operation = agentTools.BeginRequest(ToolIntent.StartFocus, useModel);
        var status = FocusSnapshot();
        if (status.State != FocusState.Idle)
        {
            agentTools.Reject(operation);
            ShowTaskResult("当前状态：" + status.ToLocalResult().Text);
            return;
        }
        if (operation.Catalog.Count == 0) { ShowTaskResult(agentTools.Reject(operation).Text); return; }

        focusPreviewOpen = true;
        bool opened = false;
        try
        {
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
                            if (owner == personalityWindow && personaVersion == personalityVersion) ShowTaskResult(error.Text);
                            return;
                        }
                    }
                    finally { socialRequest = null; }
                }
            }
            if (owner != personalityWindow || personaVersion != personalityVersion)
            {
                agentTools.Reject(operation);
                return;
            }
            if (!agentTools.TryPresent(operation, ToolAccess.Write, delegate {
                var currentStatus = FocusSnapshot();
                if (currentStatus.State != FocusState.Idle)
                {
                    agentTools.Reject(operation);
                    ShowTaskResult("当前状态：" + currentStatus.ToLocalResult().Text);
                    return;
                }
                ShowFocusPreview(owner, personaVersion, operation, currentStatus, focusStateVersion);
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
            if (owner == personalityWindow && personaVersion == personalityVersion) ShowTaskResult("本地数据政策已阻止请求。");
        }
        catch (Exception)
        {
            agentTools.Reject(operation);
            if (owner == personalityWindow && personaVersion == personalityVersion)
                ShowTaskResult("无法准备专注预览，请稍后重试。");
        }
        finally { if (!opened) focusPreviewOpen = false; }
    }

    private void ShowFocusPreview(Window owner, int personaVersion, AgentTools.Request operation,
        FocusStatusQuery.Snapshot status, int stateVersion)
    {
        var approval = new ToolApproval(operation.RequestId);
        var window = new Window { Title = "确认开始专注", Owner = owner, Width = 340,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var panel = FormPanel();
        window.Content = panel;
        panel.Children.Add(Label("当前状态：" + status.ToLocalResult().Text));
        var durations = new ComboBox { ItemsSource = StartFocusTool.Durations, SelectedItem = StartFocusTool.DefaultMinutes };
        panel.Children.Add(Label("专注时长（分钟）"));
        panel.Children.Add(durations);
        AgentToolCall preview = null;
        Action update = () => {
            preview = StartFocusTool.Preview((int)durations.SelectedItem, stateVersion);
            approval.Update(preview);
        };
        update();
        durations.SelectionChanged += delegate { update(); };

        var buttons = new WrapPanel();
        var confirm = new Button { Content = "确认开始" };
        buttons.Children.Add(confirm);
        buttons.Children.Add(FormButton("拒绝", window.Close));
        buttons.Children.Add(FormButton("取消", window.Close));
        panel.Children.Add(buttons);

        bool attempted = false, closed = false;
        window.Closed += delegate {
            closed = true;
            approval.Revoke();
            if (!attempted) agentTools.Reject(operation);
            focusPreviewOpen = false;
        };
        confirm.Click += async delegate {
            if (attempted || closed) return;
            attempted = true;
            panel.IsEnabled = false;
            var result = await agentTools.ExecuteAsync(operation, preview, approval.Confirm());
            if (closed) return;
            window.Close();
            if (owner == personalityWindow && personaVersion == personalityVersion &&
                !agentTools.TryPresent(operation, ToolAccess.Write, () => ShowTaskResult(result.Text)))
                ShowTaskResult("工具权限已变更，请重新预览。");
        };
        window.Show();
    }
}
