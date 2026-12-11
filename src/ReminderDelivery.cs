using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

internal sealed partial class ShuanglingDesktop
{
    private const int PowerBroadcast = 0x0218, SuspendEvent = 4, ResumeCritical = 6,
        ResumeSuspend = 7, ResumeAutomatic = 18;
    private Func<ReminderTime> reminderClock = ReminderTime.Read;
    private ReminderLedger reminderLedger;
    private ReminderDeadline focusDeadline;
    private ReminderTime lastReminderPowerSample;
    private bool waitingForResume, focusClockConflict;
    private int reminderGeneration;
    private bool reminderSaveFailed, focusDiarySaveFailed;
    private TextBlock reminderStorageStatus;
    private bool reminderBubble, reminderVoice;

    private void InitializeReminderDelivery()
    {
        reminderLedger = new ReminderLedger(new ReminderFiles(Path.GetDirectoryName(companionFile)));
        lastReminderPowerSample = reminderClock();
        LoadReminderLedger();
    }

    private async void LoadReminderLedger()
    {
        var ledger = reminderLedger;
        DateTime utc = reminderClock().Utc;
        if (!await Task.Run(() => ledger.Load(utc)).ConfigureAwait(false))
            await Dispatcher.InvokeAsync(() => SetReminderStorageStatus(false));
    }

    private void SetReminderStorageStatus(bool saved)
    {
        reminderSaveFailed = !saved;
        RefreshReminderStorageStatus();
    }

    private void RefreshReminderStorageStatus()
    {
        if (reminderStorageStatus == null) return;
        string reminder = reminderSaveFailed ? "计时提醒无法保存，计时仍会继续。" : "";
        string diary = focusDiarySaveFailed ? "专注完成记录暂时无法保存。" : "";
        reminderStorageStatus.Text = reminder + diary;
        reminderStorageStatus.Visibility = reminderStorageStatus.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetFocusDeadline(ReminderTime start, TimeSpan duration)
    {
        focusUntil = start.Utc + duration;
        focusDeadline = new ReminderDeadline(focusUntil, start);
        focusClockConflict = false;
        reminderLedger.SetActive(new ReminderKey(focusSessionId, breakTime ? ReminderPhase.Break : ReminderPhase.Focus));
    }

    private void ClearFocusDeadline()
    {
        focusUntil = DateTime.MinValue;
        reminderLedger.SetActive(null);
    }

    private void InvalidateReminder()
    {
        Interlocked.Increment(ref reminderGeneration);
        InvalidateNextStudyTask();
    }

    private void SuspendReminder()
    {
        waitingForResume = true;
        InvalidateReminder();
        if (reminderBubble && speechWindow != null && speechWindow.IsVisible) speechWindow.Hide();
        reminderBubble = false;
        if (reminderVoice) CancelSpeech();
    }

    private bool ObserveReminderPower(ReminderTime now)
    {
        if (now.Valid && lastReminderPowerSample.Valid && !now.SamePowerInterval(lastReminderPowerSample))
            SuspendReminder();
        if (now.Valid) lastReminderPowerSample = now;
        return !waitingForResume;
    }

    private void ResumeReminder(ReminderTime now)
    {
        SuspendReminder();
        waitingForResume = false;
        lastReminderPowerSample = now;
        if (focusUntil == DateTime.MinValue) return;
        if (focusUntil <= now.Utc)
        {
            focusStateVersion++;
            if (!breakTime) RecordCompletedFocus();
            breakTime = false;
            ClearFocusDeadline();
        }
        else
        {
            // Prove that the two elapsed clocks agree on UTC across the
            // suspend before re-anchoring a deadline that is still ahead.
            focusClockConflict |= !now.AgreesWithUtc(focusDeadline.Anchor);
            focusDeadline = new ReminderDeadline(focusUntil, now);
        }
        RefreshFocusStatus();
    }

    private void HandleReminderPower(int message, IntPtr value)
    {
        if (message != PowerBroadcast) return;
        int kind = value.ToInt32();
        if (kind == SuspendEvent) SuspendReminder();
        else if (kind == ResumeAutomatic || kind == ResumeCritical || (kind == ResumeSuspend && waitingForResume))
            ResumeReminder(reminderClock());
    }

    private void RecordCompletedFocus()
    {
        focusDiarySaveFailed = !AddMemory("完成一轮专注" +
            (String.IsNullOrWhiteSpace(companion.Subject) ? "。" : " · " + companion.Subject), false);
        RefreshReminderStorageStatus();
    }

    private async void SubmitReminder(ReminderKey key, ReminderDeadline deadline, DateTime occurredAt)
    {
        int generation = Volatile.Read(ref reminderGeneration);
        int stateVersion = focusStateVersion;
        int studyRevision = studyTaskRevision;
        string studyDay = key.Phase == ReminderPhase.Focus && companion.PrepareNextStudyTask
            ? DateTime.Today.ToString("yyyy-MM-dd") : null;
        if (studyDay != null && studyDay != companion.Day) studyDay = null;
        var ledger = reminderLedger;
        var readClock = reminderClock;
        var result = await Task.Run(() => ledger.Commit(key, deadline.DueUtc, () => {
            var now = readClock();
            return generation == Volatile.Read(ref reminderGeneration) && deadline.IsOpen(now) ? now : default(ReminderTime);
        })).ConfigureAwait(false);
        if (Dispatcher.HasShutdownStarted) return;
        await Dispatcher.InvokeAsync(() => {
            if (result == ReminderCommit.Failed) SetReminderStorageStatus(false);
            if (result != ReminderCommit.Committed) return;
            SetReminderStorageStatus(true);
            if (!CanPresentReminder(generation, stateVersion, deadline)) return;
            bool focus = key.Phase == ReminderPhase.Focus;
            string notice = focus ? "专注完成，休息五分钟。" : "休息结束。";
            try
            {
                string prompt = focus ? LocalEventPrompt(new SystemEvent(key.SessionId,
                    SystemEventKind.FocusCompleted, occurredAt)) : null;
                if (!CanPresentReminder(generation, stateVersion, deadline)) return;
                Say(prompt == null ? notice : notice + "\n" + prompt, Wave, true,
                    () => CanPresentReminder(generation, stateVersion, deadline));
                if (studyDay != null)
                    Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
                        new Action(() => PrepareNextStudyTask(key.SessionId, deadline, studyRevision, studyDay)));
            }
            catch (Exception)
            {
                // The ledger already consumed this opportunity. A failed
                // presentation leaves the durable mark in place.
            }
        });
    }

    private bool CanPresentReminder(int generation, int version, ReminderDeadline deadline)
    {
        var now = reminderClock();
        bool awake = ObserveReminderPower(now);
        return awake && generation == Volatile.Read(ref reminderGeneration) && version == focusStateVersion &&
            pausedSeconds == 0 && handle != IntPtr.Zero && IsVisible && deadline.IsOpen(now);
    }
}
