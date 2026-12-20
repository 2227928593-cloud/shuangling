using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Forms = System.Windows.Forms;

internal sealed partial class ShuanglingDesktop
{
    private MenuItem petStatus, todayMenu, quietMenu, stopMenu, haltMenu, tossMenu, sitWindowMenu, sitBarMenu, leaveMenu;
    private MenuItem shortFocus, longFocus, pauseFocus, endFocus;
    private const string SeatPrompt = "请在 10 秒内左键点一下想坐的窗口，Esc 取消。";
    private const string QuietHelp = "暂停自动玩耍、语音、主动聊天、桌面巡检和定时任务触发。仍可手动互动。";

    private static MenuItem Entry(ItemsControl parent, string title, Action action, string drawing = null)
    {
        var item = new MenuItem { Header = title, MinHeight = drawing == null ? 32 : 38 };
        if (drawing != null)
            item.Icon = new System.Windows.Shapes.Path { Data = Geometry.Parse(drawing),
                Stroke = SystemParameters.HighContrast ? SystemColors.MenuTextBrush : Brushes.SlateBlue,
                StrokeThickness = 1.5, Width = 16, Height = 16, Stretch = Stretch.Uniform };
        if (action != null) item.Click += delegate { action(); };
        parent.Items.Add(item);
        return item;
    }

    private ContextMenu BuildPetMenu()
    {
        var menu = new ContextMenu { MinWidth = 248, FontSize = 14, Padding = new Thickness(5) };
        if (!SystemParameters.HighContrast) menu.Background = Brushes.White;
        petStatus = Entry(menu, "霜铃", null);
        petStatus.IsEnabled = false;
        petStatus.FontWeight = FontWeights.SemiBold;
        stopMenu = Entry(menu, "停止执行", StopAgentTask);
        haltMenu = Entry(menu, "全部急停", () => SetEmergencyStop(true));
        if (!SystemParameters.HighContrast) stopMenu.Foreground = haltMenu.Foreground = Brushes.Firebrick;
        menu.Items.Add(new Separator());
        Entry(menu, "和我聊天", () => Navigate(Page.Chat), "M2,2 H18 V14 H9 L4,18 V14 H2 Z M5,7 H15 M5,10 H11");
        todayMenu = Entry(menu, "今日任务", () => OpenCompanion(StudyPage.Today), "M2,1 H17 V19 H2 Z M5,9 L8,12 14,6");
        var focus = Entry(menu, "专注计时", null, "M10,3 A8,8 0 1 1 9.99,3 M10,6 V11 L14,13 M7,0 H13");
        shortFocus = Entry(focus, "开始 25 分钟", () => StartFromMenu(25));
        longFocus = Entry(focus, "开始 50 分钟", () => StartFromMenu(50));
        pauseFocus = Entry(focus, "暂停", PauseOrResume);
        endFocus = Entry(focus, "结束专注", EndFocus);
        Entry(focus, "打开专注面板", () => OpenCompanion(StudyPage.Focus));
        quietMenu = Entry(menu, "勿扰模式", () => SetQuiet(!companion.Quiet), "M8,1 A9,9 0 1 0 19,12 A9,9 0 0 1 8,1 Z");
        quietMenu.ToolTip = QuietHelp;
        menu.Items.Add(new Separator());
        var ai = Entry(menu, "AI 助手", null, "M10,0 L12,7 19,10 12,12 10,19 7,12 0,10 7,7 Z");
        ai.Items.Add(autonomousActionMenuItem);
        Entry(ai, "让霜铃帮我做事", () => Navigate(Page.Execute));
        Entry(ai, "看看当前屏幕…", () => { Navigate(Page.Execute); screenButton.Focus(); });
        Entry(ai, "分析剪贴板文字 · 本机", AnalyzeClipboard);
        var captureMenu = Entry(ai, "截图贴图", null);
        Entry(captureMenu, "截图并贴到桌面 (Alt+S)", StartScreenCapture);
        Entry(captureMenu, "粘贴剪贴板图片到桌面", PinClipboardImage);
        closeAllPinsMenu = Entry(captureMenu, "关闭全部贴图", CloseAllPinWindows);
        Entry(ai, "打开应用…", () => { Navigate(Page.Execute); RequestLaunch(ToolIntent.OpenApp); });
        Entry(ai, "自动化任务", () => Navigate(Page.Workflows));
        AddWatchMenu(ai);
        Entry(ai, "执行记录", () => Navigate(Page.History));
        var play = Entry(menu, "桌宠互动", null, "M1,8 L2,1 7,5 H12 L17,1 18,8 V13 Q10,21 1,13 Z M6,9 V12 M13,9 V12");
        tossMenu = Entry(play, "抛个绒球", TossToy);
        sleepModeItem = Entry(play, "让霜铃睡觉", SleepManually);
        wakeModeItem = Entry(play, "叫醒霜铃", WakeManually);
        activityModeItem = Entry(play, "恢复自由活动", ResumeLife);
        sitWindowMenu = Entry(play, "坐到窗口边缘", delegate {
            SuspendAutonomy();
            seatButtonDown = (GetAsyncKeyState(1) & 0x8000) != 0;
            seatPickUntil = clock.ElapsedMilliseconds + 10000;
            Say(SeatPrompt, Inspect, false);
        });
        sitBarMenu = Entry(play, "坐到任务栏", () => SitOnTaskbar(true));
        leaveMenu = Entry(play, "离开当前位置", delegate {
            if (taskbarSitting) LeaveTaskbar(true);
            if (seatedWindow != IntPtr.Zero) { seatedWindow = IntPtr.Zero; Play(Jump); }
        });
        Entry(play, "查看陪伴日记", () => OpenCompanion(StudyPage.Diary));
        play.Items.Add(moodMenu);
        var display = Entry(menu, "显示与位置", null, "M1,2 H19 V14 H1 Z M10,14 V18 M5,18 H15");
        AddPetSizeMenu(display);
        AddLayerAndBehaviorMenu(display);
        menu.Items.Add(new Separator());
        Entry(menu, "设置中心", () => Navigate(Page.General), "M1,4 H6 M10,4 H19 M1,14 H12 M16,14 H19 M6,1 V7 H10 V1 Z M12,11 V17 H16 V11 Z");
        Entry(menu, "退出桌宠", Close, "M10,0 V10 M5,3 A8,8 0 1 0 15,3");
        menu.Opened += delegate { RefreshPetMenu(); };
        return menu;
    }

    private void StartFromMenu(int minutes)
    {
        if (focusUntil == DateTime.MinValue && pausedSeconds == 0) StartFocus(minutes);
        else OpenCompanion(StudyPage.Focus);
    }

    private string StudyCount()
    {
        if (companion.Tasks == null || companion.Day != DateTime.Today.ToString("yyyy-MM-dd")) return "";
        int count = companion.Tasks.Count(t => t != null);
        return count == 0 ? "" : companion.Tasks.Count(t => t != null && t.Done) + "/" + count;
    }

    private void RefreshPetMenu()
    {
        bool timing = focusUntil != DateTime.MinValue || pausedSeconds > 0;
        bool busy = socialRequest != null || taskManager.Current != null;
        int seconds = pausedSeconds > 0 ? pausedSeconds : timing ? Math.Max(0, (int)Math.Ceiling((focusUntil - reminderClock().Utc).TotalSeconds)) : 0;
        string stateText = timing ? (pausedSeconds > 0 ? "已暂停" : breakTime ? "休息中" : "专注中")
            + String.Format("  {0:00}:{1:00}", seconds / 60, seconds % 60) :
            lifeSleeping ? "正在睡觉" : companion.Quiet ? "勿扰中" : autonomyEnabled ? "自由活动中" : "安静待机";
        petStatus.Header = "霜铃   ·   " + (taskManager.Halted ? "已急停" : taskManager.Busy ? "正在执行 AI 任务" : busy ? "正在处理请求" : stateText);
        stopMenu.Visibility = socialRequest != null ? Visibility.Visible : Visibility.Collapsed;
        haltMenu.Visibility = (taskManager.Busy || watch != null || turnWorker != null) && !taskManager.Halted ? Visibility.Visible : Visibility.Collapsed;
        todayMenu.Header = ("今日任务      " + StudyCount()).TrimEnd();
        quietMenu.Header = "勿扰模式      " + (companion.Quiet ? "开" : CompanionQuiet ? "关 · 专注中自动安静" : "关");
        shortFocus.Visibility = longFocus.Visibility = timing ? Visibility.Collapsed : Visibility.Visible;
        pauseFocus.Visibility = endFocus.Visibility = timing ? Visibility.Visible : Visibility.Collapsed;
        pauseFocus.Header = pausedSeconds > 0 ? "继续计时" : "暂停计时";
        endFocus.Header = breakTime ? "结束休息" : "结束专注";
        RefreshStateMenu();
        tossMenu.IsEnabled = !lifeSleeping && !recycleBusy && !recycleHover;
        sleepModeItem.Visibility = lifeSleeping ? Visibility.Collapsed : Visibility.Visible;
        wakeModeItem.Visibility = lifeSleeping ? Visibility.Visible : Visibility.Collapsed;
        bool seated = taskbarSitting || seatedWindow != IntPtr.Zero;
        activityModeItem.Visibility = !lifeSleeping && !seated && autonomyEnabled ? Visibility.Visible : Visibility.Collapsed;
        leaveMenu.Visibility = seated ? Visibility.Visible : Visibility.Collapsed;
        sitWindowMenu.Visibility = sitBarMenu.Visibility = !seated && !lifeSleeping ? Visibility.Visible : Visibility.Collapsed;
        if (closeAllPinsMenu != null) closeAllPinsMenu.IsEnabled = pinWindows.Count > 0;
    }

    // Build the native tray from the same current commands, including check states.
    private static void CopyTrayItems(ItemCollection source, Forms.ToolStripItemCollection target)
    {
        foreach (object child in source)
        {
            if (child is Separator) { target.Add(new Forms.ToolStripSeparator()); continue; }
            var item = (MenuItem)child;
            if (item.Visibility != Visibility.Visible) continue;
            var entry = new Forms.ToolStripMenuItem((string)item.Header) {
                Checked = item.IsChecked, Enabled = item.IsEnabled, ToolTipText = item.ToolTip as string };
            if (item.HasItems) CopyTrayItems(item.Items, entry.DropDownItems);
            else entry.Click += delegate {
                if (!item.IsEnabled || item.Visibility != Visibility.Visible) return;
                if (item.IsCheckable) item.IsChecked = !item.IsChecked;
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            };
            target.Add(entry);
        }
    }
}
