using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

internal sealed partial class ShuanglingDesktop : Window
{
    private const int CellWidth = 192;
    private const int CellHeight = 208;
    private const int Idle = 0;
    private const int MoveRight = 1;
    private const int MoveLeft = 2;
    private const int Wave = 3;
    private const int Jump = 4;
    private const int Sulk = 5;
    private const int AskForAttention = 6;
    private const int Work = 7;
    private const int Inspect = 8;
    private const int HoverDelay = 1400;
    private const int ClickGap = 750;
    private const int FinalClickStage = 7;
    private const int ActivityPoll = 1200;
    private const int AwayThreshold = 45000;
    private const int WalkDuration = 780;
    private const int WalkDistance = 60;
    private const int RoamStartDelay = 3800;
    private static readonly int[] RoamPlayReactions = { Wave, AskForAttention };
    private const int WindowPoll = 350;
    private const int GripPoll = 52;
    private const int PeekMotionDelay = 120;
    private const int PeekMotionDuration = 260;
    private const int PeekEmergenceDuration = 840;
    private const int PeekPatDuration = 820;
    private const int PeekPatReactionCount = 2;
    private const int PeekDragDistance = 24;
    private const int PeekDragHold = 230;
    // Keep the visible claws slightly over the clip line so their transparent edges
    // cannot leave a gap, even when the pet turns its head.
    private const double WallRightAnchor = 109.0 / CellWidth;
    private const double WallLeftAnchor = 80.0 / CellWidth;
    private const double WallGripHeight = 118.0 / CellHeight;
    private const double WallBelowAnchor = 104.0 / CellHeight;
    private const double WallAboveAnchor = 1 - WallBelowAnchor;
    private static readonly int[] SingleClickReactions = { Wave, AskForAttention, Inspect };
    private static readonly int[] ExtraReactions = { Sulk, AskForAttention, Work, Inspect };
    private static readonly int[][] Timings = {
        new[] { 280, 110, 110, 140, 140, 320 },
        new[] { 120, 120, 120, 120, 120, 120, 120, 220 },
        new[] { 120, 120, 120, 120, 120, 120, 120, 220 },
        new[] { 140, 140, 140, 280 },
        new[] { 140, 140, 140, 140, 280 },
        new[] { 140, 140, 140, 140, 140, 140, 140, 240 },
        new[] { 150, 150, 150, 150, 150, 260 },
        new[] { 120, 120, 120, 120, 120, 220 },
        new[] { 150, 150, 150, 150, 150, 280 }
    };

    private readonly BitmapSource[,] sprites;
    private readonly Dictionary<WallEdge, BitmapSource> wallSprites;
    private readonly Dictionary<BitmapSource, Int32Rect> spriteBounds = new Dictionary<BitmapSource, Int32Rect>();
    private readonly Image picture = new Image { Stretch = Stretch.Uniform };
    private readonly Image wallPicture = new Image { Stretch = Stretch.Uniform, IsHitTestVisible = false, Opacity = 0 };
    private readonly Grid wallLayer = new Grid();
    private readonly RectangleGeometry wallClip = new RectangleGeometry();
    private readonly RotateTransform wallLean = new RotateTransform();
    private readonly TranslateTransform wallOffset = new TranslateTransform();
    private readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(26) };
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Random random = new Random();
    private readonly Queue<int> clickReactions = new Queue<int>();
    private readonly MenuItem activityStatus = new MenuItem { IsEnabled = false };
    private readonly MenuItem normalLayerMenu = new MenuItem { Header = "普通", IsCheckable = true };
    private readonly MenuItem alwaysOnTopMenu = new MenuItem { Header = "始终置顶", IsCheckable = true };
    private readonly MenuItem fullScreenMenu = new MenuItem { Header = "仅全屏时置顶", IsCheckable = true };
    private readonly MenuItem autonomyMenu = new MenuItem { Header = "自主行动", IsCheckable = true };
    private readonly MenuItem freeRoamMenu = new MenuItem { Header = "置顶时自由走动", IsCheckable = true };
    private readonly Forms.ToolStripMenuItem trayNormalLayerMenu = new Forms.ToolStripMenuItem("普通");
    private readonly Forms.ToolStripMenuItem trayAlwaysOnTopMenu = new Forms.ToolStripMenuItem("始终置顶");
    private readonly Forms.ToolStripMenuItem trayFullScreenMenu = new Forms.ToolStripMenuItem("仅全屏时置顶");
    private readonly Forms.ToolStripMenuItem trayAutonomyMenu = new Forms.ToolStripMenuItem("自主行动");
    private readonly Forms.ToolStripMenuItem trayFreeRoamMenu = new Forms.ToolStripMenuItem("置顶时自由走动");
    private readonly string autonomyOffFile = Path.Combine(
        Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "desktop-pet.autonomy-off");
    private readonly string fullScreenFile = Path.Combine(
        Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "desktop-pet.fullscreen-topmost");
    private readonly string alwaysOnTopFile = Path.Combine(
        Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "desktop-pet.always-topmost");
    private readonly string roamOffFile = Path.Combine(
        Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "desktop-pet.roam-off");
    private Forms.NotifyIcon trayIcon;
    private IntPtr handle;
    private int state, frame, lastRandom = -1, lastSingle = -1, clickCount;
    private long frameDeadline, hoverDeadline, lastClick, pressStarted;
    private ScreenPoint pressPoint, windowAtPress, lastDragPoint, hoverPoint;
    private bool pressed, dragging, hoverReacted, pressedWhilePeeking;
    private bool autonomyEnabled, greetingPending, walking, roaming, freeRoamEnabled, roamPlayNext, roamFollowUp;
    private long nextActivityCheck, nextAutonomousAction, nextRoamAction, walkStarted;
    private Activity activity = Activity.Unavailable;
    private int walkFrom, walkTo, walkFromY, walkToY, walkDuration;
    private bool alwaysOnTop, floatInFullScreen, foregroundFullScreen, hasPeek, peekPopped, peekGliding;
    private bool peekReturning, peekFollowUp, peekLeaving;
    private bool peekApproaching, peekReachedEdge, peekFollowingSelectedWindow;
    private ScreenPoint peekApproachFrom;
    private int peekTravelDuration;
    private long peekApproachStarted;
    private long nextWindowCheck, nextPeekPlay, peekReturnAt, peekPopStarted, peekIdleStarted, repositionAfter;
    private long peekPatStarted, peekPatUntil;
    private int peekPatReaction = -1;
    private bool holdPeekAfterPat;
    private IntPtr peekPatForeground;
    private double peekReveal, peekStartReveal;
    private IntPtr peekOwner;
    private IntPtr thrownFromWindow;
    private ScreenRect lastGripCover;
    private long lastGripSample, lastGripMovement, thrownUntil;
    private int peekWidth, peekHeight;
    private PeekPlacement peek;

    private enum Activity { Unavailable, Coding, Browsing, Documents, Files, Communications, Other, Away }
    private enum WallEdge { Right, Left, Below, Above }
    private enum LayerMode { Normal, FullScreen, Always }

    [STAThread]
    private static void Main(string[] args)
    {
        RunPetWithShell(args);
    }

    private ShuanglingDesktop()
    {
        sprites = ReadSprites();
        wallSprites = ReadWallSprites();
        Title = "大肥龙桌宠";
        LoadPetSize();
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        UseLayoutRounding = true;
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(wallPicture, BitmapScalingMode.HighQuality);
        var overlay = new Grid();
        overlay.Children.Add(picture);
        wallLayer.Children.Add(wallPicture);
        overlay.Children.Add(wallLayer);
        overlay.Children.Add(companionEffect);
        var wallTransform = new TransformGroup();
        wallTransform.Children.Add(wallLean);
        wallTransform.Children.Add(wallOffset);
        wallPicture.RenderTransform = wallTransform;
        Content = overlay;

        Rect desktop = SystemParameters.WorkArea;
        Left = desktop.Right - Width - 24;
        Top = desktop.Bottom - Height - 12;

        var menu = new ContextMenu();
        AddStateMenu(menu);
        AddToyMenu(menu);
        menu.Items.Add(new Separator());
        autonomyEnabled = !File.Exists(autonomyOffFile);
        alwaysOnTop = File.Exists(alwaysOnTopFile);
        floatInFullScreen = File.Exists(fullScreenFile);
        freeRoamEnabled = !File.Exists(roamOffFile);
        AddLayerAndBehaviorMenu(menu);
        AddPetSizeMenu(menu);
        AddCompanionMenu(menu);
        AddQuickStartup(menu);
        AddRecycleMenu(menu);
        AddShellRecycleMenu(menu);
        AddLifeMenu(menu);
        InitializePersonality(menu);
        proactiveSwitch.IsChecked = identities.Data.Proactive;
        proactiveSwitch.Click += delegate { SetProactive(proactiveSwitch.IsChecked); };
        menu.Items.Add(proactiveSwitch);
        SyncRoamMenus();
        SyncTopmostMenus();
        ApplyTopmost();
        ShowActivityStatus();
        menu.Opened += delegate { SuspendAutonomy(); };
        menu.Items.Add(new Separator());
        var exit = new MenuItem { Header = "退出大肥龙" };
        exit.Click += delegate { Close(); };
        menu.Items.Add(exit);
        picture.ContextMenu = menu;
        wallPicture.ContextMenu = menu;

        SourceInitialized += delegate {
            var source = (HwndSource)PresentationSource.FromVisual(this);
            handle = source.Handle;
            source.AddHook(KeepDesktopFocus);
            RegisterEmergencyStopHotkey(source);
            CreateTrayIcon();
        };
        picture.MouseLeftButtonDown += BeginPress;
        wallPicture.MouseLeftButtonDown += BeginPress;
        picture.MouseMove += ContinuePress;
        picture.MouseLeftButtonUp += EndPress;
        overlay.MouseUp += delegate(object sender, MouseButtonEventArgs e) {
            if (e.ChangedButton != MouseButton.Middle || pressed || lifeSleeping) return;
            if (!TryPatPeek(clock.ElapsedMilliseconds)) PlayRandomReaction();
            e.Handled = true;
        };
        picture.LostMouseCapture += delegate { CancelPress(); };
        timer.Tick += delegate { Animate(); };
        ConnectRecycleDrop(overlay);
        Closed += delegate {
            PythonPlanner.Shutdown();
            UnregisterEmergencyStopHotkey();
            InvalidateReminder();
            timer.Stop();
            CancelToy();
            CloseFireScene();
            if (socialRequest != null) socialRequest.Cancel();
            if (personalityWindow != null) personalityWindow.Close();
            CloseCompanion();
            if (trayIcon != null)
            {
                trayIcon.Visible = false;
                trayIcon.ContextMenuStrip.Dispose();
                trayIcon.Icon.Dispose();
                trayIcon.Dispose();
            }
        };
        Play(Idle);
        timer.Start();
    }

    private void PlayReaction(int reaction)
    {
        InterruptLifestyle();
        SuspendAutonomy();
        ResetClickSequence();
        hoverReacted = true;
        Play(reaction);
    }

    private void PlayRandomReaction()
    {
        lastRandom = PickDifferent(ExtraReactions.Length, lastRandom);
        PlayReaction(ExtraReactions[lastRandom]);
    }

    private int PickDifferent(int count, int previous)
    {
        if (previous < 0) return random.Next(count);
        int choice = random.Next(count - 1);
        return choice >= previous ? choice + 1 : choice;
    }

    private void ResetClickSequence()
    {
        clickCount = 0;
        clickReactions.Clear();
    }

    private void ReactToLeftClick(long now)
    {
        InterruptLifestyle();
        lifeHappyUntil = now + 6500;
        SuspendAutonomy();
        if (now - lastClick > ClickGap)
        {
            TryClickDialogue(now);
            ResetClickSequence();
        }
        lastClick = now;
        hoverReacted = true;

        if (clickCount == FinalClickStage)
        {
            if (state == Idle)
            {
                clickReactions.Enqueue(AskForAttention);
                Play(Inspect);
            }
            return;
        }

        switch (++clickCount)
        {
            case 1:
                lastSingle = PickDifferent(SingleClickReactions.Length, lastSingle);
                Play(SingleClickReactions[lastSingle]);
                SpeakClickLater(now, state);
                break;
            case 2:
                Play(Jump);
                break;
            case 3:
                QueueClickReaction(Wave);
                break;
            case 5:
                QueueClickReaction(Sulk);
                break;
            case FinalClickStage:
                QueueClickReaction(Inspect);
                QueueClickReaction(AskForAttention);
                break;
        }
    }

    private void QueueClickReaction(int reaction)
    {
        if (state == Idle) Play(reaction);
        else clickReactions.Enqueue(reaction);
    }

    private static BitmapSource[,] ReadSprites()
    {
        var result = new BitmapSource[11, 8];
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Shuangling.png"))
        {
            var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            BitmapSource atlas = decoder.Frames[0];
            if (atlas.PixelWidth != 8 * CellWidth || atlas.PixelHeight != 11 * CellHeight)
                throw new InvalidOperationException("Unexpected sprite sheet dimensions.");
            for (int row = 0; row < result.GetLength(0); row++)
            {
                int count = row >= 9 ? 8 : Timings[row].Length;
                for (int col = 0; col < count; col++)
                {
                    var sprite = new CroppedBitmap(atlas, new Int32Rect(col * CellWidth, row * CellHeight, CellWidth, CellHeight));
                    sprite.Freeze();
                    result[row, col] = sprite;
                }
            }
        }
        return result;
    }

    private static Dictionary<WallEdge, BitmapSource> ReadWallSprites()
    {
        var result = new Dictionary<WallEdge, BitmapSource>();
        var names = new Dictionary<WallEdge, string> {
            { WallEdge.Right, "wall-right" }, { WallEdge.Left, "wall-left" }, { WallEdge.Below, "wall-below" }
        };
        foreach (var pose in names)
        {
            using (var image = Assembly.GetExecutingAssembly().GetManifestResourceStream(pose.Value + ".png"))
            {
                var decoder = new PngBitmapDecoder(image, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                BitmapSource sprite = decoder.Frames[0];
                if (sprite.PixelWidth != CellWidth || sprite.PixelHeight != CellHeight)
                    throw new InvalidOperationException("Unexpected wall-cling sprite dimensions.");
                sprite.Freeze();
                result.Add(pose.Key, sprite);
            }
        }
        var upsideDown = new TransformedBitmap(result[WallEdge.Below], new RotateTransform(180));
        upsideDown.Freeze();
        result.Add(WallEdge.Above, upsideDown);
        return result;
    }

    private void Play(int requestedState)
    {
        state = requestedState;
        frame = 0;
        frameDeadline = clock.ElapsedMilliseconds + Timings[state][0];
        picture.Source = sprites[state, 0];
    }

    private void Animate()
    {
        long now = clock.ElapsedMilliseconds;
        if (TickShellRecycle(now)) return;
        CompanionTick(now);
        TryClickDialogue(now);
        PositionSpeechBubble();
        if (DrawRecyclePose(now)) { if (lifeSleeping) InterruptLifestyle(); return; }
        UpdateWindowBehavior(now);
        PersonalityTick(now);
        if (TickToy(now)) return;
        if (peekApproaching && !pressed && !picture.ContextMenu.IsOpen) AdvancePeekApproach(now);
        if (peekGliding && !pressed && !picture.ContextMenu.IsOpen) AdvancePeekPop(now);
        UpdatePeekVisual(now);
        UpdateLife(now);
        if (DrawLifePose(now)) return;
        UpdateAutonomy(now);
        if (DrawCompanionPose(now)) return;
        if (state == Idle && !pressed && !picture.ContextMenu.IsOpen && ((hasPeek && !peekPopped) || ReactToHover() || ShowGaze(now))) return;
        if (DrawWeatherAction(now)) return;
        if (now >= frameDeadline)
        {
            frame++;
            if (frame == Timings[state].Length)
            {
                if (state >= Wave)
                {
                    if (clickReactions.Count != 0) Play(clickReactions.Dequeue());
                    else if (peekFollowUp && state == Jump)
                    {
                        peekFollowUp = false;
                        Play(random.Next(2) == 0 ? Wave : AskForAttention);
                    }
                    else if (roamFollowUp && state == Jump)
                    {
                        roamFollowUp = false;
                        Play(RoamPlayReactions[random.Next(RoamPlayReactions.Length)]);
                    }
                    else Play(Idle);
                    return;
                }
                frame = 0;
            }
            frameDeadline = now + Timings[state][frame];
        }
        BitmapSource current = sprites[state, frame];
        if (picture.Source != current) picture.Source = current;
    }

    private void SetAutonomy(bool enabled)
    {
        if (!enabled) InterruptLifestyle();
        autonomyEnabled = enabled;
        SyncRoamMenus();
        activity = Activity.Unavailable;
        greetingPending = false;
        nextActivityCheck = 0;
        nextWindowCheck = 0;
        SuspendAutonomy();
        if (CanFreeRoam) nextRoamAction = clock.ElapsedMilliseconds + RoamStartDelay;
        ShowActivityStatus();
        try
        {
            if (enabled) File.Delete(autonomyOffFile);
            else using (File.Create(autonomyOffFile)) { }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void SuspendAutonomy()
    {
        CancelToy();
        long now = clock.ElapsedMilliseconds;
        nextAutonomousAction = now + 12000;
        nextRoamAction = now + 10000;
        roamFollowUp = false;
        if (!walking) return;
        StopWalk();
    }

    private void UpdateAutonomy(long now)
    {
        if (!autonomyEnabled || CompanionQuiet || lifeSleeping || taskbarSitting || seatedWindow != IntPtr.Zero || handle == IntPtr.Zero) return;
        if (now >= nextActivityCheck)
        {
            nextActivityCheck = now + ActivityPoll;
            ObserveActivity(ReadActivity(), now);
        }
        if (walking)
        {
            if (roaming && (!(lifestyleWalking ? LifeCanWalk : CanFreeRoam) || picture.IsMouseOver))
            {
                nextRoamAction = now + 8000;
                StopWalk();
                return;
            }
            AdvanceWalk(now);
            return;
        }
        if (state != Idle || pressed || picture.IsMouseOver || picture.ContextMenu.IsOpen || hasPeek) return;
        if (CanFreeRoam)
        {
            UpdateFreeRoam(now);
            return;
        }
        if (now < nextAutonomousAction || foregroundFullScreen) return;
        int reaction = ActivityReaction(activity, greetingPending);
        greetingPending = false;
        nextAutonomousAction = now + random.Next(42000, 68001);
        if (activity == Activity.Away && StartWalk(now)) return;
        if (reaction != Idle) Play(reaction);
    }

    private void ObserveActivity(Activity observed, long now)
    {
        if (observed == activity) return;
        greetingPending = activity == Activity.Away && observed != Activity.Unavailable && observed != Activity.Communications;
        activity = observed;
        if (walking && (roaming ? (!lifestyleWalking && !RoamActivityAllowed) : activity != Activity.Away)) StopWalk();
        nextAutonomousAction = now + (greetingPending ? 2200 : activity == Activity.Away ? 3500 : 6000);
        ShowActivityStatus();
    }

    private static int ActivityReaction(Activity applicable, bool greeting)
    {
        if (applicable == Activity.Communications || applicable == Activity.Unavailable) return Idle;
        if (greeting) return Wave;
        switch (applicable)
        {
            case Activity.Coding:
            case Activity.Documents: return Work;
            case Activity.Browsing:
            case Activity.Files:
            case Activity.Away: return Inspect;
            default: return Idle;
        }
    }

    private void ShowActivityStatus()
    {
        if (!autonomyEnabled) { activityStatus.Header = "应用感知已关闭"; return; }
        string label;
        switch (activity)
        {
            case Activity.Coding: label = "编程或 AI 工具"; break;
            case Activity.Browsing: label = "浏览器"; break;
            case Activity.Documents: label = "文档或表格"; break;
            case Activity.Files: label = "文件管理"; break;
            case Activity.Communications: label = "通讯应用 · 安静陪伴"; break;
            case Activity.Other: label = "其他应用"; break;
            case Activity.Away: label = "暂时离开"; break;
            default: label = "等待识别"; break;
        }
        activityStatus.Header = "当前活动：" + label;
    }

    private static Activity ReadActivity()
    {
        IntPtr window = GetForegroundWindow();
        if (window == IntPtr.Zero) return Activity.Unavailable;
        uint processId;
        GetWindowThreadProcessId(window, out processId);
        if (processId == 0) return Activity.Unavailable;
        string name;
        try
        {
            using (Process process = Process.GetProcessById((int)processId)) name = process.ProcessName;
        }
        catch (ArgumentException) { return Activity.Unavailable; }
        catch (InvalidOperationException) { return Activity.Unavailable; }
        catch (System.ComponentModel.Win32Exception) { return Activity.Unavailable; }
        var input = new LastInput { Size = (uint)Marshal.SizeOf(typeof(LastInput)) };
        uint inactive = GetLastInputInfo(ref input) ? unchecked((uint)Environment.TickCount - input.Tick) : 0;
        return ClassifyActivity(name, inactive);
    }

    private static Activity ClassifyActivity(string processName, uint inactive)
    {
        string normalized = processName.ToLowerInvariant();
        switch (normalized)
        {
            case "lockapp": case "logonui": return Activity.Unavailable;
            case "ms-teams": case "teams": case "zoom": case "webex": case "slack": case "dingtalk": case "feishu":
                return Activity.Communications;
        }
        if (inactive >= AwayThreshold) return Activity.Away;
        switch (normalized)
        {
            case "code": case "code - insiders": case "cursor": case "codex": case "chatgpt": case "devenv":
            case "idea64": case "pycharm64": case "windsurf": case "windowsterminal": case "powershell": case "pwsh":
                return Activity.Coding;
            case "chrome": case "msedge": case "firefox": case "brave": case "opera": case "vivaldi": case "arc":
                return Activity.Browsing;
            case "winword": case "excel": case "powerpnt": case "onenote": case "wps": case "et": case "wpp":
                return Activity.Documents;
            case "explorer": return Activity.Files;
            default: return Activity.Other;
        }
    }

    private bool StartWalk(long now)
    {
        ScreenRect window, area;
        if (!ReadWalkArea(out window, out area)) return false;
        int destination = WalkTarget(window, area, random.Next(2) == 0);
        if (destination == window.Left) return false;
        BeginWalk(window, destination, window.Top, WalkDuration, now, false);
        return true;
    }

    private bool ModeRequestsTopmost { get { return alwaysOnTop || (foregroundFullScreen && floatInFullScreen); } }
    private bool CanFreeRoam { get { return autonomyEnabled && freeRoamEnabled && ModeRequestsTopmost; } }
    private bool RoamActivityAllowed { get { return activity != Activity.Unavailable && activity != Activity.Communications; } }

    private void UpdateFreeRoam(long now)
    {
        if (!RoamActivityAllowed || now < nextRoamAction) return;
        if (greetingPending)
        {
            greetingPending = false;
            nextRoamAction = now + RoamStartDelay;
            Play(Wave);
            return;
        }
        if (!StartRoam(now)) FinishRoaming(now);
    }

    private bool StartRoam(long now)
    {
        ScreenRect window, area;
        if (!ReadWalkArea(out window, out area)) return false;
        ScreenPoint target;
        if (!TryRoamTarget(window, area, random, out target)) return false;
        int dx = target.X - window.Left;
        int dy = target.Y - window.Top;
        int duration = Clamp(660 + (int)(Math.Sqrt((double)dx * dx + (double)dy * dy) * 6), 1000, 4700);
        BeginWalk(window, target.X, target.Y, duration, now, true);
        return true;
    }

    private bool ReadWalkArea(out ScreenRect window, out ScreenRect area)
    {
        area = new ScreenRect();
        if (!GetWindowRect(handle, out window)) return false;
        var monitor = new MonitorInfo { Size = (uint)Marshal.SizeOf(typeof(MonitorInfo)) };
        IntPtr screen = MonitorFromWindow(handle, 2);
        if (screen == IntPtr.Zero || !GetMonitorInfo(screen, ref monitor)) return false;
        area = monitor.WorkArea;
        return true;
    }

    private static bool TryRoamTarget(ScreenRect window, ScreenRect area, Random rng, out ScreenPoint target)
    {
        target = new ScreenPoint();
        int minX = area.Left + 8;
        int minY = area.Top + 8;
        int maxX = area.Right - (window.Right - window.Left) - 8;
        int maxY = area.Bottom - (window.Bottom - window.Top) - 8;
        if (minX > maxX || minY > maxY) return false;
        int currentX = Clamp(window.Left, minX, maxX);
        int currentY = Clamp(window.Top, minY, maxY);
        minX = Math.Max(minX, currentX - 520);
        maxX = Math.Min(maxX, currentX + 520);
        minY = Math.Max(minY, currentY - 310);
        maxY = Math.Min(maxY, currentY + 310);
        for (int attempt = 0; attempt < 6; attempt++)
        {
            target.X = rng.Next(minX, maxX + 1);
            target.Y = rng.Next(minY, maxY + 1);
            if (Math.Abs(window.Left - target.X) + Math.Abs(window.Top - target.Y) >= 125) return true;
        }
        target.X = currentX - minX > maxX - currentX ? minX : maxX;
        target.Y = currentY - minY > maxY - currentY ? minY : maxY;
        return Math.Abs(window.Left - target.X) + Math.Abs(window.Top - target.Y) >= 60;
    }

    private void BeginWalk(ScreenRect window, int x, int y, int duration, long now, bool free)
    {
        walkFrom = window.Left;
        walkTo = x;
        walkFromY = window.Top;
        walkToY = y;
        walkDuration = duration;
        walkStarted = now;
        walking = true;
        roaming = free;
        Play(walkTo >= walkFrom ? MoveRight : MoveLeft);
    }

    private void StopWalk()
    {
        walking = roaming = lifestyleWalking = false;
        Play(Idle);
    }

    private void StopFreeRoam()
    {
        roamFollowUp = false;
        if (roaming) StopWalk();
    }

    private void FinishRoaming(long now)
    {
        nextRoamAction = now + random.Next(8500, 15001);
        int reaction = ActivityReaction(activity, greetingPending);
        if (greetingPending)
        {
            greetingPending = false;
            Play(Wave);
            return;
        }
        if (roamPlayNext)
        {
            roamFollowUp = true;
            Play(Jump);
        }
        else Play(reaction == Idle ? Inspect : reaction);
        roamPlayNext = !roamPlayNext;
    }

    private static int WalkTarget(ScreenRect window, ScreenRect area, bool right)
    {
        int min = area.Left;
        int max = area.Right - (window.Right - window.Left);
        if (window.Left < min || window.Left > max) return window.Left;
        int direction = right ? WalkDistance : -WalkDistance;
        int destination = window.Left + direction;
        if (destination < min || destination > max) destination = window.Left - direction;
        return Math.Max(min, Math.Min(max, destination));
    }

    private void AdvanceWalk(long now)
    {
        double progress = Math.Max(0, Math.Min(1, (now - walkStarted) / (double)walkDuration));
        double eased = progress * progress * (3 - 2 * progress);
        int x = walkFrom + (int)Math.Round((walkTo - walkFrom) * eased);
        int y = walkFromY + (int)Math.Round((walkToY - walkFromY) * eased);
        SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, 0x15);
        if (progress < 1) return;
        bool finishedRoam = roaming;
        bool finishedLifeWalk = lifestyleWalking;
        walking = roaming = lifestyleWalking = false;
        if (finishedLifeWalk) { nextLifeAction = now + random.Next(18000, 30001); Play(Inspect); }
        else if (finishedRoam) FinishRoaming(now);
        else Play(Inspect);
    }

    private void CreateTrayIcon()
    {
        var menu = new Forms.ContextMenuStrip();
        var layers = new Forms.ToolStripMenuItem("置顶模式");
        trayNormalLayerMenu.Click += delegate { SetLayerMode(LayerMode.Normal); };
        trayFullScreenMenu.Click += delegate { SetLayerMode(LayerMode.FullScreen); };
        trayAlwaysOnTopMenu.Click += delegate { SetLayerMode(LayerMode.Always); };
        layers.DropDownItems.AddRange(new Forms.ToolStripItem[] { trayNormalLayerMenu, trayFullScreenMenu, trayAlwaysOnTopMenu });
        menu.Items.Add(layers);
        var behavior = new Forms.ToolStripMenuItem("自动行为");
        trayAutonomyMenu.Click += delegate { SetAutonomy(!autonomyEnabled); };
        trayFreeRoamMenu.Click += delegate { SetFreeRoam(!freeRoamEnabled); };
        behavior.DropDownItems.AddRange(new Forms.ToolStripItem[] { trayAutonomyMenu, trayFreeRoamMenu });
        menu.Items.Add(behavior);
        AddPetSizeTray(menu);
        AddTrayStartup(menu);
        AddTrayStateMenu(menu);
        menu.Items.Add("学习与陪伴", null, delegate { OpenCompanion(0); });
        menu.Items.Add("人格与主动对话", null, delegate { OpenPersonality(); });
        menu.Items.Add("坐到任务栏", null, delegate { SitOnTaskbar(true); });
        menu.Items.Add("分析剪贴板", null, delegate { AnalyzeClipboard(); });
        menu.Items.Add("退出大肥龙", null, delegate { Close(); });
        var icon = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
        trayIcon = new Forms.NotifyIcon {
            Text = "大肥龙桌宠",
            Icon = icon ?? (System.Drawing.Icon)System.Drawing.SystemIcons.Application.Clone(),
            ContextMenuStrip = menu,
            Visible = true
        };
    }

    private void AddLayerAndBehaviorMenu(ContextMenu menu)
    {
        var layers = new MenuItem { Header = "置顶模式" };
        normalLayerMenu.Click += delegate { SetLayerMode(LayerMode.Normal); };
        fullScreenMenu.Click += delegate { SetLayerMode(LayerMode.FullScreen); };
        alwaysOnTopMenu.Click += delegate { SetLayerMode(LayerMode.Always); };
        layers.Items.Add(normalLayerMenu);
        layers.Items.Add(fullScreenMenu);
        layers.Items.Add(alwaysOnTopMenu);
        menu.Items.Add(layers);
        var behavior = new MenuItem { Header = "自动行为" };
        autonomyMenu.Click += delegate { SetAutonomy(autonomyMenu.IsChecked); };
        freeRoamMenu.Click += delegate { SetFreeRoam(freeRoamMenu.IsChecked); };
        behavior.Items.Add(autonomyMenu);
        behavior.Items.Add(freeRoamMenu);
        behavior.Items.Add(activityStatus);
        menu.Items.Add(behavior);
    }

    private void SetLayerMode(LayerMode mode)
    {
        alwaysOnTop = mode == LayerMode.Always;
        floatInFullScreen = mode == LayerMode.FullScreen;
        long now = clock.ElapsedMilliseconds;
        if (alwaysOnTop && hasPeek)
        {
            ClearPeek();
            UpdatePeekVisual(now);
        }
        SyncTopmostMenus();
        ApplyTopmost();
        nextWindowCheck = 0;
        UpdateWindowBehavior(now);
        SaveToggle(alwaysOnTopFile, alwaysOnTop);
        SaveToggle(fullScreenFile, floatInFullScreen);
    }

    private void SyncTopmostMenus()
    {
        alwaysOnTopMenu.IsChecked = trayAlwaysOnTopMenu.Checked = alwaysOnTop;
        fullScreenMenu.IsChecked = trayFullScreenMenu.Checked = !alwaysOnTop && floatInFullScreen;
        normalLayerMenu.IsChecked = trayNormalLayerMenu.Checked = !alwaysOnTop && !floatInFullScreen;
    }

    private void ApplyTopmost()
    {
        bool requested = ModeRequestsTopmost || (taskbarSitting && !foregroundFullScreen);
        if (Topmost == requested) return;
        Topmost = requested;
        if (requested) nextRoamAction = clock.ElapsedMilliseconds + RoamStartDelay;
        else StopFreeRoam();
    }

    private void SetFreeRoam(bool enabled)
    {
        freeRoamEnabled = enabled;
        SyncRoamMenus();
        nextRoamAction = clock.ElapsedMilliseconds + RoamStartDelay;
        if (!enabled) StopFreeRoam();
        SaveToggle(roamOffFile, !enabled);
    }

    private void SyncRoamMenus()
    {
        autonomyMenu.IsChecked = trayAutonomyMenu.Checked = autonomyEnabled;
        freeRoamMenu.IsChecked = trayFreeRoamMenu.Checked = freeRoamEnabled;
        freeRoamMenu.IsEnabled = trayFreeRoamMenu.Enabled = autonomyEnabled;
    }

    private static void SaveToggle(string path, bool enabled)
    {
        try
        {
            if (enabled) using (File.Create(path)) { }
            else File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void UpdateWindowBehavior(long now)
    {
        if (handle == IntPtr.Zero || now < nextWindowCheck) return;
        nextWindowCheck = now + (hasPeek ? GripPoll : WindowPoll);
        TrackForeground(GetForegroundWindow(), now);
    }

    private void TrackForeground(IntPtr owner, long now)
    {
        ScreenRect foreground, current;
        var screen = new MonitorInfo { Size = (uint)Marshal.SizeOf(typeof(MonitorInfo)) };
        if (!GetWindowRect(handle, out current)) return;
        IntPtr activeWindow = owner;
        owner = ResolvePeekForeground(owner, current, now);
        ScreenRect anchor = current;
        if (hasPeek && !peekApproaching)
            anchor = new ScreenRect { Left = peek.X, Top = peek.Y, Right = peek.X + peekWidth, Bottom = peek.Y + peekHeight };
        IntPtr monitor = MonitorFromRect(ref anchor, 2);
        if (!GetMonitorInfo(monitor, ref screen)) return;
        bool hasForeground = TryReadForeground(owner, out foreground);
        if (hasForeground) lastSitCandidate = owner;
        ObserveLifeForeground(owner, hasForeground, foreground, now);
        foregroundFullScreen = hasForeground
            && CoversMonitor(foreground, screen.Bounds)
            && (!IsZoomed(owner) || (GetWindowLong(owner, -16) & 0x00C00000) == 0);
        ApplyTopmost();
        if (alwaysOnTop || taskbarSitting)
            UpdateTaskbarPlacement(monitor, screen, current);
        if (lifeSleeping || taskbarSitting) return;
        if (UpdateSeat()) return;
        if (alwaysOnTop || peekLeaving) return;
        if (hasPeek && !peekApproaching && !peekPopped && !pressed && !picture.ContextMenu.IsOpen)
        {
            ScreenRect activeBounds = foreground;
            bool hasActiveBounds = activeWindow == owner ? hasForeground : TryReadForeground(activeWindow, out activeBounds);
            if (TrackCoverDrag(hasActiveBounds ? activeWindow : IntPtr.Zero, activeBounds, current, now)) return;
        }
        if (hasPeek && (!peekApproaching || peekReachedEdge) && hasForeground && owner != peekOwner &&
            !foregroundFullScreen && IsWindowVisible(peekOwner))
        {
            ScreenRect attachedCover;
            if (TryReadForeground(peekOwner, out attachedCover))
            {
                owner = peekOwner;
                foreground = attachedCover;
            }
        }
        if (peekApproaching)
        {
            if (!pressed && !picture.ContextMenu.IsOpen)
                TrackPeekApproach(hasForeground ? owner : IntPtr.Zero, foreground, current, screen.WorkArea, now);
            return;
        }
        if (pressed || state != Idle || picture.ContextMenu.IsOpen || now < repositionAfter) return;
        if (owner == thrownFromWindow && now < thrownUntil) return;

        bool hanging = hasPeek && owner == peekOwner && !peekApproaching && !peekPopped;
        if (hasPeek && owner == peekOwner && hasForeground && !foregroundFullScreen)
        {
            int dx = foreground.Left - lastGripCover.Left;
            int dy = foreground.Top - lastGripCover.Top;
            long interval = now - lastGripSample;
            if (hanging && lastGripSample != 0 && interval > 0)
            {
                bool sameSize = Math.Abs((foreground.Right - foreground.Left) - (lastGripCover.Right - lastGripCover.Left)) < 8 &&
                    Math.Abs((foreground.Bottom - foreground.Top) - (lastGripCover.Bottom - lastGripCover.Top)) < 8;
                if (sameSize && IsFastGripMotion(dx, dy, interval))
                {
                    ThrowFromGrip(owner, current, screen.WorkArea, now);
                    return;
                }
                if (dx != 0 || dy != 0 || !foreground.Equals(lastGripCover))
                {
                    lastGripMovement = now;
                    anchor.Left += dx; anchor.Right += dx; anchor.Top += dy; anchor.Bottom += dy;
                    IntPtr movedMonitor = MonitorFromRect(ref anchor, 2);
                    if (movedMonitor != monitor) GetMonitorInfo(movedMonitor, ref screen);
                }
            }
            lastGripCover = foreground;
            lastGripSample = now;
        }

        bool attachedToCover = hasPeek && owner == peekOwner;
        ScreenRect subject = attachedToCover ? anchor : hasForeground ? VisiblePetBounds(current) : current;
        int overlap = hasForeground ? OverlapArea(subject, foreground) : 0;
        int required = attachedToCover ? 1 : Math.Max(1, OverlapArea(subject, subject) / 6);
        bool covered = overlap >= required && (attachedToCover || IsWindowAbovePet(owner));
        if (!attachedToCover) anchor = current;
        if (!covered || foregroundFullScreen || !autonomyEnabled)
        {
            if (hasPeek && !covered && autonomyEnabled)
            {
                LeavePeek(hasForeground ? owner : IntPtr.Zero, current, now);
                return;
            }
            if (hasPeek) ClearPeek();
            if (covered && !Topmost)
                PositionPet(owner, current.Left, current.Top);
            return;
        }

        PeekPlacement candidate;
        if (!TryFindPeek(anchor, foreground, screen.WorkArea, hanging ? (WallEdge?)peek.Edge : null, out candidate))
        {
            PositionPet(owner, current.Left, current.Top);
            ClearPeek();
            return;
        }

        if (hanging && !peek.Equals(candidate))
        {
            peek = candidate;
            PositionPet(owner, peek.X, peek.Y);
        }
        else if (!hasPeek || peekOwner != owner || !peek.Equals(candidate))
            StartPeekApproach(owner, foreground, current, candidate, now);
        else if (peekPopped && !peekReturning && now >= peekReturnAt && !picture.IsMouseOver)
        {
            peekReturning = true;
            peekFollowUp = false;
            StartPeekMotion(now);
            Play(Jump);
        }
        else if (!peekApproaching && !peekPopped && peek.CanPop && now >= nextPeekPlay &&
                 now - lastGripMovement >= 650 && !picture.IsMouseOver && !wallPicture.IsMouseOver && !CompanionQuiet)
        {
            BeginPeekPlay(now, true);
            nextPeekPlay = now + random.Next(50000, 80001);
        }
    }

    private void TrackPeekApproach(IntPtr owner, ScreenRect cover, ScreenRect current, ScreenRect area, long now)
    {
        bool sameCover = owner == peekOwner;
        bool followSelection = sameCover ? peekFollowingSelectedWindow : !peekReachedEdge;
        if (owner != IntPtr.Zero && IsWindowVisible(owner) && !foregroundFullScreen && autonomyEnabled &&
            (followSelection || OverlapArea(current, cover) > 0))
        {
            if (sameCover && cover.Equals(lastGripCover)) return;
            if (followSelection)
            {
                var targetMonitor = new MonitorInfo { Size = (uint)Marshal.SizeOf(typeof(MonitorInfo)) };
                if (GetMonitorInfo(MonitorFromRect(ref cover, 2), ref targetMonitor))
                    area = targetMonitor.WorkArea;
            }
            PeekPlacement candidate;
            if (TryFindPeek(current, cover, area, sameCover ? (WallEdge?)peek.Edge : null, out candidate))
            {
                StartPeekApproach(owner, cover, current, candidate, now, followSelection);
                return;
            }
        }

        SuspendAutonomy();
        if (owner == IntPtr.Zero || (GetWindowLong(owner, -20) & 0x8) != 0)
            SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0, 0x213);
        else
            PositionPet(owner, current.Left, current.Top);
        ClearPeek();
        Play(Idle);
        UpdatePeekVisual(now);
    }

    private IntPtr ResolvePeekForeground(IntPtr owner, ScreenRect pet, long now)
    {
        if (!hasPeek || peekLeaving) return owner;
        if (!IsWindowVisible(peekOwner) || IsIconic(peekOwner))
        {
            holdPeekAfterPat = false;
            return owner;
        }
        if (dropPeekOwner == peekOwner)
        {
            if (owner == dropForeground) return peekOwner;
            dropPeekOwner = IntPtr.Zero;
        }
        if (owner == handle || (speechHandle != IntPtr.Zero && owner == speechHandle)) return peekOwner;
        if (!holdPeekAfterPat) return owner;

        ScreenPoint cursor;
        bool cursorOnPet = GetCursorPos(out cursor) && cursor.X >= pet.Left && cursor.X < pet.Right &&
                           cursor.Y >= pet.Top && cursor.Y < pet.Bottom;
        bool outsideClick = !cursorOnPet && (GetAsyncKeyState(1) & 0x8000) != 0;
        if (owner == peekOwner || cursorOnPet || (now < peekPatUntil && !outsideClick))
        {
            peekPatForeground = owner;
            return peekOwner;
        }

        // Focus changes from the pat can outlast the artwork animation. Keep the existing
        // wall until a new foreground transition or an outside click is observed.
        if (owner == peekPatForeground && !outsideClick) return peekOwner;
        holdPeekAfterPat = false;
        return owner;
    }

    private static bool IsFastGripMotion(int dx, int dy, long milliseconds)
    {
        if (milliseconds <= 0 || milliseconds > 420) return false;
        double distance = Math.Sqrt((double)dx * dx + (double)dy * dy);
        return distance >= 24 && distance * 1000 / Math.Max(40, milliseconds) >= 690;
    }

    private void ThrowFromGrip(IntPtr owner, ScreenRect current, ScreenRect area, long now)
    {
        WallEdge direction = peek.Edge;
        thrownFromWindow = owner;
        thrownUntil = now + 5500;
        LeavePeek(owner, current, now);
        if (!peekLeaving) return;
        int dx = direction == WallEdge.Right ? -64 : direction == WallEdge.Left ? 64 : 0;
        int dy = direction == WallEdge.Below ? -52 : direction == WallEdge.Above ? 52 : 0;
        peek.OutX = Clamp(current.Left + dx, area.Left, Math.Max(area.Left, area.Right - peekWidth));
        peek.OutY = Clamp(current.Top + dy, area.Top, Math.Max(area.Top, area.Bottom - peekHeight));
    }

    private void StartPeekApproach(IntPtr owner, ScreenRect cover, ScreenRect from, PeekPlacement target, long now,
        bool followSelection = false)
    {
        peek = target;
        peekOwner = owner;
        lastGripCover = cover;
        lastGripSample = lastGripMovement = now;
        peekWidth = from.Right - from.Left;
        peekHeight = from.Bottom - from.Top;
        hasPeek = true;
        peekPopped = peekGliding = peekReturning = peekFollowUp = false;
        peekReveal = 0;
        peekPatUntil = 0;
        holdPeekAfterPat = false;
        peekApproachFrom = new ScreenPoint { X = from.Left, Y = from.Top };
        peekTravelDuration = PeekApproachDuration(peek.X - from.Left, peek.Y - from.Top);
        peekApproachStarted = now;
        peekReachedEdge = false;
        peekApproaching = true;
        peekFollowingSelectedWindow = followSelection;
        PositionPet(peekOwner, from.Left, from.Top);
    }

    private static int PeekApproachDuration(int dx, int dy)
    {
        double distance = Math.Sqrt((double)dx * dx + (double)dy * dy);
        return distance < 2 ? 0 : Clamp(180 + (int)(distance * 4.6), 260, 4700);
    }

    private static double EasePeek(double time)
    {
        double progress = Math.Max(0, Math.Min(1, time));
        return progress * progress * (3 - 2 * progress);
    }

    private void AdvancePeekApproach(long now)
    {
        long elapsed = now - peekApproachStarted;
        if (!peekReachedEdge)
        {
            double movement = peekTravelDuration == 0 ? 1 : EasePeek(elapsed / (double)peekTravelDuration);
            int x = peekApproachFrom.X + (int)Math.Round((peek.X - peekApproachFrom.X) * movement);
            int y = peekApproachFrom.Y + (int)Math.Round((peek.Y - peekApproachFrom.Y) * movement);
            PositionPet(peekOwner, x, y);
            peekReachedEdge = elapsed >= peekTravelDuration;
        }
        if (elapsed < peekTravelDuration + PeekEmergenceDuration) return;
        peekApproaching = false;
        peekIdleStarted = now;
        nextPeekPlay = Math.Max(nextPeekPlay, now + random.Next(35000, 55001));
    }

    private void LeavePeek(IntPtr foreground, ScreenRect position, long now)
    {
        SuspendAutonomy();
        if (foreground == IntPtr.Zero)
        {
            // The desktop is active. Raise within the ordinary band at the same coordinates.
            SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0, 0x213);
        }
        else PositionPet(foreground, position.Left, position.Top);

        if (peekReveal >= 1) { ClearPeek(); return; }
        peek.X = peek.OutX = position.Left;
        peek.Y = peek.OutY = position.Top;
        peekOwner = IntPtr.Zero;
        peekLeaving = true;
        BeginPeekPlay(now, false);
        Play(Jump);
    }

    private void BeginPeekPlay(long now, bool automatic)
    {
        peekPopped = true;
        peekReturning = false;
        peekFollowUp = automatic;
        peekReturnAt = now + (automatic ? 3100 : 2300);
        StartPeekMotion(now);
        if (automatic) Play(Jump);
    }

    private void StartPeekMotion(long now)
    {
        peekStartReveal = peekReveal;
        peekPopStarted = now;
        peekGliding = true;
    }

    private void AdvancePeekPop(long now)
    {
        double progress = Math.Max(0, Math.Min(1, (now - peekPopStarted - PeekMotionDelay) / (double)PeekMotionDuration));
        double eased = progress * progress * (3 - 2 * progress);
        double destination = peekReturning ? 0 : 1;
        peekReveal = peekStartReveal + (destination - peekStartReveal) * eased;
        int x = peek.X + (int)Math.Round((peek.OutX - peek.X) * peekReveal);
        int y = peek.Y + (int)Math.Round((peek.OutY - peek.Y) * peekReveal);
        PositionPet(peekOwner, x, y);
        peekGliding = progress < 1;
        if (!peekGliding && peekLeaving) { ClearPeek(); return; }
        if (peekGliding || !peekReturning) return;
        peekReturning = false;
        peekPopped = false;
        peekIdleStarted = now;
        Play(Idle);
    }

    private bool TryReadForeground(IntPtr owner, out ScreenRect bounds)
    {
        bounds = new ScreenRect();
        if (owner == IntPtr.Zero || owner == handle || owner == GetShellWindow() || IsIconic(owner)) return false;
        var type = new StringBuilder(64);
        GetClassName(owner, type, type.Capacity);
        string windowType = type.ToString();
        if (windowType == "WorkerW" || windowType == "Progman" || windowType == "Shell_TrayWnd" || windowType == "Shell_SecondaryTrayWnd") return false;
        ScreenRect candidate;
        if (DwmGetWindowAttribute(owner, 9, out candidate, Marshal.SizeOf(typeof(ScreenRect))) != 0
            && !GetWindowRect(owner, out candidate)) return false;
        bounds = candidate;
        return true;
    }

    private static bool CoversMonitor(ScreenRect window, ScreenRect screen)
    {
        return window.Left <= screen.Left + 3 && window.Top <= screen.Top + 3
               && window.Right >= screen.Right - 3 && window.Bottom >= screen.Bottom - 3;
    }

    private static int OverlapArea(ScreenRect pet, ScreenRect window)
    {
        int width = Math.Max(0, Math.Min(pet.Right, window.Right) - Math.Max(pet.Left, window.Left));
        int height = Math.Max(0, Math.Min(pet.Bottom, window.Bottom) - Math.Max(pet.Top, window.Top));
        return width * height;
    }

    private ScreenRect VisiblePetBounds(ScreenRect window)
    {
        var sprite = picture.Source as BitmapSource;
        if (sprite == null) return window;
        Int32Rect art;
        if (!spriteBounds.TryGetValue(sprite, out art))
        {
            art = MeasureSpriteArt(sprite);
            spriteBounds.Add(sprite, art);
        }
        int width = window.Right - window.Left, height = window.Bottom - window.Top;
        return new ScreenRect {
            Left = window.Left + art.X * width / CellWidth,
            Top = window.Top + art.Y * height / CellHeight,
            Right = window.Left + (int)Math.Ceiling((art.X + art.Width) * width / (double)CellWidth),
            Bottom = window.Top + (int)Math.Ceiling((art.Y + art.Height) * height / (double)CellHeight)
        };
    }

    private bool IsWindowAbovePet(IntPtr owner)
    {
        for (IntPtr above = GetPreviousWindow(handle, 3); above != IntPtr.Zero; above = GetPreviousWindow(above, 3))
            if (above == owner) return true;
        return false;
    }

    private static bool TryFindPeek(ScreenRect home, ScreenRect cover, ScreenRect area, WallEdge? preferred, out PeekPlacement best)
    {
        best = new PeekPlacement();
        int score = int.MaxValue;
        int width = home.Right - home.Left;
        int height = home.Bottom - home.Top;
        if (width <= 0 || height <= 0 || width > area.Right - area.Left || height > area.Bottom - area.Top) return false;

        int minimumY = Math.Max(area.Top, cover.Top - height / 3);
        int maximumY = Math.Min(area.Bottom - height, cover.Bottom - height * 2 / 3);
        if (minimumY <= maximumY)
        {
            int y = Clamp(home.Top, minimumY, maximumY);
            int leftGap = cover.Left - area.Left;
            if (leftGap >= width / 2 && cover.Left <= area.Right)
            {
                int visible = Math.Min(leftGap, width * 3 / 5);
                ConsiderPeek(home, area, new PeekPlacement(cover.Left - visible, y, cover.Left - width, y,
                    WallEdge.Right, visible / (double)width), preferred, ref best, ref score);
            }
            int rightGap = area.Right - cover.Right;
            if (rightGap >= width / 2 && cover.Right >= area.Left)
            {
                int visible = Math.Min(rightGap, width * 3 / 5);
                ConsiderPeek(home, area, new PeekPlacement(cover.Right - width + visible, y, cover.Right, y,
                    WallEdge.Left, 1 - visible / (double)width), preferred, ref best, ref score);
            }
        }

        int minimumX = Math.Max(area.Left, cover.Left - width / 3);
        int maximumX = Math.Min(area.Right - width, cover.Right - width * 2 / 3);
        if (minimumX <= maximumX)
        {
            int x = Clamp(home.Left, minimumX, maximumX);
            int topGap = cover.Top - area.Top;
            if (topGap >= height * 2 / 5 && cover.Top <= area.Bottom)
            {
                int visible = Math.Min(topGap, height / 2);
                ConsiderPeek(home, area, new PeekPlacement(x, cover.Top - visible, x, cover.Top - height,
                    WallEdge.Below, visible / (double)height), preferred, ref best, ref score);
            }
            if (area.Bottom - cover.Bottom >= height && cover.Bottom >= area.Top)
            {
                int overlap = height / 5;
                ConsiderPeek(home, area, new PeekPlacement(x, cover.Bottom - overlap, x, cover.Bottom,
                    WallEdge.Above, overlap / (double)height), preferred, ref best, ref score);
            }
        }
        return score != int.MaxValue;
    }

    private static void ConsiderPeek(ScreenRect home, ScreenRect area, PeekPlacement candidate, WallEdge? preferred, ref PeekPlacement best, ref int score)
    {
        int width = home.Right - home.Left;
        int height = home.Bottom - home.Top;
        if (candidate.X < area.Left || candidate.X + width > area.Right || candidate.Y < area.Top || candidate.Y + height > area.Bottom) return;
        candidate.CanPop = candidate.OutX >= area.Left && candidate.OutX + width <= area.Right
                           && candidate.OutY >= area.Top && candidate.OutY + height <= area.Bottom;
        int distance = Math.Abs(home.Left - candidate.X) + Math.Abs(home.Top - candidate.Y) + (candidate.CanPop ? 0 : 24);
        bool preferredEdge = candidate.Edge == preferred;
        bool currentPreferred = score != int.MaxValue && best.Edge == preferred;
        if (currentPreferred && !preferredEdge || preferredEdge == currentPreferred && distance >= score) return;
        score = distance;
        best = candidate;
    }

    private static int Clamp(int value, int low, int high) { return Math.Max(low, Math.Min(high, value)); }

    private void PositionPet(IntPtr behind, int x, int y)
    {
        // Inserting after a topmost window can promote the pet into the topmost group.
        bool changeOrder = behind != IntPtr.Zero && (GetWindowLong(behind, -20) & 0x8) == 0;
        SetWindowPos(handle, changeOrder ? behind : IntPtr.Zero, x, y, 0, 0, changeOrder ? 0x211u : 0x215u);
    }

    private void ClearPeek()
    {
        draggedCoverWindow = IntPtr.Zero;
        dropPeekOwner = IntPtr.Zero;
        peekPatUntil = 0;
        holdPeekAfterPat = false;
        hasPeek = false;
        peekPopped = false;
        peekGliding = false;
        peekReturning = peekFollowUp = false;
        peekLeaving = false;
        peekApproaching = peekReachedEdge = peekFollowingSelectedWindow = false;
        peekReveal = 0;
        peekOwner = IntPtr.Zero;
        lastGripSample = 0;
    }

    private void UpdatePeekVisual(long now)
    {
        if (!hasPeek || peekReveal >= 1)
        {
            picture.Opacity = 1;
            wallPicture.Opacity = 0;
            wallPicture.IsHitTestVisible = false;
            wallLayer.Clip = null;
            return;
        }
        long travelElapsed = now - peekApproachStarted;
        if (peekApproaching && !peekReachedEdge)
        {
            double remaining = 1 - travelElapsed / (double)Math.Max(1, peekTravelDuration);
            picture.Opacity = EasePeek(remaining * 3.5);
            wallPicture.Opacity = 0;
            wallPicture.IsHitTestVisible = false;
            wallLayer.Clip = null;
            int direction = peek.X < peekApproachFrom.X ? MoveLeft : MoveRight;
            picture.Source = sprites[direction, Math.Max(0, travelElapsed / 120) % Timings[direction].Length];
            return;
        }
        BitmapSource sprite = PeekIdleSprite(now);
        if (wallPicture.Source != sprite) wallPicture.Source = sprite;
        double blend = Math.Max(0, Math.Min(1, (peekReveal - 0.13) / 0.63));
        double emergence = peekApproaching ? EasePeek((travelElapsed - peekTravelDuration) / (double)PeekEmergenceDuration) : 1;
        picture.Opacity = blend;
        wallPicture.Opacity = (1 - blend) * emergence;
        wallPicture.IsHitTestVisible = wallPicture.Opacity > 0.15 && !peekPopped && !peekLeaving;

        bool verticalWall = peek.Edge == WallEdge.Left || peek.Edge == WallEdge.Right;
        double anchor = PeekArtworkAnchor(peek.Edge);
        double width = picture.ActualWidth;
        double height = picture.ActualHeight;
        ClipPeekToExposedEdge(width, height);
        wallLean.CenterX = width * (verticalWall ? anchor : 0.5);
        wallLean.CenterY = height * (verticalWall ? WallGripHeight : anchor);
        wallLean.Angle = peekPopped || peekApproaching ? 0 : 0.65 * Math.Sin((now - peekIdleStarted) / 620.0) + MountedGlance(now);
        double revealX = (peek.OutX - peek.X) * peekReveal * width / peekWidth;
        double revealY = (peek.OutY - peek.Y) * peekReveal * height / peekHeight;
        wallOffset.X = (verticalWall ? (peek.Contact - anchor) * width : 0) - revealX;
        wallOffset.Y = (verticalWall ? 0 : (peek.Contact - anchor) * height) - revealY;
        double hidden = 1 - emergence;
        if (verticalWall) wallOffset.X += (peek.Edge == WallEdge.Right ? 1 : -1) * width * 0.30 * hidden;
        else wallOffset.Y += (peek.Edge == WallEdge.Above ? -(1 - anchor) : 0.28) * height * hidden;
        if (!peekPopped && !peekLeaving && now < peekPatUntil)
            ApplyPeekPatMotion(now, verticalWall, width, height);
    }

    private void ClipPeekToExposedEdge(double width, double height)
    {
        if (peekReveal != 0 || peekLeaving)
        {
            wallLayer.Clip = null;
            return;
        }
        double contact = Math.Max(0, Math.Min(1, peek.Contact));
        Rect visible;
        switch (peek.Edge)
        {
            case WallEdge.Right: visible = new Rect(0, 0, contact * width, height); break;
            case WallEdge.Left: visible = new Rect(contact * width, 0, (1 - contact) * width, height); break;
            case WallEdge.Below: visible = new Rect(0, 0, width, contact * height); break;
            default: visible = new Rect(0, contact * height, width, (1 - contact) * height); break;
        }
        if (wallClip.Rect != visible) wallClip.Rect = visible;
        if (wallLayer.Clip != wallClip) wallLayer.Clip = wallClip;
    }

    private bool TryPatPeek(long now)
    {
        if (!hasPeek || (peekReveal >= 1 && !peekReturning)) return false;
        // Clicks during the transition never change the direction of the peek.
        if (peekLeaving || (peekPopped && !peekReturning) || (peekApproaching && !peekReachedEdge)) return true;
        ResetClickSequence();
        clickSpeechAt = 0;
        peekPatReaction = PickDifferent(PeekPatReactionCount, peekPatReaction);
        peekPatStarted = now;
        peekPatUntil = now + PeekPatDuration;
        holdPeekAfterPat = true;
        peekPatForeground = GetForegroundWindow();
        nextPeekPlay = Math.Max(nextPeekPlay, now + random.Next(35000, 55001));
        socialEmotion.Set(peekPatReaction == 1 ? "shy" : "happy", DateTime.UtcNow);
        return true;
    }

    private void ApplyPeekPatMotion(long now, bool verticalWall, double width, double height)
    {
        double phase = (now - peekPatStarted) / (double)PeekPatDuration;
        double pulse = Math.Sin(Math.PI * phase);
        double direction = peek.Edge == WallEdge.Right || peek.Edge == WallEdge.Below ? 1 : -1;
        if (peekPatReaction == 0)
        {
            wallLean.Angle += 8 * pulse * Math.Sin(2 * Math.PI * phase) * direction;
            return;
        }
        double inward = 0.085 * pulse * direction;
        if (verticalWall) wallOffset.X += width * inward;
        else wallOffset.Y += height * inward;
    }

    private static double PeekArtworkAnchor(WallEdge edge)
    {
        switch (edge)
        {
            case WallEdge.Right: return WallRightAnchor;
            case WallEdge.Left: return WallLeftAnchor;
            case WallEdge.Below: return WallBelowAnchor;
            default: return WallAboveAnchor;
        }
    }

    private bool ReactToHover()
    {
        ScreenPoint cursor;
        if (!picture.IsMouseOver || !GetCursorPos(out cursor))
        {
            hoverDeadline = 0;
            hoverReacted = false;
            return false;
        }
        long now = clock.ElapsedMilliseconds;
        if (hoverDeadline == 0 || Math.Abs(cursor.X - hoverPoint.X) > 10 || Math.Abs(cursor.Y - hoverPoint.Y) > 10)
        {
            hoverPoint = cursor;
            hoverDeadline = now + HoverDelay;
            hoverReacted = false;
        }
        if (hoverReacted || now < hoverDeadline) return false;
        PlayReaction(Inspect);
        return true;
    }

    private ScreenPoint gazeAnchor;
    private long gazeStarted;
    private bool gazeAnchored;

    private bool CanHoldGaze(ScreenPoint cursor, long now)
    {
        const int movementTolerance = 4;
        if (!gazeAnchored || Math.Abs(cursor.X - gazeAnchor.X) > movementTolerance ||
            Math.Abs(cursor.Y - gazeAnchor.Y) > movementTolerance)
        {
            gazeAnchor = cursor;
            gazeStarted = now;
            gazeAnchored = true;
        }
        return now - gazeStarted < 2000;
    }

    private bool ShowGaze(long now)
    {
        ScreenPoint cursor;
        if (!picture.IsLoaded || !GetCursorPos(out cursor)) return false;
        Point local = picture.PointFromScreen(new Point(cursor.X, cursor.Y));
        double x = local.X - picture.ActualWidth / 2;
        double y = local.Y - picture.ActualHeight * 0.38;
        double distance = x * x + y * y;
        if (distance < 25 * 25 || distance > 235 * 235 || !CanHoldGaze(cursor, now)) return false;
        double angle = Math.Atan2(x, -y) * 180 / Math.PI;
        int direction = ((int)Math.Floor((angle + 360 + 11.25) / 22.5)) % 16;
        BitmapSource current = sprites[9 + direction / 8, direction % 8];
        if (picture.Source != current) picture.Source = current;
        return true;
    }

    private void BeginPress(object sender, MouseButtonEventArgs e)
    {
        if (!lifeSleeping) InterruptLifestyle();
        SuspendAutonomy();
        ScreenRect bounds;
        if (picture.ContextMenu.IsOpen || !GetCursorPos(out pressPoint) || !GetWindowRect(handle, out bounds)) return;
        windowAtPress = new ScreenPoint { X = bounds.Left, Y = bounds.Top };
        lastDragPoint = pressPoint;
        pressedWhilePeeking = hasPeek && !peekLeaving && peekReveal < 1;
        pressStarted = clock.ElapsedMilliseconds;
        pressed = picture.CaptureMouse();
        dragging = false;
        e.Handled = pressed;
    }

    private void ContinuePress(object sender, MouseEventArgs e)
    {
        ScreenPoint cursor;
        if (!pressed || e.LeftButton != MouseButtonState.Pressed || !GetCursorPos(out cursor)) return;
        MovePressedPet(cursor);
    }

    private void MovePressedPet(ScreenPoint cursor)
    {
        int dx = cursor.X - pressPoint.X;
        int dy = cursor.Y - pressPoint.Y;
        if (!dragging)
        {
            if (pressedWhilePeeking && clock.ElapsedMilliseconds - pressStarted < PeekDragHold) return;
            double dragDistance = pressedWhilePeeking
                ? PeekDragDistance * peekWidth / Math.Max(1, picture.ActualWidth) : 5;
            if (Math.Abs(dx) < dragDistance && Math.Abs(dy) < dragDistance) return;
            if (lifeSleeping) ResetSleepClick(clock.ElapsedMilliseconds);
            ResetClickSequence();
            LeaveTaskbar(false);
            seatedWindow = IntPtr.Zero;
            ClearPeek();
        }
        dragging = true;
        int delta = cursor.X - lastDragPoint.X;
        if (!lifeSleeping)
        {
            if (state != MoveRight && state != MoveLeft) Play(dx < 0 ? MoveLeft : MoveRight);
            if (Math.Abs(delta) >= 2)
            {
                int direction = delta < 0 ? MoveLeft : MoveRight;
                if (state != direction) Play(direction);
            }
        }
        lastDragPoint = cursor;
        SetWindowPos(handle, IntPtr.Zero, windowAtPress.X + dx, windowAtPress.Y + dy, 0, 0, 0x15);
    }

    private void EndPress(object sender, MouseButtonEventArgs e)
    {
        if (!pressed) return;
        bool wasDrag = dragging;
        bool wasPeekPress = pressedWhilePeeking;
        pressed = dragging = false;
        picture.ReleaseMouseCapture();
        e.Handled = true;
        FinishPetPress(wasDrag, wasPeekPress, clock.ElapsedMilliseconds);
    }

    private void FinishPetPress(bool wasDrag, bool wasPeekPress, long now)
    {
        if (wasDrag)
        {
            repositionAfter = now + 2000;
            if (lifeSleeping) { ResetSleepClick(now); return; }
            ScreenPoint drop;
            Play(Idle);
            if (GetCursorPos(out drop)) FinishPetDrop(drop, now);
            return;
        }
        if (lifeSleeping) HandleSleepClick(now);
        else if (wasPeekPress) TryPatPeek(now);
        else if (!TryPatPeek(now)) ReactToLeftClick(now);
    }

    private void CancelPress()
    {
        if (!pressed) return;
        pressed = dragging = false;
        if (lifeSleeping) { ResetSleepClick(clock.ElapsedMilliseconds); return; }
        ResetClickSequence();
        Play(Idle);
    }

    private IntPtr KeepDesktopFocus(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        HandleReminderPower(message, wParam);
        if (message != 0x21) return IntPtr.Zero; // WM_MOUSEACTIVATE
        handled = true;
        return new IntPtr(3); // MA_NOACTIVATE, still deliver the click.
    }

    [StructLayout(LayoutKind.Sequential)] private struct ScreenPoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct ScreenRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public uint Size, Tick; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public uint Size; public ScreenRect Bounds, WorkArea; public uint Flags; }
    private struct PeekPlacement
    {
        public int X, Y, OutX, OutY;
        public WallEdge Edge;
        public double Contact;
        public bool CanPop;
        public PeekPlacement(int x, int y, int outX, int outY, WallEdge edge, double contact)
        {
            X = x;
            Y = y;
            OutX = outX;
            OutY = outY;
            Edge = edge;
            Contact = contact;
            CanPop = false;
        }
    }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out ScreenPoint point);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out ScreenRect bounds);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput input);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref ScreenRect bounds, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out ScreenRect bounds, int size);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
