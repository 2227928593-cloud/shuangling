using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;

class M3Editor
{
    [STAThread]
    public static void Main()
    {
        var args = Environment.GetCommandLineArgs();
        bool passive = args.Length > 1 && args[1] == "--background";
        bool saveTest = args.Length > 1 && args[1] == "--save";
        var window = new Window { Title = Path.GetFileNameWithoutExtension(Environment.GetCommandLineArgs()[0]),
            Width = 380, Height = 190, ShowActivated = !passive, Topmost = !passive, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        var timer = System.Diagnostics.Stopwatch.StartNew();
        string log = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "window-state.txt");
        window.StateChanged += delegate {
            File.AppendAllText(log, timer.ElapsedMilliseconds + " " + window.WindowState + Environment.NewLine);
        };
        var body = new TextBox { Height = 45 };
        AutomationProperties.SetName(body, "正文");
        var save = new Button { Content = "保存" };
        save.Click += delegate {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, saveTest ? "result-" + args[2] + ".txt" : "result.txt");
            File.WriteAllText(path, body.Text);
            if ((!saveTest || args.Length == 3) && File.ReadAllText(path) == body.Text) window.Title += " 已保存";
        };
        var prompt = new Button { Content = "点击这里开始，最大化后等待自动关闭", Height = 40 };
        if (args.Length > 1 && args[1] == "--suite") {
            prompt.IsEnabled = false;
            window.Activated += delegate { prompt.Content = "测试中，保持前台等待自动关闭"; };
            window.Deactivated += delegate { prompt.Content = "请点击标题栏，恢复前台"; };
            prompt.Content = "请点击标题栏，让窗口获得前台";
        }
        if (saveTest) prompt.Content = "点击这里开始输入和保存，等待自动关闭";
        prompt.Click += delegate {
            File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ready-" +
                System.Diagnostics.Process.GetCurrentProcess().Id + ".txt"), "");
            prompt.Content = "运行中，请勿还原或切换窗口";
        };
        if (passive) prompt.Visibility = Visibility.Collapsed;
        window.Content = new StackPanel { Children = { prompt, body, save } };
        if (!passive) window.ContentRendered += delegate { window.Activate(); body.Focus(); };
        new Application().Run(window);
    }
}
