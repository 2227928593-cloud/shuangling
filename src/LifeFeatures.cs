using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

internal sealed partial class ShuanglingDesktop
{
    private const int DaySleep = 300000;
    private const int NightSleep = 120000;
    private readonly string lifeOffFile = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "desktop-pet.life-off");
    private readonly MenuItem moodMenu = new MenuItem { IsEnabled = false };
    private readonly ScaleTransform breathing = new ScaleTransform(1, 1, 72, 139);
    private readonly RotateTransform seatedTurn = new RotateTransform();
    private BitmapSource[] lifeSprites;
    private bool lifeEnabled, lifeSleeping, lifestyleWalking, taskbarSitting, desktopActive;
    private bool manualSleep;
    private long sleepClickAt = -1, sleepInteractionUntil;
    private long wakeGreetingAt, pendingGlanceAt, pendingGlanceUntil;
    private int pendingGlanceDirection;
    private MenuItem activityModeItem, sleepModeItem, wakeModeItem;
    private Forms.ToolStripMenuItem trayActivityMode, traySleepMode, trayWakeMode;
    private long nextLifeCheck, nextLifeAction, nextLifeGlance, lifeGlanceAt, lifeGlanceUntil, lifeHappyUntil, lifePoseUntil, taskbarUntil;
    private int lifePose = -1, lifeGlanceDirection, lifeRound;
    private uint lastLifeApp;
    private DateTime lastMorning, lastNight;
    private static readonly uint PetProcessId = GetCurrentProcessId();

    private bool LifeCanWalk { get { return lifeEnabled && autonomyEnabled && desktopActive && !CompanionQuiet && !lifeSleeping; } }

    private void AddLifeMenu(ContextMenu menu)
    {
        lifeSprites = ReadArtStrip("life.png", 4);
        seatedArtBounds = MeasureSpriteArt(seatedSprite);
        lifeEnabled = !File.Exists(lifeOffFile);
        var options = new MenuItem { Header = "情绪与作息" };
        var enabled = new MenuItem { Header = "生活作息", IsCheckable = true, IsChecked = lifeEnabled };
        enabled.Click += delegate {
            lifeEnabled = enabled.IsChecked;
            if (!lifeEnabled) { InterruptLifestyle(); LeaveTaskbar(true); }
            SaveToggle(lifeOffFile, !lifeEnabled);
        };
        options.Items.Add(enabled);
        options.Items.Add(moodMenu);
        AddCompanionItem(options, "坐到任务栏", delegate { SitOnTaskbar(true); });
        AddCompanionItem(options, "离开任务栏", delegate { if (taskbarSitting) { LeaveTaskbar(true); Play(Jump); } });
        menu.Items.Add(options);
        UpdateMood(0);
    }

    private static bool NightTime(DateTime local)
    {
        return local.Hour >= 23 || local.Hour < 7;
    }

    private void AddStateMenu(ContextMenu menu)
    {
        var group = new MenuItem { Header = "状态切换" };
        activityModeItem = new MenuItem { Header = "自由活动", IsCheckable = true };
        sleepModeItem = new MenuItem { Header = "睡觉", IsCheckable = true };
        wakeModeItem = new MenuItem { Header = "叫醒" };
        activityModeItem.Click += delegate { ResumeLife(); };
        sleepModeItem.Click += delegate { SleepManually(); };
        wakeModeItem.Click += delegate { WakeManually(); };
        group.Items.Add(activityModeItem); group.Items.Add(sleepModeItem); group.Items.Add(wakeModeItem);
        menu.Items.Add(group);
        RefreshStateMenu();
    }

    private void AddTrayStateMenu(Forms.ContextMenuStrip menu)
    {
        var group = new Forms.ToolStripMenuItem("状态切换");
        trayActivityMode = new Forms.ToolStripMenuItem("自由活动", null, delegate { ResumeLife(); });
        traySleepMode = new Forms.ToolStripMenuItem("睡觉", null, delegate { SleepManually(); });
        trayWakeMode = new Forms.ToolStripMenuItem("叫醒", null, delegate { WakeManually(); });
        group.DropDownItems.AddRange(new Forms.ToolStripItem[] { trayActivityMode, traySleepMode, trayWakeMode });
        menu.Items.Add(group);
        RefreshStateMenu();
    }

    private void RefreshStateMenu()
    {
        if (activityModeItem != null) { activityModeItem.IsChecked = !lifeSleeping; sleepModeItem.IsChecked = lifeSleeping; wakeModeItem.IsEnabled = lifeSleeping; }
        if (trayActivityMode != null) { trayActivityMode.Checked = !lifeSleeping; traySleepMode.Checked = lifeSleeping; trayWakeMode.Enabled = lifeSleeping; }
    }

    private void SleepManually()
    {
        manualSleep = true;
        loginGreetingAt = 0;
        GoToSleep();
    }

    private void WakeManually()
    {
        if (!lifeSleeping) { RefreshStateMenu(); return; }
        long now = clock.ElapsedMilliseconds;
        WakeLifecycle(now, false);
        if (DateTime.Now.Hour >= 7 && DateTime.Now.Hour < 10) lastMorning = DateTime.Today;
        VaryWakePose(now);
    }

    private void ResumeLife()
    {
        if (lifeSleeping) WakeManually();
        else { nextLifeAction = clock.ElapsedMilliseconds + 1500; RefreshStateMenu(); }
    }

    private static bool IdleMeansSleep(DateTime local, uint inactive)
    {
        return inactive >= (NightTime(local) ? NightSleep : DaySleep);
    }

    private static bool ReadInactivity(out uint inactive)
    {
        var data = new LastInput { Size = (uint)Marshal.SizeOf(typeof(LastInput)) };
        bool available = GetLastInputInfo(ref data);
        inactive = available ? unchecked((uint)Environment.TickCount - data.Tick) : 0;
        return available;
    }

    private void UpdateLife(long now)
    {
        if (now < nextLifeCheck) return;
        nextLifeCheck = now + 550;
        UpdateMood(now);
        if (wakeGreetingAt != 0 && now >= wakeGreetingAt)
        {
            wakeGreetingAt = 0;
            if (!lifeSleeping && !CompanionQuiet && state == Idle) GreetAfterSleep(now);
        }
        if (!lifeEnabled || handle == IntPtr.Zero || !autonomyEnabled) return;
        uint inactive;
        if (!ReadInactivity(out inactive)) return;
        DateTime local = DateTime.Now;
        if (lifeSleeping)
        {
            if (pressed || dragging || picture.IsMouseOver) sleepInteractionUntil = now + 1600;
            else if (!manualSleep && inactive < 1800 && now >= sleepInteractionUntil) WakeLifecycle(now, true);
            return;
        }
        if (pressed || picture.ContextMenu.IsOpen || picture.IsMouseOver) return;
        if (IdleMeansSleep(local, inactive))
        {
            GoToSleep();
            return;
        }
        if (state != Idle || hasPeek || CompanionQuiet || now < lifePoseUntil) return;
        if (local.Hour >= 7 && local.Hour < 10 && lastMorning != local.Date)
        {
            lastMorning = local.Date;
            StartLifePose(0, now, 1550);
            nextLifeAction = now + 11000;
            return;
        }
        DateTime night = local.Hour >= 23 ? local.Date : local.Date.AddDays(-1);
        if (NightTime(local) && lastNight != night)
        {
            lastNight = night;
            StartLifePose(1, now, 1700);
            nextLifeAction = now + 9500;
            return;
        }
        if (taskbarSitting)
        {
            if (now >= taskbarUntil) { LeaveTaskbar(true); StartLifePose(0, now, 1200); }
            return;
        }
        if (!desktopActive || now < nextLifeAction || now < lifeGlanceUntil || Topmost && freeRoamEnabled) return;
        nextLifeAction = now + random.Next(18000, 30001);
        switch (lifeRound++ % 4)
        {
            case 0:
                if (!NightTime(local) && StartRoam(now)) lifestyleWalking = true;
                else StartLifePose(1, now, 1450);
                break;
            case 1:
                SitOnTaskbar(false);
                break;
            case 2:
                StartLifePose(NightTime(local) ? 1 : 0, now, 1450);
                break;
            default:
                StartLifePose(2, now, 3200);
                break;
        }
    }

    private void GoToSleep()
    {
        SuspendAutonomy();
        ClearPeek();
        seatedWindow = IntPtr.Zero;
        LeaveTaskbar(true);
        lifeSleeping = true;
        sleepClickAt = -1;
        sleepInteractionUntil = 0;
        lifePoseUntil = lifeGlanceUntil = pendingGlanceUntil = wakeGreetingAt = 0;
        RefreshStateMenu();
        UpdateMood(clock.ElapsedMilliseconds);
        Play(Idle);
    }

    private void WakeLifecycle(long now, bool greet)
    {
        lifeSleeping = false;
        manualSleep = false;
        sleepClickAt = -1;
        RefreshStateMenu();
        if (picture.RenderTransform == breathing) picture.RenderTransform = Transform.Identity;
        lifePoseUntil = 0;
        nextLifeAction = now + 10000;
        Play(Idle);
        if (!greet || CompanionQuiet) return;
        if (VaryWakePose(now)) wakeGreetingAt = lifePoseUntil;
        else GreetAfterSleep(now);
    }

    private void HandleSleepClick(long now)
    {
        bool twice = sleepClickAt >= 0 && now - sleepClickAt <= ClickGap;
        sleepClickAt = twice ? -1 : now;
        sleepInteractionUntil = now + 1600;
        if (twice) WakeManually();
    }

    private void ResetSleepClick(long now)
    {
        sleepClickAt = -1;
        sleepInteractionUntil = now + 1600;
    }

    private static int PickWakePose(Random rng) { return rng.Next(3) - 1; }

    private bool VaryWakePose(long now)
    {
        int pose = PickWakePose(random);
        if (pose < 0) return false;
        StartLifePose(pose, now, pose == 0 ? 1450 : 1650);
        return true;
    }

    private void GreetAfterSleep(long now)
    {
        lifeHappyUntil = now + 6500;
        activity = ReadActivity();
        nextActivityCheck = now + ActivityPoll;
        greetingPending = false;
        ShowActivityStatus();
        Play(Wave);
        SpeakDialogue("你回来啦，刚才我小睡了一会儿。", true);
    }

    private void InterruptLifestyle()
    {
        if (lifeSleeping) WakeLifecycle(clock.ElapsedMilliseconds, false);
        lifePoseUntil = wakeGreetingAt = 0;
        nextLifeAction = clock.ElapsedMilliseconds + 11000;
    }

    private void StartLifePose(int pose, long now, int duration)
    {
        lifePose = pose;
        lifePoseUntil = now + duration;
    }

    private void UpdateMood(long now)
    {
        string socialMood = socialEmotion.Label(DateTime.UtcNow);
        string mood = lifeSleeping ? "熟睡" : CompanionQuiet || state == Work ? "专注安静" :
            socialMood != null ? socialMood :
            now < lifeHappyUntil || state == Wave || state == Jump ? "开心" :
            state == Sulk ? "闹别扭" :
            now < lifeGlanceUntil || state == Inspect ? "好奇" :
            NightTime(DateTime.Now) || now < lifePoseUntil && lifePose == 2 ? "犯困" : "平静";
        string label = "当前情绪 · " + mood;
        if (!Equals(moodMenu.Header, label)) moodMenu.Header = label;
    }

    private void ObserveLifeForeground(IntPtr owner, bool valid, ScreenRect bounds, long now)
    {
        desktopActive = owner == IntPtr.Zero || owner == GetShellWindow();
        if (!valid && !desktopActive && owner != IntPtr.Zero)
        {
            var name = new System.Text.StringBuilder(32);
            GetClassName(owner, name, name.Capacity);
            desktopActive = name.ToString() == "WorkerW" || name.ToString() == "Progman";
        }
        if (!valid) { if (desktopActive) lastLifeApp = 0; return; }
        uint pid;
        GetWindowThreadProcessId(owner, out pid);
        ObserveLifeApp(pid, bounds, now);
    }

    private void ObserveLifeApp(uint pid, ScreenRect bounds, long now)
    {
        if (pid == 0 || pid == PetProcessId || pid == lastLifeApp) return;
        lastLifeApp = pid;
        if (!lifeEnabled || !autonomyEnabled || lifeSleeping) return;
        ScreenRect pet;
        if (!GetWindowRect(handle, out pet)) return;
        int dx = (bounds.Left + bounds.Right - pet.Left - pet.Right) / 2;
        int dy = (bounds.Top + bounds.Bottom - pet.Top - pet.Bottom) / 2;
        if (Math.Abs(dx) + Math.Abs(dy) < 20) dy = -80;
        double angle = Math.Atan2(dx, -dy) * 180 / Math.PI;
        pendingGlanceDirection = ((int)Math.Floor((angle + 360 + 11.25) / 22.5)) % 16;
        pendingGlanceAt = Math.Max(now + 260, nextLifeGlance);
        pendingGlanceUntil = now + 6500;
    }

    private bool LifeGlanceActive(long now)
    {
        if (!lifeEnabled || !autonomyEnabled || lifeSleeping || pressed || dragging || picture.ContextMenu.IsOpen) return false;
        if (now < lifeGlanceUntil) return true;
        if (now < pendingGlanceAt || now >= pendingGlanceUntil) return false;
        lifeGlanceDirection = pendingGlanceDirection;
        pendingGlanceUntil = 0;
        lifeGlanceAt = now;
        lifeGlanceUntil = now + 1820;
        nextLifeGlance = now + 3000;
        return true;
    }

    private double MountedGlance(long now)
    {
        if (!LifeGlanceActive(now)) return 0;
        double progress = (now - lifeGlanceAt) / (double)(lifeGlanceUntil - lifeGlanceAt);
        return Math.Sin(Math.PI * progress) * (lifeGlanceDirection < 8 ? 5 : -5);
    }

    private bool SitOnTaskbar(bool manual)
    {
        ScreenRect pet;
        if (!GetWindowRect(handle, out pet)) return false;
        IntPtr monitorHandle = MonitorFromWindow(handle, 2);
        var monitor = new MonitorInfo { Size = (uint)Marshal.SizeOf(typeof(MonitorInfo)) };
        if (!GetMonitorInfo(monitorHandle, ref monitor)) return false;
        ScreenRect taskbarBounds;
        FindTaskbar(monitorHandle, out taskbarBounds);
        ScreenPoint position;
        if (!TryTaskbarSeat(pet, monitor, taskbarBounds, out position)) return false;
        SuspendAutonomy();
        InterruptLifestyle();
        ClearPeek();
        seatedWindow = IntPtr.Zero;
        PositionPet(IntPtr.Zero, position.X, position.Y);
        taskbarSitting = true;
        ApplyTopmost();
        taskbarUntil = manual ? long.MaxValue : clock.ElapsedMilliseconds + random.Next(22000, 41001);
        Play(Idle);
        return true;
    }

    private bool DrawLifePose(long now)
    {
        BitmapSource pose = null;
        if (lifeSleeping && lifeSprites.Length == 4)
        {
            pose = lifeSprites[3];
            breathing.ScaleY = 1 + 0.028 * Math.Sin(now / 510.0);
            if (picture.RenderTransform != breathing) picture.RenderTransform = breathing;
        }
        else
        {
            if (picture.RenderTransform == breathing || picture.RenderTransform == seatedTurn) picture.RenderTransform = Transform.Identity;
            if (dragging || pressed || hasPeek || picture.ContextMenu.IsOpen || state != Idle) return false;
            if (now < lifePoseUntil && lifeSprites.Length == 4 && lifePose >= 0)
            {
                pose = lifeSprites[lifePose];
                double swing = Math.Sin(now / 390.0);
                breathing.ScaleY = lifePose == 0 ? 1 + 0.04 * swing : 1 + 0.018 * swing;
                picture.RenderTransform = breathing;
            }
            else if (taskbarSitting || seatedWindow != IntPtr.Zero)
            {
                pose = seatedSprite;
                double angle = MountedGlance(now);
                if (angle != 0)
                {
                    seatedTurn.CenterX = picture.ActualWidth / 2;
                    seatedTurn.CenterY = picture.ActualHeight * 0.61;
                    seatedTurn.Angle = angle;
                    picture.RenderTransform = seatedTurn;
                }
            }
            else if (LifeGlanceActive(now))
            {
                long elapsed = now - lifeGlanceAt;
                int direction = lifeGlanceDirection;
                if (elapsed < 170 || lifeGlanceUntil - now < 190) direction = (direction + (direction <= 8 ? 15 : 1)) % 16;
                pose = sprites[9 + direction / 8, direction % 8];
            }
            else if (socialEmotion.At(DateTime.UtcNow) == "sleepy" && !CompanionQuiet && lifeSprites.Length == 4 && now % 5400 < 850)
                pose = lifeSprites[1];
        }
        if (pose == null) return false;
        if (picture.Source != pose) picture.Source = pose;
        return true;
    }

    [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
}
