using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

internal sealed partial class ShuanglingDesktop
{
    private PersonalityStore identities;
    private readonly ProactivePolicy proactivePolicy = new ProactivePolicy();
    private readonly PersonaModel personaModel = new PersonaModel();
    private AgentTools agentTools;
    private readonly PetEmotion socialEmotion = new PetEmotion();
    private CancellationTokenSource socialRequest;
    private Task cooldownSave;
    private int personalityVersion;
    private long nextPersonalityTick;
    private string socialApp, socialEvent;
    private DateTime socialEventAt;
    private bool socialWasAway;

    private void InitializePersonality()
    {
        string directory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        identities = new PersonalityStore(directory);
        var audit = new AgentAudit(directory);
        audit.OnFailure = () => Dispatcher.InvokeAsync(() => SocialStatus("本地审计记录不完整，请检查目录写入权限。"));
        agentTools = new AgentTools(() => identities.Data.Active, () => personalityVersion, audit);
        TodayTaskQuery.Register(agentTools, ReadTodayTasks);
        TodoListQuery.Register(agentTools, todos, () => DateTime.Today);
        FocusStatusQuery.Register(agentTools, ReadFocusStatus);
        TodoTool.Register(agentTools, todos);
        CompleteTodoTool.Register(agentTools, todos);
        UpdateTodoTool.Register(agentTools, todos);
        StartFocusTool.Register(agentTools, StartApprovedFocusAsync);
        launchPresets = new LaunchPresets(directory, action => Dispatcher.InvokeAsync(action).Task);
        launchPresets.Register(agentTools);
        fileRoots = new FileRoots(directory);
        fileTools = new FileTools(fileRoots);
        fileTools.Register(agentTools);
        Application.Current.Exit += delegate {
            if (cooldownSave != null) cooldownSave.GetAwaiter().GetResult();
            if (todoWrite != null) todoWrite.GetAwaiter().GetResult();
            todos.FlushDrafts();
        };
        InitializeAgentFeatures(directory);
        ResetProactive();
    }

    private void ResetProactive()
    {
        proactivePolicy.Reset(DateTime.UtcNow, identities.Data, identities.Active, random);
        socialEvent = null;
    }

    private void ChangePersonality()
    {
        EndFocusTaskQuery();
        ClearAutonomousSuggestion();
        agentTools.ChangePersonaVersion(() => personalityVersion++);
        InvalidateLocalApp();
        OutboundPolicy.Invalidate();
        if (socialRequest != null) socialRequest.Cancel();
        socialEmotion.Set("calm", DateTime.UtcNow);
        ResetProactive();
    }

    private bool SavePersonality()
    {
        try { identities.Save(); return true; }
        catch (Exception error)
        {
            identities.Log("save", error.GetType().Name);
            SocialStatus("暂时无法保存人格设置。");
            return false;
        }
    }

    private InteractionContext SocialContext()
    {
        uint inactive;
        bool input = ReadInactivity(out inactive);
        Activity category = ReadActivity();
        return new InteractionContext {
            App = category.ToString(), Hour = DateTime.Now.Hour, Inactive = inactive,
            Mood = socialEmotion.At(DateTime.UtcNow), Quiet = CompanionQuiet,
            Focused = category == Activity.Coding || category == Activity.Documents,
            FullScreen = foregroundFullScreen,
            Available = input && handle != IntPtr.Zero && IsVisible && !lifeSleeping && !recycleBusy && !recycleHover &&
                !pressed && !hasPeek && !picture.ContextMenu.IsOpen && (speechWindow == null || !speechWindow.IsVisible) &&
                category != Activity.Communications && category != Activity.Unavailable
        };
    }

    private string LocalEventPrompt(SystemEvent completed)
    {
        if (taskManager.Halted || identities == null || completed.Kind != SystemEventKind.FocusCompleted) return null;
        var settings = identities.Data;
        var profile = identities.Active;
        var context = SocialContext();
        context.Available = context.Available && socialRequest == null && state == Idle;
        var memory = identities.MemoryFor(profile.Id);
        if (!proactivePolicy.TryConsumeEvent(completed, settings, profile, memory, context)) return null;

        events.Publish(TriggerKind.Focus, true, () => cooldownSave = identities.SaveProactiveCooldownAsync(completed.OccurredAtUtc));
        proactivePolicy.NextAttempt(completed.OccurredAtUtc, settings, profile, random);
        const string encouragement = "这一轮坚持下来了！起来伸个懒腰吧。";
        return memory.AskToRecordNextStep == true ? encouragement + "要记下下一步吗？" : encouragement;
    }

    private void PersonalityTick(long clockNow)
    {
        if (identities == null || clockNow < nextPersonalityTick) return;
        if (taskManager.Halted) return;
        PollScheduledTasksTick(clockNow);
        AutonomousWatchTick(clockNow);
        nextPersonalityTick = clockNow + 1500;
        if (!identities.Data.Proactive || identities.Data.Quiet || CompanionQuiet || lifeSleeping) return;
        DateTime now = DateTime.UtcNow;
        var context = SocialContext();
        if (socialApp != context.App)
        {
            if (socialApp != null) { socialEvent = "app-" + context.App; socialEventAt = now; }
            socialApp = context.App;
        }
        if (context.Inactive >= 60000) socialWasAway = true;
        else if (socialWasAway && context.Inactive < 2200)
        {
            socialWasAway = false;
            socialEvent = "return"; socialEventAt = now;
        }
        if (taskManager.Halted || socialRequest != null || state != Idle || identities.Data.Memory.Values.Any(m => m != null && m.AwaitingReply)) return;
        if (!String.IsNullOrEmpty(socialEvent) && (now - socialEventAt).TotalSeconds >= 12 && (now - socialEventAt).TotalMinutes <= 4)
            context.Event = socialEvent;
        var profile = identities.Active;
        var topic = proactivePolicy.Pick(now, identities.Data, profile, identities.MemoryFor(profile.Id), context);
        if (topic == null) return;
        proactivePolicy.NextAttempt(now, identities.Data, profile, random);
        events.Publish(TriggerKind.Conversation, !taskManager.Busy, () => RunSocial(profile, context, topic, true));
    }

    private CancellationTokenSource focusTaskRequest;
    private bool focusTaskVisible;

    private void EndFocusTaskQuery()
    {
        if (focusTaskRequest != null)
        {
            taskManager.End(focusTaskRequest, "cancelled");
            focusTaskRequest.Cancel();
            if (socialRequest == focusTaskRequest) socialRequest = null;
            focusTaskRequest = null;
            if (stopAgentButton != null) stopAgentButton.IsEnabled = socialRequest != null;
        }
        if (focusTaskVisible && taskQueryResult != null)
        {
            taskQueryResult.Text = "";
            taskQueryResult.Visibility = Visibility.Collapsed;
            focusTaskVisible = false;
        }
    }

    private async void QueryFocusTasks(string command)
    {
        if (RuntimeBlocked() || socialRequest != null) return;
        var window = personalityWindow;
        int revision = personalityVersion;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using (var request = new CancellationTokenSource())
        {
            var local = taskManager.Begin(RunSource.LocalQuery, command, identities.Active.Id, request, 2);
            local.Phase = RunPhase.Running;
            string outcome = "failed";
            focusTaskRequest = socialRequest = request;
            stopAgentButton.IsEnabled = true;
            Func<bool> current = () => window == personalityWindow && revision == personalityVersion &&
                request == socialRequest && request == focusTaskRequest;
            try
            {
                var run = new FocusTaskRun(agentTools, request.Token, current, () => focusStateVersion,
                    () => DateTime.Today, () => clock.Elapsed.TotalSeconds);
                await run.ExecuteAsync(command, message => {
                    ShowTaskResult(message);
                    focusTaskVisible = true;
                }, () => Task.Delay(450));
                outcome = run.Outcome;
            }
            finally
            {
                taskManager.End(request, request.IsCancellationRequested ? "cancelled" : outcome);
                if (focusTaskRequest == request)
                {
                    focusTaskRequest = null;
                    if (socialRequest == request) socialRequest = null;
                    if (stopAgentButton != null) stopAgentButton.IsEnabled = socialRequest != null;
                }
            }
        }
    }

    private async void QueryReadTool(ToolIntent intent)
    {
        if (socialRequest != null) { SocialStatus("她还在处理上一条消息。"); return; }
        var request = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        socialRequest = request;
        var window = personalityWindow;
        int revision = personalityVersion;
        bool useModel = PersonaModel.Configured(identities.Data);
        var operation = agentTools.BeginRequest(intent, useModel);
        ShowTaskResult("正在查询…");
        ToolResult result;
        try
        {
            if (operation.Catalog.Count == 0)
            {
                ShowTaskResult(agentTools.Reject(operation).Text);
                return;
            }
            var call = useModel
                ? await personaModel.ProposeToolAsync(identities.Data, operation, request.Token)
                : new AgentToolCall(operation.ToolName, new Dictionary<string, object>());
            request.Token.ThrowIfCancellationRequested();
            if (window != personalityWindow || revision != personalityVersion)
            {
                agentTools.Reject(operation);
                return;
            }
            var error = useModel ? agentTools.ValidateProposal(operation, call) : null;
            if (error != null)
            {
                ShowTaskResult(error.Text);
                return;
            }
            result = await agentTools.ExecuteAsync(operation, call);
        }
        catch (OperationCanceledException)
        {
            agentTools.Reject(operation);
            if (window == personalityWindow && revision == personalityVersion) ShowTaskResult("查询超时，请重试。");
            return;
        }
        catch (OutboundDenied)
        {
            agentTools.Reject(operation);
            if (window == personalityWindow && revision == personalityVersion) ShowTaskResult("本地数据政策已阻止请求。");
            return;
        }
        catch (FormatException)
        {
            agentTools.Reject(operation);
            if (window == personalityWindow && revision == personalityVersion) ShowTaskResult("模型返回的工具请求格式无效，查询没有执行。");
            return;
        }
        catch (Exception)
        {
            agentTools.Reject(operation);
            if (window == personalityWindow && revision == personalityVersion) ShowTaskResult("暂时无法查询，请检查模型配置或稍后重试。");
            return;
        }
        finally { socialRequest = null; request.Dispose(); }

        if (window != personalityWindow || revision != personalityVersion) return;
        if (!agentTools.TryPresent(operation, ToolAccess.ReadOnly, () => ShowTaskResult(result.Text)))
            ShowTaskResult("工具权限已变更，请重新查询。");
    }

    private async void RunSocial(PetPersona profile, InteractionContext context, string topic, bool proactive)
    {
        if (socialRequest != null) return;
        var request = new CancellationTokenSource();
        socialRequest = request;
        int revision = personalityVersion;
        var memory = identities.MemoryFor(profile.Id);
        if (!proactive) SocialStatus("大肥龙正在想…");
        try
        {
            if (proactive && PersonaModel.Configured(identities.Data)) events.ModelRequests++;
            PersonaReply reply = PersonaModel.Configured(identities.Data)
                ? await personaModel.ReplyAsync(identities, topic, proactive, request.Token)
                : LocalReply(profile, memory, context, topic, proactive);
            if (request.IsCancellationRequested || revision != personalityVersion || identities.Active.Id != profile.Id) return;
            DateTime now = DateTime.UtcNow;
            if (proactive && (!reply.Initiate || memory.Repeats(reply.Text) ||
                identities.Data.Memory.Values.Any(m => m != null && m.AwaitingReply) ||
                !CanDeliverProactive(now, memory, context, SocialContext()))) return;
            if (String.IsNullOrWhiteSpace(reply.Text))
            {
                if (!proactive) SocialStatus("这次没有收到可显示的回复，请重试。");
                return;
            }
            if (proactive) { memory.MarkProactive(topic, reply.Text, now); identities.Data.LastProactive = now.Ticks; }
            else memory.AddTurn("assistant", reply.Text, now);
            bool saved = SavePersonality();
            SocialRender(reply, true);
            RefreshSocialHistory();
            if (saved) SocialStatus(proactive ? "她打了个招呼。你可以回复，或选择「略过这次」。" : "对话已保存。");
        }
        catch (OutboundDenied) { if (!proactive) SocialStatus("本地数据政策已阻止请求。"); }
        catch (OperationCanceledException)
        {
            if (!request.IsCancellationRequested) { identities.Log("model", "timeout"); if (!proactive) SocialStatus("模型请求超时，请重试。"); }
        }
        catch (Exception)
        {
            identities.Log("model", "request_failed");
            if (!proactive) SocialStatus("模型调用失败，请核对服务地址、模型名和凭据。");
        }
        finally { if (socialRequest == request) socialRequest = null; request.Dispose(); }
    }

    private bool CanDeliverProactive(DateTime now, PersonaMemory memory, InteractionContext prior, InteractionContext current)
    {
        if (!identities.Data.Proactive || identities.Data.Quiet || current.Quiet || !current.Available ||
            current.Inactive > 90000 || memory.AwaitingReply || state != Idle ||
            current.FullScreen && !prior.FullScreen || current.Focused && !prior.Focused) return false;
        int multiplier = (current.FullScreen ? 3 : 1) * (current.Focused ? 2 : 1);
        return identities.Data.LastProactive == 0 ||
            now.Ticks - identities.Data.LastProactive >= TimeSpan.FromMinutes(identities.Data.Cooldown * multiplier).Ticks;
    }

    private void SocialRender(PersonaReply reply, bool voice)
    {
        socialEmotion.Set(reply.Emotion, DateTime.UtcNow);
        string action = reply.Action;
        if (String.IsNullOrEmpty(action) || action == "idle")
        {
            switch (socialEmotion.Name)
            {
                case "happy": action = "wave"; break;
                case "shy": action = "shy"; break;
                case "tsundere": action = "sulk"; break;
                case "sleepy": action = "yawn"; break;
                case "focused": action = "work"; break;
                default: action = "idle"; break;
            }
        }
        if (state == Idle && !pressed && !hasPeek && !lifeSleeping && !CompanionQuiet)
        {
            switch (action)
            {
                case "wave": Play(Wave); break;
                case "jump": Play(Jump); break;
                case "sulk": Play(Sulk); break;
                case "shy": Play(AskForAttention); break;
                case "work": Play(Work); break;
                case "inspect": Play(Inspect); break;
                case "yawn": StartLifePose(1, clock.ElapsedMilliseconds, 1600); break;
            }
        }
        SpeakDialogue(reply.Text, voice && !identities.Data.Quiet);
    }

    private static PersonaReply LocalReply(PetPersona profile, PersonaMemory memory, InteractionContext context, string topic, bool proactive)
    {
        string[] ideas = {
            "要不要把现在最想做的一件事说出来？我陪你记着。",
            "刚才有没有碰到什么有意思的小事？",
            "这一段忙完，有没有什么值得打个小小的勾？",
            "给自己留一点喘气的时间也挺好。",
            "下一个小目标是什么？一个就够。",
            "今天有没有哪件事让你觉得，做得还蛮不错？"
        };
        string words;
        int index;
        if (!proactive) words = context.Hour >= 23 ? "我在。夜深了，慢慢说就好。" : "我在听。你想继续说，还是先歇一会儿？";
        else if (topic == "return") words = "你回来啦。这会儿想接着做什么？";
        else if (topic == "smart-note") words = "之前记下的那件事，有没有什么进展想留个记录？";
        else if (topic != null && topic.StartsWith("app-")) words = context.App == "Browsing" ? "刚换了个地方逛，有没有看到有意思的东西？" : "看起来换了个方向，要不要先定个小目标？";
        else words = Int32.TryParse((topic ?? "").Replace("timer-", ""), out index) ? ideas[Math.Abs(index % ideas.Length)] : ideas[0];
        string emotion = context.Hour >= 23 || context.Hour < 7 ? "sleepy" : "calm";
        if (profile.Id == "preset-tsundere") { words = "哼，我就顺嘴问问。" + words; emotion = "tsundere"; }
        else if (profile.Id == "preset-aloof") { words = proactive ? "这会儿适合聊一句。" + words : "嗯，我听着。"; }
        else if (profile.Id == "preset-sarcastic") words = "给今天颁个「还撑得住」奖吧。" + words;
        else if (profile.Id == "preset-energy") { words = "来个小小的击掌！" + words; emotion = "happy"; }
        else if (profile.Closeness >= 65) { if (!proactive) words = "我在你这边。" + words; emotion = "shy"; }
        return new PersonaReply { Text = words, Emotion = emotion, Action = "", Initiate = true };
    }
}
