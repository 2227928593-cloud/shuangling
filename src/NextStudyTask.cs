using System;
using System.Linq;
using System.Security;
using System.Windows;
using System.Windows.Controls;

internal sealed partial class ShuanglingDesktop
{
    private int studyTaskRevision;
    private DayTask nextStudyTask;
    private CheckBox nextStudySwitch;
    private TextBlock nextStudyCard, nextStudySaveStatus;
    private bool nextStudySaveFailed;

    private void AddNextStudyTaskControls(Panel panel)
    {
        nextStudySwitch = Option("专注结束时准备下一件学习任务", companion.PrepareNextStudyTask, SetNextStudyTask);
        panel.Children.Add(nextStudySwitch);
        panel.Children.Add(Label("正常到点后，仅在此页显示今日第一件未完成的任务。"));
        nextStudySaveStatus = Label("");
        panel.Children.Add(nextStudySaveStatus);
        nextStudyCard = Label("");
        nextStudyCard.Visibility = Visibility.Collapsed;
        nextStudyCard.Padding = new Thickness(8);
        nextStudyCard.Background = SystemColors.ControlBrush;
        nextStudyCard.Foreground = SystemColors.ControlTextBrush;
        panel.Children.Add(nextStudyCard);
        RefreshNextStudySetting();
        RefreshNextStudyTask();
    }

    private void SetNextStudyTask(bool enabled)
    {
        InvalidateNextStudyTask();
        companion.PrepareNextStudyTask = enabled;
        try { nextStudySaveFailed = !SaveCompanion(false); }
        catch (InvalidOperationException) { nextStudySaveFailed = true; }
        catch (SecurityException) { nextStudySaveFailed = true; }
        if (nextStudySaveFailed) companion.PrepareNextStudyTask = false;
        RefreshNextStudySetting();
    }

    private void RefreshNextStudySetting()
    {
        if (nextStudySwitch == null) return;
        nextStudySwitch.IsChecked = companion.PrepareNextStudyTask;
        nextStudySaveStatus.Text = nextStudySaveFailed
            ? "无法保存设置，本次运行已停用。先前保存的设置未更新。" : "";
        nextStudySaveStatus.Visibility = nextStudySaveFailed ? Visibility.Visible : Visibility.Collapsed;
    }

    private void InvalidateNextStudyTask()
    {
        studyTaskRevision++;
        nextStudyTask = null;
        RefreshNextStudyTask();
    }

    private void PrepareNextStudyTask(Guid sessionId, ReminderDeadline deadline, int revision, string day)
    {
        // This runs on the dispatcher after the existing reminder attempt.
        if (!companion.PrepareNextStudyTask || nextStudyTask != null || revision != studyTaskRevision ||
            sessionId != focusSessionId || !breakTime || pausedSeconds != 0 || waitingForResume ||
            day != companion.Day || day != DateTime.Today.ToString("yyyy-MM-dd") ||
            !deadline.IsOpen(reminderClock()) || companion.Tasks == null)
            return;

        var task = companion.Tasks.FirstOrDefault(item => item != null && !item.Done);
        if (task == null || String.IsNullOrWhiteSpace(task.Text)) return;
        nextStudyTask = task;
        RefreshNextStudyTask();
    }

    private void RefreshNextStudyTask()
    {
        if (nextStudyTask != null && (!companion.PrepareNextStudyTask || nextStudyTask.Done || !breakTime ||
            pausedSeconds != 0 || focusUntil <= reminderClock().Utc ||
            companion.Day != DateTime.Today.ToString("yyyy-MM-dd")))
            nextStudyTask = null;

        if (nextStudyCard == null) return;
        var visibility = nextStudyTask == null ? Visibility.Collapsed : Visibility.Visible;
        if (nextStudyCard.Visibility == visibility) return;
        nextStudyCard.Text = nextStudyTask == null ? "" :
            "下一件 · " + nextStudyTask.Text + "\n今天清单中第一件未完成。";
        nextStudyCard.Visibility = visibility;
    }
}
