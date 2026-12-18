using System;
using System.Windows;
using System.Windows.Controls;

internal sealed partial class ShuanglingDesktop
{
    private AgentTaskScheduler agentScheduler;
    private ListBox scheduledTaskList;
    private long nextSchedulePollTick;

    private void InitializeScheduler(string directory)
    {
        agentScheduler = new AgentTaskScheduler(directory);
        desktopActions.SetScheduler(agentScheduler);
    }

    private FrameworkElement BuildSchedulerExpander()
    {
        var panel = new StackPanel { Margin = new Thickness(8, 5, 8, 8) };
        panel.Children.Add(Label("按每日时间自动触发（气泡提醒 / 读屏分析 / 多步自主执行），错过超过 5 分钟不补弹。"));

        scheduledTaskList = new ListBox { Height = 96, Margin = new Thickness(0, 4, 0, 6) };
        panel.Children.Add(scheduledTaskList);

        var rowActions = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        rowActions.Children.Add(FormButton("开关启用", delegate {
            var selected = scheduledTaskList.SelectedItem as ScheduledAgentTask;
            if (selected == null || agentScheduler == null) { SocialStatus("请先选择一条定时任务。"); return; }
            if (!agentScheduler.SetEnabled(selected.Id, !selected.Enabled)) { SocialStatus("定时任务状态保存失败。"); return; }
            RefreshScheduledTaskList();
            SocialStatus(selected.Enabled ? "已启用定时任务。" : "已停用定时任务。");
        }));
        rowActions.Children.Add(FormButton("立即试跑", delegate {
            var selected = scheduledTaskList.SelectedItem as ScheduledAgentTask;
            if (selected == null) { SocialStatus("请先选择一条定时任务。"); return; }
            ExecuteScheduledTask(selected);
        }));
        rowActions.Children.Add(FormButton("删除", delegate {
            var selected = scheduledTaskList.SelectedItem as ScheduledAgentTask;
            if (selected == null || agentScheduler == null) { SocialStatus("请先选择一条定时任务。"); return; }
            if (!agentScheduler.Remove(selected.Id)) { SocialStatus("定时任务删除失败。"); return; }
            RefreshScheduledTaskList();
            SocialStatus("已删除定时任务。");
        }));
        panel.Children.Add(rowActions);

        panel.Children.Add(Label("新增定时任务"));
        var nameBox = SocialBox(40);
        nameBox.ToolTip = "任务名称，例如：晚间整理桌面";
        var timeBox = SocialBox(10);
        timeBox.Text = "21:00";
        var modeBox = new ComboBox { Margin = new Thickness(0, 2, 0, 5) };
        modeBox.Items.Add(new ComboBoxItem { Content = "气泡提醒（离线可用）", Tag = "notify" });
        modeBox.Items.Add(new ComboBoxItem { Content = "读屏分析（读桌面并视觉分析）", Tag = "observe" });
        modeBox.Items.Add(new ComboBoxItem { Content = "自主执行（多步控电脑任务）", Tag = "agent" });
        modeBox.SelectedIndex = 0;
        var goalBox = SocialBox(240);
        goalBox.ToolTip = "提醒内容或要自主执行的目标";

        panel.Children.Add(Label("名称"));
        panel.Children.Add(nameBox);
        panel.Children.Add(Label("每日时间（HH:mm，24 小时制）"));
        panel.Children.Add(timeBox);
        panel.Children.Add(Label("执行模式"));
        panel.Children.Add(modeBox);
        panel.Children.Add(Label("提醒内容 / 任务目标"));
        panel.Children.Add(goalBox);

        panel.Children.Add(FormButton("添加定时任务", delegate {
            if (agentScheduler == null) return;
            int hour, minute;
            if (!AgentTaskScheduler.TryParseTime(timeBox.Text, out hour, out minute))
            {
                SocialStatus("时间格式请填写 HH:mm，例如 21:00。");
                return;
            }
            string goal = goalBox.Text.Trim();
            if (goal.Length == 0)
            {
                SocialStatus("请填写提醒内容或任务目标。");
                return;
            }
            var chosenMode = modeBox.SelectedItem as ComboBoxItem;
            string mode = chosenMode != null ? (string)chosenMode.Tag : "notify";
            try
            {
                agentScheduler.Add(nameBox.Text.Trim(), hour, minute, mode, goal);
                nameBox.Clear();
                goalBox.Clear();
                RefreshScheduledTaskList();
                SocialStatus("定时自主任务已保存。");
            }
            catch (Exception error)
            {
                SocialStatus(error.Message);
            }
        }));

        RefreshScheduledTaskList();
        return new Expander
        {
            Header = "定时自主任务调度",
            Content = panel,
            Margin = new Thickness(0, 8, 0, 0)
        };
    }

    private void RefreshScheduledTaskList()
    {
        if (scheduledTaskList == null || agentScheduler == null) return;
        scheduledTaskList.ItemsSource = agentScheduler.List();
    }

    private void PollScheduledTasksTick(long clockNow)
    {
        if (taskManager.Halted || agentScheduler == null || clockNow < nextSchedulePollTick) return;
        nextSchedulePollTick = clockNow + 15000;
        if (identities == null || identities.Data.Quiet || CompanionQuiet || lifeSleeping)
        {
            agentScheduler.ClearWaiting();
            return;
        }

        ScheduledAgentTask due;
        try { due = agentScheduler.TakeDue(DateTime.Now, taskManager.Busy || socialRequest != null); }
        catch (InvalidOperationException error) { SocialStatus(error.Message); return; }
        if (due == null) return;
        RefreshScheduledTaskList();
        events.Publish(due.Mode == "notify" ? TriggerKind.Schedule : TriggerKind.Observation,
            !taskManager.Busy && socialRequest == null, () => ExecuteScheduledTask(due));
    }

    private void ExecuteScheduledTask(ScheduledAgentTask task)
    {
        if (task == null || RuntimeBlocked()) return;
        if (socialRequest != null) { SocialStatus("当前任务尚未结束，请稍后试跑。"); return; }
        if (task.Mode == "notify")
        {
            RecordRun("提醒 · " + task.Name, "notified");
            string msg = String.IsNullOrEmpty(task.Goal) ? ("到点啦：" + task.Name) : task.Goal;
            SocialRender(new PersonaReply { Text = msg, Emotion = "happy", Action = "wave", Initiate = true }, true);
            return;
        }
        if (task.Mode == "observe")
        {
            Navigate(Page.Execute);
            RequestDesktopPerception(task.Goal, task.Name);
            return;
        }
        if (task.Mode == "agent")
        {
            if (!PersonaModel.Configured(identities.Data))
            {
                RecordRun("定时执行 · " + task.Name + "（未配置模型）", "notified");
                SocialRender(new PersonaReply
                {
                    Text = "定时任务「" + task.Name + "」到点啦，但还没配置模型 API，先提醒你一下：" + task.Goal,
                    Emotion = "calm",
                    Action = "inspect",
                    Initiate = true
                }, true);
                return;
            }
            Navigate(Page.Execute);
            RequestAgentTask(task.Goal, task.Name);
        }
    }
}
