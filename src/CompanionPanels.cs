using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

internal sealed partial class ShuanglingDesktop
{
    private Button breakAppAction;

    private void OpenCompanion(int tab)
    {
        if (companionWindow != null) { companionTabs.SelectedIndex = tab; companionWindow.Activate(); return; }
        companionWindow = new Window { Title = "大肥龙 · 学习与陪伴", Width = 520, Height = 500,
            MinWidth = 460, MinHeight = 420, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        companionTabs = new TabControl { Margin = new Thickness(12) };
        companionTabs.Items.Add(new TabItem { Header = "学习", Content = Scroll(StudyPanel()) });
        companionTabs.Items.Add(new TabItem { Header = "回忆日记", Content = DiaryPanel() });
        companionTabs.Items.Add(new TabItem { Header = "设置", Content = SettingsPanel() });
        companionTabs.SelectedIndex = tab;
        companionWindow.Content = companionTabs;
        companionWindow.Closed += delegate {
            companionWindow = null;
            tasksView = memoriesView = null;
            focusStatus = weatherStatus = reminderStorageStatus = null;
            startupSettings = null;
            breakAppAction = null;
            nextStudySwitch = null;
            nextStudyCard = nextStudySaveStatus = null;
        };
        companionWindow.Show();
    }

    private static StackPanel FormPanel() { return new StackPanel { Margin = new Thickness(16) }; }
    private static TextBlock Label(string text) { return new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) }; }
    private static Button FormButton(string text, Action action)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 4, 7, 4), Padding = new Thickness(9, 4, 9, 4), HorizontalAlignment = HorizontalAlignment.Left };
        button.Click += delegate { action(); };
        return button;
    }
    private static CheckBox Option(string text, bool value, Action<bool> action)
    {
        var box = new CheckBox { Content = text, IsChecked = value, Margin = new Thickness(0, 6, 0, 6) };
        box.Click += delegate { action(box.IsChecked == true); };
        return box;
    }

    private StackPanel StudyPanel()
    {
        var panel = FormPanel();
        focusStatus = Label("");
        focusStatus.FontSize = 31;
        panel.Children.Add(focusStatus);
        var controls = new WrapPanel();
        controls.Children.Add(FormButton("25 分钟", delegate { StartFocus(25); }));
        controls.Children.Add(FormButton("50 分钟", delegate { StartFocus(50); }));
        controls.Children.Add(FormButton("暂停 / 继续", PauseOrResume));
        controls.Children.Add(FormButton("结束", EndFocus));
        panel.Children.Add(controls);
        reminderStorageStatus = Label("");
        panel.Children.Add(reminderStorageStatus);
        RefreshReminderStorageStatus();
        panel.Children.Add(FormButton("查看独立待办", OpenTodoList));
        breakAppAction = FormButton("休息中 · 打开预设应用…", OpenAppFromStudy);
        breakAppAction.MinHeight = 34;
        System.Windows.Automation.AutomationProperties.SetHelpText(breakAppAction, "选择本地预设后，还需要你单独确认才会启动。");
        panel.Children.Add(breakAppAction);
        AddNextStudyTaskControls(panel);
        panel.Children.Add(Label("填写要学的主题，用逗号分隔。每天自动生成三项任务。"));
        var subject = new TextBox { Text = companion.Subject ?? "", MaxLength = 200, Margin = new Thickness(0, 4, 0, 3) };
        panel.Children.Add(subject);
        panel.Children.Add(FormButton("保存主题并生成今日任务", delegate {
            if (String.Equals(companion.Subject, subject.Text.Trim(), StringComparison.Ordinal) && companion.Day == DateTime.Today.ToString("yyyy-MM-dd")) return;
            companion.Subject = subject.Text.Trim();
            EnsureTasks(true);
        }));
        tasksView = new ListBox { Height = 139 };
        panel.Children.Add(tasksView);
        EnsureTasks(false);
        RefreshTasks();
        RefreshFocusStatus();
        return panel;
    }

    private StackPanel DiaryPanel()
    {
        var panel = FormPanel();
        panel.Children.Add(Label("记下今天想留住的事。完成的番茄钟也会记在这里。"));
        var entry = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 82,
            MaxLength = 2000, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        panel.Children.Add(entry);
        panel.Children.Add(FormButton("写进日记", delegate { if (!String.IsNullOrWhiteSpace(entry.Text)) { AddMemory(entry.Text); entry.Clear(); } }));
        memoriesView = new ListBox { Height = 200 };
        panel.Children.Add(memoriesView);
        RefreshMemories();
        return panel;
    }

    private ScrollViewer SettingsPanel()
    {
        var panel = FormPanel();
        panel.Children.Add(Option("勿扰 · 保留手动互动，暂停自动玩耍和语音", companion.Quiet, SetQuiet));
        panel.Children.Add(Option("语音 · 使用 Windows 已安装的系统声音", companion.Voice, delegate(bool v) {
            companion.Voice = v; if (!v) CancelSpeech(); SaveCompanion();
        }));
        panel.Children.Add(FormButton("试听开心问候", delegate { Say("你好！今天也一起加油。", Wave, true); }));
        panel.Children.Add(startupSettings = Option("登录 Windows 后启动并问候，关机时道别", companion.Startup, ChangeStartup));
        RefreshStartupOptions();
        panel.Children.Add(Option("节日动画", companion.Holiday, delegate(bool v) { companion.Holiday = v; SaveCompanion(); }));
        panel.Children.Add(FormButton("试玩节日动画", delegate { if (!CompanionQuiet) Celebrate("节日快乐"); }));
        panel.Children.Add(Label("天气动作 · 下雨抖翅、天冷缩身、天热扇风。中国大陆城市支持本地搜索。"));
        var row = new WrapPanel();
        var city = new TextBox { Text = (companion.City ?? "").Split('·')[0].Trim(), MinWidth = 165, MaxLength = 80, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        row.Children.Add(city);
        row.Children.Add(FormButton("查找城市", delegate { FindWeatherCity(city.Text, name => city.Text = name); }));
        city.KeyDown += delegate(object sender, System.Windows.Input.KeyEventArgs e) {
            if (e.Key == System.Windows.Input.Key.Enter) { FindWeatherCity(city.Text, name => city.Text = name); e.Handled = true; }
        };
        row.Children.Add(FormButton("关闭天气动作", delegate {
            weatherLookupVersion++;
            OutboundPolicy.Invalidate();
            companion.City = null; SetWeatherReaction(WeatherReaction.None); weatherSummary = "天气动作已关闭"; WeatherStatus(); SaveCompanion(); city.Clear();
        }));
        panel.Children.Add(row);
        weatherStatus = Label(weatherSummary);
        panel.Children.Add(weatherStatus);
        return new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel };
    }

    private void WeatherStatus() { if (weatherStatus != null) weatherStatus.Text = weatherSummary; }

    private async void FindWeatherCity(string input, Action<string> updateSearch)
    {
        input = input.Trim();
        if (input.Length == 0 || findingCity) return;
        findingCity = true;
        int version = ++weatherLookupVersion;
        weatherSummary = "正在查找城市…"; WeatherStatus();
        try
        {
            var matches = await PetWeatherService.FindCity(input);
            if (version != weatherLookupVersion) return;
            if (matches.Count == 0) { weatherSummary = "没有找到城市，可试试中文全名或拼音。"; return; }
            var picker = new Window { Title = "选择天气城市", Width = 440, Height = 333, WindowStartupLocation = WindowStartupLocation.CenterScreen };
            if (companionWindow != null) picker.Owner = companionWindow;
            var panel = FormPanel();
            var results = new ListBox { Height = 200, ItemsSource = matches, SelectedIndex = 0 };
            panel.Children.Add(results);
            var choose = FormButton("使用选中城市", delegate { if (results.SelectedIndex >= 0) picker.DialogResult = true; });
            panel.Children.Add(choose);
            results.MouseDoubleClick += delegate { if (results.SelectedIndex >= 0) picker.DialogResult = true; };
            picker.Content = panel;
            if (picker.ShowDialog() == true)
            {
                var selected = (WeatherPlace)results.SelectedItem;
                OutboundPolicy.Invalidate();
                companion.City = selected.ToString();
                companion.Latitude = selected.Latitude;
                companion.Longitude = selected.Longitude;
                SetWeatherReaction(WeatherReaction.None);
                nextWeatherRefresh = DateTime.MinValue;
                weatherSummary = "已选择 " + companion.City + "，正在等待天气";
                updateSearch(selected.Name);
                SaveCompanion();
            }
            else weatherSummary = companion.City ?? "请先设置城市";
        }
        catch (OutboundDenied) { weatherSummary = "本地数据政策已阻止请求。"; }
        catch (Exception) { weatherSummary = "联网搜索暂不可用，国内城市可试试中文全名。"; }
        finally { findingCity = false; WeatherStatus(); }
    }

    private async void RefreshWeather()
    {
        if (applyingWeather) return;
        applyingWeather = true;
        string city = companion.City;
        double lat = companion.Latitude, lon = companion.Longitude;
        nextWeatherRefresh = DateTime.UtcNow.AddMinutes(30);
        try
        {
            var snapshot = await PetWeatherService.Forecast(lat, lon);
            if (companion.City != city || companion.Latitude != lat || companion.Longitude != lon) return;
            SetWeatherReaction(ReactionForWeather(snapshot.Code, snapshot.Temperature));
            weatherSummary = city + "  " + snapshot.Temperature.ToString("0.#") + " °C · " + new[] { "天气平常", "抖掉雨水", "缩身发抖", "扑翼扇风" }[(int)weatherReaction]
                + (snapshot.FromBackup ? " · MET Norway" : " · Open-Meteo");
            if (snapshot.FromBackup) nextWeatherRefresh = DateTime.UtcNow.AddHours(3);
        }
        catch (OutboundDenied) { weatherSummary = "本地数据政策已阻止请求。"; }
        catch (Exception)
        {
            if (companion.City == city && companion.Latitude == lat && companion.Longitude == lon)
            {
                weatherSummary = city + " · 城市已保存，暂未取到天气，稍后重试";
                nextWeatherRefresh = DateTime.UtcNow.AddMinutes(5);
            }
        }
        finally { applyingWeather = false; WeatherStatus(); }
    }


    private void AnalyzeClipboard()
    {
        string input;
        try { input = Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
        catch (ExternalException) { ShowEffect("剪贴板正忙，请重试"); return; }
        if (String.IsNullOrWhiteSpace(input)) { ShowEffect("剪贴板里暂无文字"); return; }
        var window = new Window { Title = "大肥龙 · 剪贴板分析", Width = 510, Height = 365, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        window.Content = new TextBox { Text = ClipboardReport(input), IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(14), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        window.Show();
    }

    private string ClipboardReport(string input)
    {
        int originalLength = input.Length;
        if (input.Length > 64000) input = input.Substring(0, 64000);
        string trimmed = input.Trim();
        string[] lines = Regex.Split(trimmed, "\\r?\\n");
        string stats = originalLength + " 字符 · 已分析 " + lines.Length + " 行" + (originalLength > input.Length ? "（前 64,000 字符）" : "");
        Uri uri;
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out uri) && (uri.Scheme == "https" || uri.Scheme == "http"))
            return stats + "\n\n链接\n域名 " + uri.IdnHost + "\n协议 " + uri.Scheme + "\n已在本机解析。";
        if (trimmed.StartsWith("{") || trimmed.StartsWith("["))
        {
            try
            {
                object value = json.DeserializeObject(trimmed);
                var map = value as Dictionary<string, object>;
                if (map != null) return stats + "\n\nJSON 对象 · " + map.Count + " 个顶层字段\n" + String.Join("、", map.Keys.Take(12));
                var list = value as object[];
                if (list != null) return stats + "\n\nJSON 数组 · " + list.Length + " 项";
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
        }
        if (lines.Length > 1 && lines.Take(12).All(x => x.Contains("\t")))
            return stats + "\n\n表格 · 首行 " + lines[0].Split('\t').Length + " 列\n" + String.Join("、", lines[0].Split('\t').Take(12));
        var candidates = Regex.Split(trimmed, "[。！？\\r\\n]+").Select(x => x.Trim()).Where(x => x.Length > 0).Take(4)
            .Select(x => x.Length > 170 ? x.Substring(0, 170) + "…" : x);
        return stats + "\n\n内容摘录\n" + String.Join("\n", candidates.Select(x => "• " + x));
    }

    private static BitmapSource ReadArt(string name)
    {
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
        {
            if (stream == null) return null;
            var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var bitmap = decoder.Frames[0];
            bitmap.Freeze();
            return bitmap;
        }
    }

    private static BitmapSource[] ReadArtStrip(string name, int count)
    {
        BitmapSource art = ReadArt(name);
        if (art == null || art.PixelWidth != count * CellWidth || art.PixelHeight != CellHeight) return new BitmapSource[0];
        var frames = new BitmapSource[count];
        for (int i = 0; i < count; i++)
        {
            var frame = new CroppedBitmap(art, new Int32Rect(i * CellWidth, 0, CellWidth, CellHeight));
            frame.Freeze();
            frames[i] = frame;
        }
        return frames;
    }

    private bool DrawCompanionPose(long now)
    {
        BitmapSource pose = null;
        if (dragging && dragFrames.Length == 4) pose = dragFrames[(now / 106) % 4];
        else if (seatedWindow != IntPtr.Zero && state == Idle) pose = seatedSprite;
        if (pose == null) return false;
        if (picture.Source != pose) picture.Source = pose;
        return true;
    }

    private bool TrySit(IntPtr owner, bool byDrag, int mouseX, int mouseY)
    {
        ScreenRect bounds, pet;
        if (seatedSprite == null || !TryReadForeground(owner, out bounds) || !GetWindowRect(handle, out pet)) return false;
        int fromTop = Math.Abs(mouseY - bounds.Top), fromBottom = Math.Abs(mouseY - bounds.Bottom);
        if (byDrag && (mouseX < bounds.Left || mouseX > bounds.Right || Math.Min(fromTop, fromBottom) > 31)) return false;
        if (bounds.Right - bounds.Left < 48) return false;
        LeaveTaskbar(false);
        seatedAcross = byDrag ? (mouseX - bounds.Left) / (double)(bounds.Right - bounds.Left) : 0.66;
        seatedBelow = byDrag && fromBottom < fromTop;
        seatedWindow = owner;
        SuspendAutonomy();
        ClearPeek();
        Play(Idle);
        return UpdateSeat();
    }

    private bool UpdateSeat()
    {
        if (seatedWindow == IntPtr.Zero) return false;
        if (pressed || picture.ContextMenu.IsOpen) return true;
        ScreenRect bounds, pet;
        if (!TryReadForeground(seatedWindow, out bounds) || !GetWindowRect(handle, out pet))
        {
            seatedWindow = IntPtr.Zero;
            if (state == Idle) Play(Jump);
            return false;
        }
        var screen = new MonitorInfo { Size = (uint)Marshal.SizeOf(typeof(MonitorInfo)) };
        if (!GetMonitorInfo(MonitorFromWindow(seatedWindow, 2), ref screen)) { seatedWindow = IntPtr.Zero; return false; }
        int width = pet.Right - pet.Left, height = pet.Bottom - pet.Top;
        int x = Clamp(bounds.Left + (int)((bounds.Right - bounds.Left) * seatedAcross) - width / 2, screen.WorkArea.Left, screen.WorkArea.Right - width);
        int lift = height * 61 / 100;
        int y = (seatedBelow ? bounds.Bottom : bounds.Top) - lift;
        if (!seatedBelow && y < screen.WorkArea.Top && bounds.Bottom - lift + height <= screen.WorkArea.Bottom)
        {
            seatedBelow = true;
            y = bounds.Bottom - lift;
        }
        if (y < screen.WorkArea.Top || y + height > screen.WorkArea.Bottom)
        {
            seatedWindow = IntPtr.Zero;
            ShowEffect("窗沿空间不够");
            return false;
        }
        bool focused = GetForegroundWindow() == seatedWindow;
        IntPtr previous = focused && !Topmost ? GetPreviousWindow(seatedWindow, 3) : IntPtr.Zero;
        if (focused && !Topmost && previous != handle)
        {
            if (previous != IntPtr.Zero && (GetWindowLong(previous, -20) & 0x8) != 0) previous = IntPtr.Zero;
            SetWindowPos(handle, previous, x, y, 0, 0, 0x211);
        }
        else if (pet.Left != x || pet.Top != y) PositionPet(IntPtr.Zero, x, y);
        return true;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindow")] private static extern IntPtr GetPreviousWindow(IntPtr window, uint command);
}
