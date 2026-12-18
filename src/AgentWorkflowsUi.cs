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

        panel.Children.Add(FormButton("学习 · 查看今日首项并专注 25 分钟", StartStudyWorkflow));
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
            if (!agentWorkflows.RemoveCustom(wf.Id)) { SocialStatus("工作流删除失败，请检查目录写入权限。"); return; }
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

    private void StartStudyWorkflow()
    {
        int generation = taskManager.Generation;
        if (taskManager.Busy || socialRequest != null || FocusSnapshot().State != FocusState.Idle)
        {
            SocialStatus("请先结束当前任务或专注计时。");
            return;
        }
        var item = companion.Day == DateTime.Today.ToString("yyyy-MM-dd") && companion.Tasks != null
            ? companion.Tasks.FirstOrDefault(t => t != null && !t.Done) : null;
        string title = item == null ? "今日没有待完成的学习任务，可自由专注。" : "今日第一项 · " + item.Text;
        if (MessageBox.Show(personalityWindow, title + "\n开始 25 分钟专注？", "学习工作流",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            RecordRun("学习 · 启动专注", "user_denied");
            return;
        }
        if (generation != taskManager.Generation || taskManager.Busy || socialRequest != null || FocusSnapshot().State != FocusState.Idle)
        {
            SocialStatus("任务状态已变化，未启动专注。");
            return;
        }
        StartFocus(25);
        ShowTaskResult(title + "\n已启动 25 分钟专注。");
        RecordRun("学习 · 启动专注", "completed");
    }

    private async void RunWorkflowFromUi(AgentWorkflow workflow)
    {
        if (RuntimeBlocked()) return;
        if (socialRequest != null)
        {
            SocialStatus("当前已有任务在运行，" + StopHint + "。");
            return;
        }
        string reason = "failed";
        var request = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        taskManager.Begin(RunSource.Workflow, workflow.Name, identities.Active.Id, request, workflow.Steps.Count).Phase = RunPhase.Running;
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
                    if (request.IsCancellationRequested) return false;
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
                    if (socialRequest != request) return;
                    lines.Add(stepLine);
                    SocialStatus("工作流 · 第 " + (lines.Count - 1) + " / " + workflow.Steps.Count + " 步");
                    ShowTaskResult(String.Join("\n\n", lines));
                }),
                request.Token, taskManager.Current);
            reason = result.Reason;

            if (revision != personalityVersion || window != personalityWindow) return;
            ShowTaskResult("工作流「" + workflow.Name + "」" + (result.Completed ? "已完成" : "已结束") + "：\n\n" + result.Summary);
            SocialRender(new PersonaReply
            {
                Text = result.Completed ? ("工作流「" + workflow.Name + "」跑完啦！") : ("工作流「" + workflow.Name + "」已停止。"),
                Emotion = result.Completed ? "happy" : "calm",
                Action = result.Completed ? "jump" : "inspect",
                Initiate = true
            }, false);
            SocialStatus("工作流 · " + AgentRunLog.Status(reason));
        }
        catch (OperationCanceledException)
        {
            reason = taskManager.Current.Finish("cancelled");
            if (revision == personalityVersion && window == personalityWindow)
                SocialStatus("工作流 · " + AgentRunLog.Status(reason) + "，已提交的操作不会撤回。");
        }
        catch (Exception)
        {
            if (revision == personalityVersion && window == personalityWindow)
                SocialStatus("工作流执行失败。");
        }
        finally
        {
            reason = taskManager.End(request, reason);
            RecordRun("工作流 · " + workflow.Name, reason);
            if (socialRequest == request) socialRequest = null;
            if (stopAgentButton != null) stopAgentButton.IsEnabled = false;
            request.Dispose();
        }
    }
}
