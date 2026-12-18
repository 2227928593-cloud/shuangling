using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

internal sealed partial class ShuanglingDesktop
{
    private const int EmergencyHotkeyId = 0x534C;
    private const int WmHotkey = 0x0312;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint VkF12 = 0x7B;

    private readonly DesktopActions desktopActions = new DesktopActions();
    private readonly AutonomousWatcher autonomousWatcher = new AutonomousWatcher();
    private AgentRunLog agentRunLog;
    private CheckBox autoControlOption, autonomousWatchOption;
    private CheckBox pythonPlannerOption, pythonMemoryOption, nativeToolsOption;
    private Button stopAgentButton, emergencyToggle;
    private readonly LocalEventDispatcher events = new LocalEventDispatcher();
    private readonly AgentTaskManager taskManager = new AgentTaskManager();

    private void SetEmergencyStop(bool halt)
    {
        if (agentTools != null) agentTools.Suspend(halt);
        OutboundPolicy.Invalidate();
        if (halt)
        {
            InvalidateLocalApp();
            socialEvent = null;
            taskManager.Halt();
            if (agentScheduler != null) agentScheduler.Suspend(DateTime.Now);
            ClearAutonomousSuggestion();
            if (socialRequest != null) socialRequest.Cancel();
        }
        else
        {
            if (agentScheduler != null) agentScheduler.Suspend(DateTime.Now);
            taskManager.Resume();
        }
        if (emergencyToggle != null)
        {
            emergencyToggle.Content = halt ? "恢复调度" : "全部急停";
            emergencyToggle.Visibility = halt || assistantTabs.IsVisible || stopAgentButton.IsEnabled
                ? Visibility.Visible : Visibility.Collapsed;
        }
        SocialStatus(halt ? "调度已停止，已提交的操作可能仍会完成。" : "已恢复调度，未重放已取消任务。");
    }

    private bool RuntimeBlocked()
    {
        if (!taskManager.Busy) return false;
        SocialStatus(taskManager.Halted ? "调度已停止，请先恢复调度。" : "已有任务正在运行。");
        return true;
    }
    private Border autonomousBanner;
    private TextBlock autonomousBannerText;
    private MenuItem autonomousActionMenuItem;
    private AutonomousSignal pendingAutonomousSignal;
    private bool emergencyHotkeyRegistered;
    private long nextAutonomousWatchTick;
    private bool autonomousWatchBusy;

    private void InitializeAgentFeatures(string directory)
    {
        agentRunLog = new AgentRunLog(directory);
        InitializeScheduler(directory);
        InitializeWorkflows(directory);
        autonomousActionMenuItem = new MenuItem
        {
            Header = "查看待处理建议",
            Visibility = Visibility.Collapsed
        };
        autonomousActionMenuItem.Click += delegate { Navigate(Page.Execute); };
    }

    private void RegisterEmergencyStopHotkey(HwndSource source)
    {
        if (source == null || handle == IntPtr.Zero || emergencyHotkeyRegistered) return;
        source.AddHook(HandleEmergencyHotkey);
        emergencyHotkeyRegistered = RegisterHotKey(handle, EmergencyHotkeyId, ModControl | ModShift, VkF12);
    }

    private void UnregisterEmergencyStopHotkey()
    {
        if (!emergencyHotkeyRegistered || handle == IntPtr.Zero) return;
        UnregisterHotKey(handle, EmergencyHotkeyId);
        emergencyHotkeyRegistered = false;
    }

    private IntPtr HandleEmergencyHotkey(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == EmergencyHotkeyId)
        {
            handled = true;
            SetEmergencyStop(true);
        }
        return IntPtr.Zero;
    }

    private FrameworkElement BuildAutonomousBanner()
    {
        autonomousBannerText = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromRgb(82, 46, 108)),
            Margin = new Thickness(0, 0, 0, 6)
        };
        var actions = new WrapPanel();
        actions.Children.Add(FormButton("让霜铃接手排查", AcceptAutonomousSuggestion));
        actions.Children.Add(FormButton("忽略", ClearAutonomousSuggestion));

        var stack = new StackPanel();
        stack.Children.Add(autonomousBannerText);
        stack.Children.Add(actions);

        autonomousBanner = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(243, 234, 252)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(186, 154, 214)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 8),
            Child = stack,
            Visibility = Visibility.Collapsed
        };
        RefreshAutonomousBanner();
        return autonomousBanner;
    }

    private void RefreshAutonomousBanner()
    {
        bool visible = pendingAutonomousSignal != null && !String.IsNullOrEmpty(pendingAutonomousSignal.SuggestedGoal);
        if (autonomousActionMenuItem != null)
        {
            autonomousActionMenuItem.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (visible)
                autonomousActionMenuItem.Header = "查看建议：" + PersonalityStore.Limit(pendingAutonomousSignal.SuggestedGoal, 22);
        }
        if (autonomousBanner == null || autonomousBannerText == null) return;
        autonomousBanner.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible)
            autonomousBannerText.Text = "巡检发现：" + pendingAutonomousSignal.SuggestedBubble;
    }

    private void ClearAutonomousSuggestion()
    {
        pendingAutonomousSignal = null;
        RefreshAutonomousBanner();
    }

    private void AcceptAutonomousSuggestion()
    {
        if (RuntimeBlocked() || socialRequest != null) return;
        if (agentScheduler != null && agentScheduler.HasWaiting)
        {
            SocialStatus("有定时任务正在等待，请稍后接手。");
            return;
        }
        var signal = pendingAutonomousSignal;
        if (signal == null || String.IsNullOrEmpty(signal.SuggestedGoal)) return;
        if (!identities.Data.AutonomousWatch || identities.Data.Quiet || CompanionQuiet || lifeSleeping)
        {
            ClearAutonomousSuggestion();
            return;
        }
        events.Accepted++;
        string goal = signal.SuggestedGoal;
        ClearAutonomousSuggestion();
        Navigate(Page.Execute);
        if (PersonaModel.Configured(identities.Data))
            RequestAgentTask(goal, suggestion: true);
        else
            RequestDesktopPerception(goal, suggestion: true);
    }

    private string StopHint
    {
        get { return emergencyHotkeyRegistered ? "可点「停止执行」或按 Ctrl+Shift+F12" : "快捷键不可用，请点「停止执行」"; }
    }

    private void StopAgentTask()
    {
        if (socialRequest == null)
        {
            SocialStatus("当前没有正在执行的自主任务。");
            return;
        }
        socialRequest.Cancel();
        SocialStatus("已发出紧急停止信号，正在中止当前任务…");
    }

    private TextBlock runHistory;

    private FrameworkElement BuildRunHistory()
    {
        runHistory = Label("");
        var history = new Expander { Header = "最近 20 次执行记录（仅本机）", Content = runHistory,
            Margin = new Thickness(0, 8, 0, 0) };
        history.Expanded += delegate { runHistory.Text = events.Summary() + "\n" + agentRunLog.Recent(); };
        return history;
    }

    private void RecordRun(string goal, string reason, AgentLoopResult result = null, TaskRun run = null)
    {
        if (agentRunLog == null) return;
        if (result != null && result.StoppedReason != reason)
            result = new AgentLoopResult(false, reason, "", "calm", "idle", result.Steps, null);
        if (!agentRunLog.Append(goal, result ?? new AgentLoopResult(reason == "completed", reason, "", "calm", "idle", null, null), run))
            SocialStatus("执行记录保存失败，请检查目录写入权限。");
        if (runHistory != null && runHistory.IsVisible) runHistory.Text = events.Summary() + "\n" + agentRunLog.Recent();
    }

    private AgentSession runningSession;
    private ListBox recoveryList;

    private FrameworkElement BuildTaskRecovery()
    {
        var panel = new StackPanel();
        var tasks = recoveryList = new ListBox { Height = 86 };
        panel.Children.Add(Label("仅限 Python 手动任务。已提交但没收到回执的任务不会自动重放。"));
        panel.Children.Add(tasks);
        var buttons = new WrapPanel();
        buttons.Children.Add(FormButton("暂停当前任务", delegate {
            if (runningSession == null) { SocialStatus("没有运行中的 Python 任务。"); return; }
            runningSession.Pause = true;
            SocialStatus("将在下一次操作前暂停，已提交的动作会继续完成。");
        }));
        buttons.Children.Add(FormButton("刷新可恢复任务", async delegate {
            if (socialRequest != null) { SocialStatus("请先结束当前任务。"); return; }
            string owner = identities.Active.Id;
            try
            {
                var saved = await PythonPlanner.Exchange<SavedTask[]>(new { op = "journal", @event = "list", profile = owner },
                    null, false, CancellationToken.None, 12000);
                if (identities.Active.Id != owner) return;
                tasks.ItemsSource = saved;
                SocialStatus(saved.Length == 0 ? "没有可恢复任务。" : "请选择任务，再点确认恢复。");
            }
            catch (PythonPlannerException ex) { SocialStatus(ex.Message); }
        }));
        buttons.Children.Add(FormButton("确认恢复", delegate {
            var saved = tasks.SelectedItem as SavedTask;
            if (saved == null || saved.profile != identities.Active.Id || pythonPlannerOption.IsChecked != true)
            { SocialStatus("请开启 Python，并刷新选择当前人格的任务。"); return; }
            if (MessageBox.Show(personalityWindow, "重新观察桌面并继续：" + saved.goal +
                (saved.wrote ? "\n之前有已提交操作，恢复后只允许只读检查。" : "\n需要操作时会重新请求授权。"),
                "确认恢复", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (saved.profile != identities.Active.Id || pythonPlannerOption == null || pythonPlannerOption.IsChecked != true) return;
            tasks.ItemsSource = null;
            RequestAgentTask(saved.goal, null, saved);
        }));
        panel.Children.Add(buttons);
        return new Expander { Header = "Python 任务暂停与恢复", Content = panel };
    }

    private async void RequestAgentTask(string goal, string scheduleName = null, SavedTask saved = null, bool suggestion = false)
    {
        if (RuntimeBlocked()) return;
        string trimmed = (goal ?? "").Trim();
        if (trimmed.Length == 0)
        {
            SocialStatus("请先在输入框写下你想让霜铃自主完成的任务。");
            return;
        }
        if (socialRequest != null)
        {
            SocialStatus("她还在执行上一条任务，" + StopHint + "。");
            return;
        }
        if (!PersonaModel.Configured(identities.Data))
        {
            ShowTaskResult("当前未配置大模型 API，无法启动多步自主规划。\n请先在「设置中心 → AI 与模型」填写支持视觉的 Chat Completions 地址与模型名，并设置环境变量 SHUANGLING_API_KEY。\n（你现在仍然可以直接使用「读取桌面」「打开应用」「切到已打开的应用」「最大化窗口」等本地能力。）");
            SocialStatus("请先配置模型 API 再运行多步自主任务。");
            return;
        }

        var request = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        socialRequest = request;
        if (stopAgentButton != null) stopAgentButton.IsEnabled = true;

        var window = personalityWindow;
        int revision = personalityVersion;
        var profile = identities.Active;
        string runName = scheduleName == null ? trimmed : "定时执行 · " + scheduleName;
        string reason = "failed";
        AgentLoopResult result = null;
        bool includeShot = identities.Data.DesktopScreenshot;
        bool usePython = scheduleName == null && pythonPlannerOption != null && pythonPlannerOption.IsChecked == true;
        var session = runningSession = usePython ? new AgentSession(profile.Id, trimmed, saved) : null;
        var run = taskManager.Begin(saved != null ? RunSource.Recovery : scheduleName != null ? RunSource.Scheduled :
            suggestion ? RunSource.Suggestion : RunSource.Manual, trimmed, profile.Id, request, usePython ? 10 : 6,
            session == null ? null : session.State.id, saved == null ? 0 : saved.next - 1);
        bool native = usePython && nativeToolsOption.IsChecked == true;
        identities.AllowPythonNotes = usePython && pythonMemoryOption != null && pythonMemoryOption.IsChecked == true;
        string boundPersonaId = profile.Id;
        int boundVersion = revision;
        Func<string[]> readNotes = () => {
            if (!usePython || !identities.AllowPythonNotes || identities.Data.Active != boundPersonaId || personalityVersion != boundVersion)
                return new string[0];
            return identities.MemoryFor(boundPersonaId).Notes.ToArray();
        };
        if (usePython)
        {
            request.CancelAfter(TimeSpan.FromSeconds(120));
            runName = "[Python] " + runName;
        }
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var gateway = new PlanningGateway(personaModel, identities, usePython, native, includeShot, readNotes);
        Func<string> metrics = () => "本次用时 " + elapsed.Elapsed.TotalSeconds.ToString("0.0") +
            " 秒 · 规划 " + gateway.Calls + " 次 · Token " + (gateway.Reported == 0 ? "未报告" :
            gateway.Tokens + (gateway.Reported == gateway.Calls ? "" : "（部分）"));
        var liveLines = new List<string>();
        liveLines.Add("任务目标：" + runName);
        liveLines.Add("正在观察桌面并规划第 1 步…（" + StopHint + "）");
        ShowTaskResult(String.Join("\n", liveLines));
        SocialStatus("自主任务运行中（" + StopHint + "）…");

        try
        {
            var runner = new AgentLoopRunner(desktopPerception, desktopActions, gateway.PlanAsync);
            var options = new AgentLoopOptions
            {
                MaxSteps = usePython ? 10 : 6,
                Activity = (step, action) => Dispatcher.InvokeAsync(() => {
                    if (socialRequest != request || revision != personalityVersion || window != personalityWindow || result != null) return;
                    SocialStatus("第 " + step + " 步 · " + action);
                }),
                Run = run,
                Session = session,
                AutoApproveStandard = saved == null && identities.Data.AutoControl,
                IncludeScreenshot = includeShot
            };

            result = await runner.RunAsync(
                trimmed,
                options,
                (step, risk, tool, argsSummary) => Dispatcher.InvokeAsync(() => {
                    if (request.IsCancellationRequested) return false;
                    string levelLabel = risk == ActionRiskLevel.HighRisk ? "高风险操作（必须确认）" : "常规桌面操作";
                    string prompt = "第 " + step + " 步 · " + levelLabel + "\n\n" +
                        "拟执行动作：" + tool + "\n" +
                        "参数：" + argsSummary + "\n\n" +
                        "是否允许霜铃执行这一步？";
                    var owner = personalityWindow ?? (Window)this;
                    return MessageBox.Show(owner, prompt, "霜铃 · 自主操作确认",
                        MessageBoxButton.YesNo,
                        risk == ActionRiskLevel.HighRisk ? MessageBoxImage.Warning : MessageBoxImage.Question) == MessageBoxResult.Yes;
                }).Task,
                trace => Dispatcher.InvokeAsync(() => {
                    if (socialRequest != request || revision != personalityVersion || window != personalityWindow || result != null) return;
                    if (liveLines.Count == 2 && liveLines[1].StartsWith("正在观察桌面", StringComparison.Ordinal))
                        liveLines.RemoveAt(1);
                    liveLines.Add(trace.FormatLine());
                    ShowTaskResult(String.Join("\n", liveLines) + "\n" + metrics());
                    SocialStatus("自主任务 · 第 " + trace.StepNumber + " / " + options.MaxSteps + " 步");
                }),
                request.Token);

            reason = run.Finish(result.StoppedReason);
            if (revision != personalityVersion || window != personalityWindow) return;
            if (result.LastSnapshot != null) lastDesktopSnapshot = result.LastSnapshot;

            ShowTaskResult("任务目标：" + runName + "\n" + result.FormatTranscript() + "\n" + AgentRunLog.Status(reason) + " · " + metrics());
            if (!String.IsNullOrEmpty(result.FinalReply))
            {
                SocialRender(new PersonaReply
                {
                    Text = result.FinalReply,
                    Emotion = result.Emotion,
                    Action = result.Action,
                    Initiate = true
                }, false);
            }
            SocialStatus("自主任务 · " + AgentRunLog.Status(reason));
        }
        catch (OperationCanceledException)
        {
            reason = run.Finish("cancelled");
            if (revision == personalityVersion && window == personalityWindow)
            {
                liveLines.Add("[" + AgentRunLog.Status(reason) + "] 已停止后续操作，已提交的操作不会撤回。");
                ShowTaskResult(String.Join("\n", liveLines));
                SocialStatus("自主任务已停止。");
            }
        }
        catch (PythonPlannerException error)
        {
            if (revision == personalityVersion && window == personalityWindow)
            {
                ShowTaskResult(error.Message);
                SocialStatus("Python 规划已停止，未自动切换引擎。");
            }
        }
        catch (OutboundDenied)
        {
            if (revision == personalityVersion && window == personalityWindow)
                SocialStatus("本地数据政策阻止了模型请求。");
        }
        catch (Exception)
        {
            identities.Log("agent-loop", "run_failed");
            if (revision == personalityVersion && window == personalityWindow)
                SocialStatus("自主任务执行异常，请检查模型配置或重试。");
        }
        finally
        {
            FinishAgentRun(session, request, runName, run.Finish(reason), result);
        }
    }

    private async void FinishAgentRun(AgentSession session, CancellationTokenSource request, string runName,
        string reason, AgentLoopResult result)
    {
        runningSession = null;
        if (session != null && session.State.revision > 0 && !Dispatcher.HasShutdownStarted)
        {
            try { await session.Update("close", reason: reason); }
            catch (PythonPlannerException) { SocialStatus("任务记录未能关闭，请检查本地存储。"); }
        }
        var run = taskManager.Current;
        reason = taskManager.End(request, reason);
        RecordRun(runName, reason, result, run);
        if (socialRequest == request) socialRequest = null;
        if (stopAgentButton != null) stopAgentButton.IsEnabled = socialRequest != null;
        request.Dispose();
    }

    private async void AutonomousWatchTick(long clockNow)
    {
        if (taskManager.Busy || identities == null || !identities.Data.AutonomousWatch || autonomousWatchBusy || socialRequest != null) return;
        if (clockNow < nextAutonomousWatchTick) return;
        nextAutonomousWatchTick = clockNow + 30000;

        if (identities.Data.Quiet || CompanionQuiet || lifeSleeping) return;
        int revision = personalityVersion;
        int generation = taskManager.Generation;
        autonomousWatchBusy = true;
        try
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            {
                DesktopSnapshot snap = await desktopPerception.CaptureAsync(false, false, 640, cts.Token);
                if (revision != personalityVersion || taskManager.Busy || generation != taskManager.Generation || !identities.Data.AutonomousWatch || identities.Data.Quiet || CompanionQuiet || lifeSleeping) return;
                AutonomousSignal signal = autonomousWatcher.Evaluate(DateTime.UtcNow, snap);
                if (signal == null)
                {
                    int memLoad;
                    double usedGb, totalGb;
                    if (DesktopActions.TryReadMemoryStatus(out memLoad, out usedGb, out totalGb))
                        signal = autonomousWatcher.EvaluateResources(DateTime.UtcNow, memLoad);
                }
                if (signal == null || String.IsNullOrEmpty(signal.SuggestedBubble)) return;
                events.Publish(TriggerKind.Suggestion, socialRequest == null, () => {
                    if (!String.IsNullOrEmpty(signal.SuggestedGoal))
                    {
                        pendingAutonomousSignal = signal;
                        RefreshAutonomousBanner();
                    }
                    SocialRender(new PersonaReply
                    {
                        Text = signal.SuggestedBubble,
                        Emotion = signal.Kind == AutonomousSignalKind.ErrorWindowDetected ? "focused" : "calm",
                        Action = "inspect",
                        Initiate = true
                    }, true);
                }, signal.Signature);
            }
        }
        catch (Exception) { }
        finally { autonomousWatchBusy = false; }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
