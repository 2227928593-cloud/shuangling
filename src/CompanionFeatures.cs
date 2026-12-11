using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

internal sealed partial class ShuanglingDesktop
{
    private const string StartupName = "大肥龙桌宠";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private readonly MenuItem startupQuick = new MenuItem { Header = "开机自启", IsCheckable = true };
    private readonly System.Windows.Forms.ToolStripMenuItem startupTray = new System.Windows.Forms.ToolStripMenuItem("开机自启");
    private CheckBox startupSettings;
    private readonly TextBlock companionEffect = new TextBlock {
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
        IsHitTestVisible = false, FontSize = 14, FontWeight = FontWeights.SemiBold,
        Foreground = Brushes.White, Background = new SolidColorBrush(Color.FromArgb(224, 78, 49, 108)),
        Padding = new Thickness(5, 2, 5, 2), Visibility = Visibility.Collapsed
    };
    private readonly JavaScriptSerializer json = new JavaScriptSerializer();
    private readonly string companionFile = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "companion.json");
    private CompanionData companion;
    private Window companionWindow;
    private TabControl companionTabs;
    private TextBlock focusStatus, weatherStatus;
    private ListBox tasksView, memoriesView;
    private DateTime focusUntil;
    private Guid focusSessionId;
    private int focusStateVersion;
    private bool breakTime, applyingWeather, findingCity;
    private int weatherLookupVersion;
    private int pausedSeconds;
    private long nextCompanionTick, effectUntil;
    private long loginGreetingAt;
    private long clickSpeechAt, nextClickDialogue;
    private int clickVoicePose;
    private int clicksBeforeDialogue;
    private string lastClickLine;
    private DateTime nextWeatherRefresh;
    private string weatherSummary = "请先设置城市";
    private object voice;
    private BitmapSource seatedSprite;
    private BitmapSource[] dragFrames;
    private IntPtr seatedWindow, lastSitCandidate;
    private double seatedAcross;
    private bool seatedBelow;

    public sealed class CompanionData
    {
        public string Subject { get; set; }
        public string Day { get; set; }
        public List<DayTask> Tasks { get; set; }
        public List<string> Memories { get; set; }
        public bool PrepareNextStudyTask { get; set; }
        public bool Quiet { get; set; }
        public bool Voice { get; set; }
        public bool Startup { get; set; }
        public bool Holiday { get; set; }
        public string City { get; set; }
        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public string HolidaySeen { get; set; }
        public CompanionData() { Tasks = new List<DayTask>(); Memories = new List<string>(); Holiday = true; }
    }

    private bool CompanionQuiet { get { return companion != null && (companion.Quiet || (focusUntil != DateTime.MinValue && !breakTime)); } }

    private void AddCompanionMenu(ContextMenu menu)
    {
        companion = LoadCompanion();
        InitializeReminderDelivery();
        seatedSprite = ReadArt("seated.png");
        dragFrames = ReadArtStrip("flap.png", 4);
        var group = new MenuItem { Header = "学习与陪伴" };
        AddCompanionItem(group, "番茄钟与今日任务", delegate { OpenCompanion(0); });
        AddCompanionItem(group, "专属回忆日记", delegate { OpenCompanion(1); });
        AddCompanionItem(group, "天气、语音与问候", delegate { OpenCompanion(2); });
        AddCompanionItem(group, "分析剪贴板", AnalyzeClipboard);
        AddCompanionItem(group, "坐到当前窗口边缘", delegate {
            if (!TrySit(GetForegroundWindow(), false, 0, 0) && !TrySit(lastSitCandidate, false, 0, 0))
                Say("先点一下想坐的窗口。", Inspect, false);
        });
        AddCompanionItem(group, "离开窗沿", delegate { if (seatedWindow != IntPtr.Zero) { seatedWindow = IntPtr.Zero; Play(Jump); } });
        AddCompanionItem(group, "切换勿扰", delegate { SetQuiet(!companion.Quiet); });
        menu.Items.Add(group);
    }

    private void AddCompanionItem(MenuItem parent, string label, Action handler)
    {
        var item = new MenuItem { Header = label };
        item.Click += delegate { handler(); };
        parent.Items.Add(item);
    }

    private CompanionData LoadCompanion()
    {
        try { if (File.Exists(companionFile)) return json.Deserialize<CompanionData>(File.ReadAllText(companionFile)) ?? new CompanionData(); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        return new CompanionData();
    }

    private bool SaveCompanion(bool showError = true)
    {
        string stage = companionFile + ".pending";
        try
        {
            File.WriteAllText(stage, json.Serialize(companion));
            if (File.Exists(companionFile)) File.Replace(stage, companionFile, null);
            else File.Move(stage, companionFile);
            return true;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        if (showError) ShowEffect("保存失败");
        return false;
    }

    private void CompanionTick(long now)
    {
        if (now < nextCompanionTick) return;
        nextCompanionTick = now + 500;
        if (now >= effectUntil) companionEffect.Visibility = Visibility.Collapsed;
        if (now >= speechUntil && speechWindow != null && speechWindow.IsVisible) speechWindow.Hide();
        if (loginGreetingAt != 0 && now >= loginGreetingAt)
        {
            uint inactive;
            ReadInactivity(out inactive);
            TryLoginGreeting(now, inactive);
        }
        DateTime utc = DateTime.UtcNow;
        CompletePhase(reminderClock());
        RefreshFocusStatus();
        if (!String.IsNullOrWhiteSpace(companion.Subject) && companion.Day != DateTime.Today.ToString("yyyy-MM-dd")) EnsureTasks(false);
        if (!String.IsNullOrEmpty(companion.City) && utc >= nextWeatherRefresh) RefreshWeather();
        string holiday = HolidayName(DateTime.Today);
        string today = DateTime.Today.ToString("yyyy-MM-dd");
        if (companion.Holiday && !CompanionQuiet && holiday != null && companion.HolidaySeen != today)
        {
            companion.HolidaySeen = today;
            SaveCompanion();
            Celebrate(holiday);
        }
    }

    private void StartFocus(int minutes)
    {
        InvalidateReminder();
        focusStateVersion++;
        breakTime = false;
        pausedSeconds = 0;
        focusSessionId = Guid.NewGuid();
        SetFocusDeadline(reminderClock(), TimeSpan.FromMinutes(minutes));
        SuspendAutonomy();
        CancelSpeech();
        if (state == Idle) Play(Work);
        ShowEffect("陪你专注");
        RefreshFocusStatus();
    }

    private void CompletePhase(ReminderTime now)
    {
        if (!ObserveReminderPower(now) || focusUntil == DateTime.MinValue) return;
        var deadline = focusDeadline;
        if (now.Valid) focusClockConflict |= !now.AgreesWithUtc(deadline.Anchor);
        if (now.Utc < focusUntil) return;
        if (now.Valid && deadline.Anchor.Valid &&
            now.Interrupt - deadline.Anchor.Interrupt < (focusUntil - deadline.Anchor.Utc).Ticks) return;

        var key = new ReminderKey(focusSessionId, breakTime ? ReminderPhase.Break : ReminderPhase.Focus);
        bool eligible = !focusClockConflict && deadline.IsOpen(now);
        focusStateVersion++;
        if (breakTime)
        {
            breakTime = false;
            ClearFocusDeadline();
        }
        else
        {
            breakTime = true;
            SetFocusDeadline(now, TimeSpan.FromMinutes(5));
            RecordCompletedFocus();
        }
        if (eligible) SubmitReminder(key, deadline, now.Utc);
    }

    private Task<ToolResult> StartApprovedFocusAsync(int minutes, int stateVersion, Func<bool> tryBegin)
    {
        return Dispatcher.InvokeAsync(() => {
            if (focusStateVersion != stateVersion || FocusSnapshot().State != FocusState.Idle)
                return new ToolResult(ToolStatus.Denied, "专注状态已变化，请重新预览。");
            if (!tryBegin()) return AgentTools.Denied();
            StartFocus(minutes);
            return new ToolResult(ToolStatus.Success, "已开始 " + minutes + " 分钟专注。");
        }).Task;
    }

    private FocusStatusQuery.Snapshot FocusSnapshot()
    {
        return FocusStatusQuery.Read(reminderClock().Utc, focusUntil, pausedSeconds, breakTime);
    }

    private ToolResult ReadFocusStatus()
    {
        return FocusSnapshot().ToLocalResult();
    }

    private void EndFocus()
    {
        InvalidateReminder();
        if (focusUntil != DateTime.MinValue || pausedSeconds != 0) focusStateVersion++;
        ClearFocusDeadline();
        pausedSeconds = 0;
        breakTime = false;
        RefreshFocusStatus();
    }

    private void RefreshFocusStatus()
    {
        RefreshNextStudyTask();
        if (focusStatus == null) return;
        int seconds = focusUntil == DateTime.MinValue ? pausedSeconds : Math.Max(0, (int)Math.Ceiling((focusUntil - reminderClock().Utc).TotalSeconds));
        focusStatus.Text = seconds == 0 ? "准备开始" : (pausedSeconds != 0 ? "已暂停 " : breakTime ? "休息 " : "专注 ")
            + (seconds / 60).ToString("00") + ":" + (seconds % 60).ToString("00");
        if (breakAppAction != null)
            breakAppAction.Visibility = breakTime && pausedSeconds == 0 && seconds > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PauseOrResume()
    {
        InvalidateReminder();
        var now = reminderClock();
        if (pausedSeconds != 0)
        {
            focusStateVersion++;
            SetFocusDeadline(now, TimeSpan.FromSeconds(pausedSeconds));
            pausedSeconds = 0;
            if (CompanionQuiet) SuspendAutonomy();
        }
        else if (focusUntil != DateTime.MinValue && now.Utc < focusUntil)
        {
            focusStateVersion++;
            pausedSeconds = (int)Math.Ceiling((focusUntil - now.Utc).TotalSeconds);
            focusUntil = DateTime.MinValue;
        }
        RefreshFocusStatus();
    }

    private ToolResult ReadTodayTasks()
    {
        return TodayTaskQuery.Read(DateTime.Today, companion.Day, companion.Tasks);
    }

    private void EnsureTasks(bool regenerate)
    {
        string today = DateTime.Today.ToString("yyyy-MM-dd");
        if (!regenerate && companion.Day == today) return;
        InvalidateNextStudyTask();
        string subject = companion.Subject ?? "";
        var topics = Regex.Split(subject, "[，,、；;\\r\\n]").Select(x => x.Trim()).Where(x => x.Length > 0).Take(3).ToList();
        companion.Day = today;
        companion.Tasks = new List<DayTask>();
        if (topics.Count != 0)
        {
            int day = DateTime.Today.DayOfYear;
            string recall = day % 2 == 0 ? "闭卷写下 3 个要点" : "用自己的话解释一个概念";
            string practice = day % 2 == 0 ? "做一道题或完成一个小案例" : "复现一个例子，再做一次变式练习";
            companion.Tasks.Add(new DayTask { Text = "复习「" + topics[day % topics.Count] + "」，" + recall + "（10 分钟）" });
            companion.Tasks.Add(new DayTask { Text = "练习「" + topics[(day + 1) % topics.Count] + "」，" + practice + "（25 分钟）" });
            companion.Tasks.Add(new DayTask { Text = "整理「" + topics[(day + 2) % topics.Count] + "」的一个卡点，写下明天第一步（5 分钟）" });
        }
        SaveCompanion();
        RefreshTasks();
    }

    private void RefreshTasks()
    {
        if (tasksView == null) return;
        tasksView.Items.Clear();
        if (companion.Tasks == null) return;
        foreach (DayTask task in companion.Tasks)
        {
            if (task == null) continue;
            var box = new CheckBox { Content = task.Text, IsChecked = task.Done, Margin = new Thickness(3) };
            box.Click += delegate {
                bool done = box.IsChecked == true;
                if (task.Done != done) studyTaskRevision++;
                task.Done = done;
                RefreshNextStudyTask();
                SaveCompanion();
            };
            tasksView.Items.Add(box);
        }
    }

    private bool AddMemory(string entry, bool showSaveError = true)
    {
        if (String.IsNullOrWhiteSpace(entry)) return false;
        companion.Memories.Add(DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "  " + entry.Trim());
        bool saved = SaveCompanion(showSaveError);
        RefreshMemories();
        return saved;
    }

    private void RefreshMemories()
    {
        if (memoriesView != null) memoriesView.ItemsSource = companion.Memories.AsEnumerable().Reverse().ToArray();
    }

    private void SetQuiet(bool enabled)
    {
        companion.Quiet = enabled;
        if (enabled) { SuspendAutonomy(); CancelSpeech(); }
        SaveCompanion();
        ShowEffect(enabled ? "安静陪伴" : "已恢复互动");
    }

    private void Talk(string words, bool isReminder)
    {
        if (!companion.Voice || CompanionQuiet) return;
        try
        {
            if (voice == null)
            {
                voice = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpVoice", true));
                object tokens = VoiceCall(voice, "GetVoices", BindingFlags.InvokeMethod, "Language=804", "");
                try
                {
                    if (Convert.ToInt32(VoiceCall(tokens, "Count", BindingFlags.GetProperty)) > 0)
                    {
                        object token = VoiceCall(tokens, "Item", BindingFlags.InvokeMethod, 0);
                        VoiceCall(voice, "Voice", BindingFlags.SetProperty, token);
                        Marshal.ReleaseComObject(token);
                    }
                }
                finally { Marshal.ReleaseComObject(tokens); }
            }
            int rate = words.EndsWith("呀？") || state == Sulk || state == Inspect ? -1 : state == Wave || state == Jump || words.Contains("真好") ? 1 : 0;
            VoiceCall(voice, "Rate", BindingFlags.SetProperty, rate);
            VoiceCall(voice, "Speak", BindingFlags.InvokeMethod, words, 3);
            reminderVoice = isReminder;
        }
        catch (COMException) { ShowEffect("语音暂不可用"); }
        catch (TargetInvocationException) { ShowEffect("语音暂不可用"); }
        catch (InvalidOperationException) { ShowEffect("语音暂不可用"); }
    }

    private void SpeakClickLater(long now, int reaction)
    {
        clickSpeechAt = 0;
        if (now < nextClickDialogue) return;
        clickVoicePose = reaction;
        clickSpeechAt = now + ClickGap + 1;
    }

    private bool TryClickDialogue(long now)
    {
        if (clickSpeechAt == 0 || now < clickSpeechAt) return false;
        clickSpeechAt = 0;
        if (clickCount != 1 || pressed || lifeSleeping || recycleBusy || recycleHover) return false;
        if (clicksBeforeDialogue > 0) { clicksBeforeDialogue--; return false; }
        string[] lines = ClickLines(identities.Active, clickVoicePose);
        int index = PickDifferent(lines.Length, Array.IndexOf(lines, lastClickLine));
        lastClickLine = lines[index];
        clicksBeforeDialogue = random.Next(1, 3);
        nextClickDialogue = now + 3000;
        SpeakDialogue(lastClickLine, !identities.Data.Quiet);
        return true;
    }

    private static string[] ClickLines(PetPersona profile, int reaction)
    {
        switch (profile.Id)
        {
            case "preset-tsundere": return new[] { "哼，刚好有空理你。", "谁在等你了？我只是路过。", "再点一下也不是不行。" };
            case "preset-aloof": return new[] { "嗯，我在。", "找我？", "听到了。" };
            case "preset-sister": return new[] { "我在呢，慢慢来。", "伸个懒腰也好。", "来，分你一点好心情。" };
            case "preset-sarcastic": return new[] { "收到，龙鳞震动了一下。", "本龙今日出勤加一。", "戳得很准，奖励你一个歪头。" };
            case "preset-energy": return new[] { "来击个掌！", "大肥龙，收到！", "哎嘿，今天也很有劲！" };
        }
        if (profile.Humor >= 75) return new[] { "哔，龙龙已激活。", "检测到一只点我的手。", "本龙的反应速度还可以吧？" };
        if (reaction == Wave) return new[] { "嗨，见到你真好。", "我在这里呀。", "挥个爪爪！" };
        if (reaction == AskForAttention) return profile.Closeness >= 50
            ? new[] { "再陪我一小会儿嘛。", "今天也想黏你一小会儿。", "可以摸摸我的龙角吗？" }
            : new[] { "碰个爪。", "有空来找我玩。", "嗯，我在呢。" };
        return new[] { "嗯？你在看什么呀？", "有什么好玩的？", "我也来瞧一眼。" };
    }

    private static object VoiceCall(object obj, string name, BindingFlags flags, params object[] args)
    {
        return obj.GetType().InvokeMember(name, flags, null, obj, args);
    }

    private void CancelSpeech()
    {
        reminderVoice = false;
        if (voice == null) return;
        try { VoiceCall(voice, "Speak", BindingFlags.InvokeMethod, "", 3); }
        catch (COMException) { }
        catch (TargetInvocationException) { }
    }

    private void ShowEffect(string message)
    {
        companionEffect.Text = message;
        companionEffect.Visibility = Visibility.Visible;
        effectUntil = clock.ElapsedMilliseconds + 2900;
    }

    private void Say(string words, int action, bool audible, Func<bool> reminderEligible = null)
    {
        if (state == Idle && !pressed && !hasPeek) Play(action);
        SpeakDialogue(words, audible, reminderEligible);
    }

    private void GreetLogin()
    {
        loginGreetingAt = clock.ElapsedMilliseconds + 4000;
    }

    private bool TryLoginGreeting(long now, uint inactive)
    {
        if (loginGreetingAt == 0 || now < loginGreetingAt || inactive > 15000 || !IsVisible || foregroundFullScreen ||
            pressed || recycleBusy || state != Idle || picture.ContextMenu.IsOpen || (speechWindow != null && speechWindow.IsVisible)) return false;
        loginGreetingAt = 0;
        if (lifeSleeping) WakeLifecycle(now, false);
        string greeting = DateTime.Now.Hour < 12 ? "早上好，今天也一起加油。" : "欢迎回来，今天也有我陪着。";
        Say(greeting, Wave, true);
        return true;
    }

    private void GreetShutdown()
    {
        if (companion.Startup && !CompanionQuiet) Say("辛苦了，下次见。", Wave, true);
    }

    private void ChangeStartup(bool enabled)
    {
        try
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled) key.SetValue(StartupName, "\"" + Assembly.GetExecutingAssembly().Location + "\" --login");
                else key.DeleteValue(StartupName, false);
            }
            companion.Startup = enabled;
            SaveCompanion();
        }
        catch (UnauthorizedAccessException) { ShowEffect("无法修改开机设置"); }
        catch (System.Security.SecurityException) { ShowEffect("无法修改开机设置"); }
        catch (IOException) { ShowEffect("无法修改开机设置"); }
        finally { RefreshStartupOptions(); }
    }

    private void AddQuickStartup(ContextMenu menu)
    {
        startupQuick.Click += delegate { ChangeStartup(startupQuick.IsChecked); };
        menu.Items.Add(startupQuick);
        menu.Opened += delegate { RefreshStartupOptions(); };
        RefreshStartupOptions();
    }

    private void AddTrayStartup(System.Windows.Forms.ContextMenuStrip menu)
    {
        startupTray.Click += delegate { ChangeStartup(!startupTray.Checked); };
        menu.Items.Add(startupTray);
        menu.Opening += delegate { RefreshStartupOptions(); };
        RefreshStartupOptions();
    }

    private void RefreshStartupOptions()
    {
        try
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey))
                companion.Startup = key != null && !String.IsNullOrWhiteSpace(key.GetValue(StartupName) as string);
        }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
        catch (IOException) { }
        startupQuick.IsChecked = startupTray.Checked = companion.Startup;
        if (startupSettings != null) startupSettings.IsChecked = companion.Startup;
    }

    private static string HolidayName(DateTime date)
    {
        if (date.Month == 1 && date.Day == 1) return "元旦快乐";
        if (date.Month == 10 && date.Day == 1) return "国庆快乐";
        if (date.Month == 10 && date.Day == 31) return "万圣节快乐";
        if (date.Month == 12 && date.Day == 25) return "圣诞快乐";
        String lunar = String.Empty;
        var calendar = new ChineseLunisolarCalendar();
        if (date < calendar.MinSupportedDateTime || date > calendar.MaxSupportedDateTime) return null;
        int month = calendar.GetMonth(date), day = calendar.GetDayOfMonth(date), leap = calendar.GetLeapMonth(calendar.GetYear(date));
        if (leap > 0 && month == leap) return null;
        if (leap > 0 && month > leap) month--;
        if (month == 1 && day == 1) lunar = "春节快乐";
        if (month == 8 && day == 15) lunar = "中秋快乐";
        return lunar.Length == 0 ? null : lunar;
    }

    private void Celebrate(string holiday)
    {
        SpeakDialogue(holiday + "！", true);
        if (state == Idle && !pressed && !hasPeek)
        {
            clickReactions.Enqueue(holiday.StartsWith("春节") ? Jump : holiday.StartsWith("中秋") ? Inspect : Wave);
            clickReactions.Enqueue(holiday.StartsWith("圣诞") ? Wave : AskForAttention);
            Play(holiday.StartsWith("中秋") ? Wave : Jump);
        }
    }

    private void CloseCompanion()
    {
        if (companionWindow != null) companionWindow.Close();
        if (speechWindow != null) speechWindow.Close();
        if (voice != null) { CancelSpeech(); Marshal.ReleaseComObject(voice); voice = null; }
    }
}
