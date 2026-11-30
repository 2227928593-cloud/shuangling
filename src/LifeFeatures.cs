using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal sealed partial class ShuanglingDesktop
{
    private const int DaySleep = 300000;
    private const int NightSleep = 120000;
    private readonly string lifeOffFile = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "desktop-pet.life-off");
    private readonly MenuItem moodMenu = new MenuItem { IsEnabled = false };
    private readonly ScaleTransform breathing = new ScaleTransform(1, 1, 72, 139);
    private BitmapSource[] lifeSprites;
    private bool lifeEnabled, lifeSleeping, lifestyleWalking, taskbarSitting, desktopActive;
    private long nextLifeCheck, nextLifeAction, nextLifeGlance, lifeGlanceAt, lifeGlanceUntil, lifeHappyUntil, lifePoseUntil, taskbarUntil;
    private int lifePose = -1, lifeGlanceDirection, lifeRound;
    private uint lastLifeApp;
    private DateTime lastMorning, lastNight;
    private static readonly uint PetProcessId = GetCurrentProcessId();

    private bool LifeCanWalk { get { return lifeEnabled && autonomyEnabled && desktopActive && !CompanionQuiet && !lifeSleeping; } }

    private void AddLifeMenu(ContextMenu menu)
    {
        lifeSprites = ReadArtStrip("life.png", 4);
        lifeEnabled = !File.Exists(lifeOffFile);
        var options = new MenuItem { Header = "情绪与作息" };
        var enabled = new MenuItem { Header = "生活作息", IsCheckable = true, IsChecked = lifeEnabled };
        enabled.Click += delegate {
            lifeEnabled = enabled.IsChecked;
            if (!lifeEnabled) { InterruptLifestyle(); taskbarSitting = false; }
            SaveToggle(lifeOffFile, !lifeEnabled);
        };
        options.Items.Add(enabled);
        options.Items.Add(moodMenu);
        AddCompanionItem(options, "坐到任务栏", delegate { SitOnTaskbar(true); });
        AddCompanionItem(options, "离开任务栏", delegate { if (taskbarSitting) { taskbarSitting = false; Play(Jump); } });
        menu.Items.Add(options);
        UpdateMood(0);
    }

    private static bool NightTime(DateTime local)
    {
        return local.Hour >= 23 || local.Hour < 7;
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
        if (!lifeEnabled || handle == IntPtr.Zero || !autonomyEnabled) return;
        uint inactive;
        if (!ReadInactivity(out inactive)) return;
        DateTime local = DateTime.Now;
        if (lifeSleeping)
        {
            if (inactive < 1800) WakeLifecycle(now, true);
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
            if (now >= taskbarUntil) { taskbarSitting = false; StartLifePose(0, now, 1200); }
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
        taskbarSitting = false;
        lifeSleeping = true;
        lifePoseUntil = lifeGlanceUntil = 0;
        UpdateMood(clock.ElapsedMilliseconds);
        Play(Idle);
    }

    private void WakeLifecycle(long now, bool greet)
    {
        lifeSleeping = false;
        if (picture.RenderTransform == breathing) picture.RenderTransform = Transform.Identity;
        lifePoseUntil = 0;
        nextLifeAction = now + 10000;
        if (!greet || CompanionQuiet) { Play(Idle); return; }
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
        lifePoseUntil = lifeGlanceUntil = 0;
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
        if (!valid) return;
        uint pid;
        GetWindowThreadProcessId(owner, out pid);
        ObserveLifeApp(pid, bounds, now);
    }

    private void ObserveLifeApp(uint pid, ScreenRect bounds, long now)
    {
        if (pid == 0 || pid == PetProcessId || pid == lastLifeApp) return;
        bool firstApp = lastLifeApp == 0;
        lastLifeApp = pid;
        if (firstApp || !lifeEnabled || !autonomyEnabled || CompanionQuiet || lifeSleeping || pressed || hasPeek || now < nextLifeGlance) return;
        ScreenRect pet;
        if (!GetWindowRect(handle, out pet)) return;
        int dx = (bounds.Left + bounds.Right - pet.Left - pet.Right) / 2;
        int dy = (bounds.Top + bounds.Bottom - pet.Top - pet.Bottom) / 2;
        if (Math.Abs(dx) + Math.Abs(dy) < 20) dy = -80;
        double angle = Math.Atan2(dx, -dy) * 180 / Math.PI;
        lifeGlanceDirection = ((int)Math.Floor((angle + 360 + 11.25) / 22.5)) % 16;
        lifeGlanceAt = now + 220;
        lifeGlanceUntil = now + 1470;
        nextLifeGlance = now + 4200;
    }

    private bool SitOnTaskbar(bool manual)
    {
        ScreenRect pet;
        if (!GetWindowRect(handle, out pet)) return false;
        var monitor = new MonitorInfo { Size = (uint)Marshal.SizeOf(typeof(MonitorInfo)) };
        if (!GetMonitorInfo(MonitorFromWindow(handle, 2), ref monitor)) return false;
        SuspendAutonomy();
        InterruptLifestyle();
        ClearPeek();
        seatedWindow = IntPtr.Zero;
        int width = pet.Right - pet.Left, height = pet.Bottom - pet.Top;
        ScreenRect area = monitor.WorkArea;
        ScreenRect screen = monitor.Bounds;
        if (screen.Right - screen.Left < width || screen.Bottom - screen.Top < height) return false;
        int x = Clamp(pet.Left, screen.Left, screen.Right - width);
        int lift = height * 61 / 100;
        int shelf = area.Bottom < screen.Bottom ? area.Bottom : area.Top > screen.Top ? area.Top + lift : screen.Bottom - (height - lift);
        int y = Clamp(shelf - lift, screen.Top, screen.Bottom - lift);
        PositionPet(IntPtr.Zero, x, y);
        taskbarSitting = true;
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
            if (picture.RenderTransform == breathing) picture.RenderTransform = Transform.Identity;
            if (dragging || pressed || hasPeek || picture.ContextMenu.IsOpen || state != Idle) return false;
            if (now < lifePoseUntil && lifeSprites.Length == 4 && lifePose >= 0)
            {
                pose = lifeSprites[lifePose];
                double swing = Math.Sin(now / 390.0);
                breathing.ScaleY = lifePose == 0 ? 1 + 0.04 * swing : 1 + 0.018 * swing;
                picture.RenderTransform = breathing;
            }
            else if (taskbarSitting) pose = seatedSprite;
            else if (now >= lifeGlanceAt && now < lifeGlanceUntil && !CompanionQuiet)
                pose = sprites[9 + lifeGlanceDirection / 8, lifeGlanceDirection % 8];
            else if (socialEmotion.At(DateTime.UtcNow) == "sleepy" && !CompanionQuiet && lifeSprites.Length == 4 && now % 5400 < 850)
                pose = lifeSprites[1];
        }
        if (pose == null) return false;
        if (picture.Source != pose) picture.Source = pose;
        return true;
    }

    [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
}
