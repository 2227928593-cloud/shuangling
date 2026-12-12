using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

internal sealed partial class ShuanglingDesktop
{
    private AgentWorkflowStore agentWorkflows;
    private ListBox workflowList;

    private void InitializeWorkflows(string directory)
    {
        agentWorkflows = new AgentWorkflowStore(directory);
        desktopActions.SetWorkflows(agentWorkflows);
    }

    private FrameworkElement BuildWorkflowExpander()
    {
        var panel = new StackPanel { Margin = new Thickness(8, 5, 8, 8) };
        panel.Children.Add(Label("无需配置大模型 API，一键连跑多步本地桌面操作（遵循相同权限分级与急停保护）。"));

        workflowList = new ListBox { Height = 96, Margin = new Thickness(0, 4, 0, 6) };
        var detailLabel = Label("选择一条工作流查看说明。");
        workflowList.SelectionChanged += delegate {
            var wf = workflowList.SelectedItem as AgentWorkflow;
            detailLabel.Text = wf == null ? "选择一条工作流查看说明。"
                : (String.IsNullOrEmpty(wf.Description) ? wf.Name : wf.Description);
        };
        panel.Children.Add(workflowList);
        panel.Children.Add(detailLabel);

        var buttons = new WrapPanel { Margin = new Thickness(0, 4, 0, 6) };
        buttons.Children.Add(FormButton("运行选中工作流", delegate {
            var wf = workflowList.SelectedItem as AgentWorkflow;
            if (wf == null) { SocialStatus("请先选择一条工作流。"); return; }
            RunWorkflowFromUi(wf);
        }));
        buttons.Children.Add(FormButton("删除自定义工作流", delegate {
            var wf = workflowList.SelectedItem as AgentWorkflow;
            if (wf == null || agentWorkflows == null) { SocialStatus("请先选择一条工作流。"); return; }
            if (wf.BuiltIn) { SocialStatus("内置工作流不可删除。"); return; }
            agentWorkflows.RemoveCustom(wf.Id);
            RefreshWorkflowList();
            SocialStatus("已删除自定义工作流。");
        }));
        panel.Children.Add(buttons);

        panel.Children.Add(Label("快速新建「网页组一键打开」工作流"));
        var nameBox = SocialBox(40);
        var urlsBox = SocialBox(600, 48);
        urlsBox.ToolTip = "每行一个 https:// 网址，最多 5 个";
        panel.Children.Add(Label("名称"));
        panel.Children.Add(nameBox);
        panel.Children.Add(Label("网址列表（每行一个，最多 5 个）"));
        panel.Children.Add(urlsBox);
        panel.Children.Add(FormButton("保存为工作流", delegate {
            if (agentWorkflows == null) return;
            var rawLines = (urlsBox.Text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim()).Where(s => s.Length > 0).Take(5).ToArray();
            if (rawLines.Length == 0) { SocialStatus("请至少填写一个有效网址。"); return; }
            var normalizedUrls = new List<object>();
            foreach (var raw in rawLines)
            {
                string norm;
                if (!DesktopActions.TryValidateWebUrl(raw, out norm))
                {
                    SocialStatus("网址无效（仅支持 http/https）：" + raw);
                    return;
                }
                normalizedUrls.Add(norm);
            }
            try
            {
                var steps = new List<WorkflowStep> {
                    new WorkflowStep("open_url", new Dictionary<string, object> { { "urls", normalizedUrls.ToArray() } })
                };
                agentWorkflows.SaveCustom(nameBox.Text.Trim(), "一键打开 " + normalizedUrls.Count + " 个常用网页。", steps);
                nameBox.Clear();
                urlsBox.Clear();
                RefreshWorkflowList();
                SocialStatus("自定义工作流已保存。");
            }
            catch (Exception error)
            {
                SocialStatus(error.Message);
            }
        }));

        RefreshWorkflowList();
        return new Expander
        {
            Header = "一键个人工作流（离线可用）",
            Content = panel,
            Margin = new Thickness(0, 8, 0, 0)
        };
    }

    private void RefreshWorkflowList()
    {
        if (workflowList == null || agentWorkflows == null) return;
        workflowList.ItemsSource = agentWorkflows.List();
        if (workflowList.Items.Count > 0 && workflowList.SelectedIndex < 0)
            workflowList.SelectedIndex = 0;
    }

    private async void RunWorkflowFromUi(AgentWorkflow workflow)
    {
        if (socialRequest != null)
        {
            SocialStatus("当前已有任务在运行，可点「停止执行」或按 Ctrl+Shift+F12 急停。");
            return;
        }
        var request = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        socialRequest = request;
        if (stopAgentButton != null) stopAgentButton.IsEnabled = true;

        var window = personalityWindow;
        int revision = personalityVersion;
        var lines = new List<string> { "正在运行工作流：「" + workflow.Name + "」…" };
        ShowTaskResult(String.Join("\n", lines));
        SocialStatus("工作流运行中…");

        try
        {
            var result = await AgentWorkflowStore.RunAsync(
                workflow,
                desktopActions,
                identities != null && identities.Data.AutoControl,
                (step, risk, tool, argsText) => Dispatcher.InvokeAsync(() => {
                    string levelLabel = risk == ActionRiskLevel.HighRisk ? "高风险操作（必须确认）" : "常规桌面操作";
                    string prompt = "工作流「" + workflow.Name + "」第 " + step + " 步 · " + levelLabel + "\n\n" +
                        "动作：" + tool + "\n参数：" + argsText + "\n\n是否允许执行？";
                    var owner = personalityWindow ?? (Window)this;
                    return MessageBox.Show(owner, prompt, "霜铃 · 工作流确认",
                        MessageBoxButton.YesNo,
                        risk == ActionRiskLevel.HighRisk ? MessageBoxImage.Warning : MessageBoxImage.Question) == MessageBoxResult.Yes;
                }).Task,
                stepLine => Dispatcher.InvokeAsync(() => {
                    if (revision != personalityVersion || window != personalityWindow) return;
                    lines.Add(stepLine);
                    ShowTaskResult(String.Join("\n\n", lines));
                }),
                request.Token);

            if (revision != personalityVersion || window != personalityWindow) return;
            ShowTaskResult("工作流「" + workflow.Name + "」" + (result.Completed ? "已完成" : "已结束") + "：\n\n" + result.Summary);
            SocialRender(new PersonaReply
            {
                Text = result.Completed ? ("工作流「" + workflow.Name + "」跑完啦！") : ("工作流「" + workflow.Name + "」已停止。"),
                Emotion = result.Completed ? "happy" : "calm",
                Action = result.Completed ? "jump" : "inspect",
                Initiate = true
            }, false);
            SocialStatus(result.Completed ? "工作流执行完成。" : "工作流未全部完成。");
        }
        catch (OperationCanceledException)
        {
            if (revision == personalityVersion && window == personalityWindow)
                SocialStatus("工作流已取消或超时。");
        }
        catch (Exception)
        {
            if (revision == personalityVersion && window == personalityWindow)
                SocialStatus("工作流执行失败。");
        }
        finally
        {
            if (socialRequest == request) socialRequest = null;
            if (stopAgentButton != null) stopAgentButton.IsEnabled = false;
            request.Dispose();
        }
    }
}
