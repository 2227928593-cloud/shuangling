using System;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

internal sealed partial class ShuanglingDesktop
{
    private Process turnWorker;
    private bool turnBound, turnReading;
    private long turnPauseAt;

    private void ChooseTurnProject()
    {
        if (watch != null || turnWorker != null || watchBusy)
        { Say("请先停止已有监测，等读取结束后再绑定。", Inspect, false); return; }
        if (WatchBlocked) { Say("请先解除勿扰、专注、睡眠或急停。", Inspect, false); return; }
        using (var picker = new System.Windows.Forms.FolderBrowserDialog {
            Description = "选择 Codex 打开的项目根目录。仅读取本机轮次标识、时间和状态，不读取聊天正文。",
            ShowNewFolderButton = false })
        {
            if (picker.ShowDialog() == System.Windows.Forms.DialogResult.OK) StartTurnWatch(picker.SelectedPath);
        }
    }

    private static int ChooseTurn(string[] names)
    {
        var picker = new Window { Title = "选择正在执行的 Codex 轮次", Width = 570, Height = 340,
            MinWidth = 390, MinHeight = 300, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        var panel = FormPanel();
        panel.Children.Add(new TextBlock { Text = "开始时间 · 已运行时长 · 会话 / 轮次。无法辨认请关闭窗口。", TextWrapping = TextWrapping.Wrap });
        var list = new ListBox { Height = 165, ItemsSource = names, SelectedIndex = -1 };
        panel.Children.Add(list);
        var button = FormButton("监测选中轮次", delegate { if (list.SelectedIndex >= 0) picker.DialogResult = true; });
        button.IsEnabled = false;
        list.SelectionChanged += delegate { button.IsEnabled = list.SelectedIndex >= 0; };
        panel.Children.Add(button);
        picker.Content = panel;
        return picker.ShowDialog() == true ? list.SelectedIndex : -1;
    }

    private void StopTurnWorker()
    {
        var worker = turnWorker;
        turnWorker = null;
        turnReading = turnBound = false;
        if (worker == null) return;
        try { if (!worker.HasExited) worker.Kill(); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        finally { worker.Dispose(); }
    }

    private static readonly UTF8Encoding TurnUtf8 = new UTF8Encoding(false, true);

    private static async Task<string> TurnRequest(Process worker, string command)
    {
        byte[] bytes = TurnUtf8.GetBytes(command + "\n");
        await worker.StandardInput.BaseStream.WriteAsync(bytes, 0, bytes.Length);
        await worker.StandardInput.BaseStream.FlushAsync();
        var read = worker.StandardOutput.ReadLineAsync();
        if (await Task.WhenAny(read, Task.Delay(3000)) != read) throw new TimeoutException();
        return await read;
    }

    private async void StartTurnWatch(string project)
    {
        if (WatchBlocked || watch != null || turnWorker != null || watchBusy) return;
        string python, script;
        if (!RuntimePaths.Current.TryWorker(PythonWorker.CodexTurn, out python, out script))
        { Say("本地监测不可用，请检查程序目录、.venv 和 tools/codex_turn_probe.py。", Inspect, false); return; }
        var start = new ProcessStartInfo(python, "-I -B -X utf8 \"" + script + "\" --desktop") {
            WorkingDirectory = RuntimePaths.Current.Root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8
        };
        start.EnvironmentVariables.Clear();
        start.EnvironmentVariables["SystemRoot"] = Environment.GetEnvironmentVariable("SystemRoot");
        start.EnvironmentVariables["USERPROFILE"] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        watchWindow = null;
        watchMessage = "正在查找本地轮次。";
        var worker = turnWorker = new Process { StartInfo = start };
        try
        {
            worker.Start();
            string names = await TurnRequest(worker, Convert.ToBase64String(Encoding.UTF8.GetBytes(project)));
            if (worker != turnWorker) return;
            if (WatchBlocked || names == null) { EndWatch("无法读取本地轮次，请检查环境。", !WatchBlocked); return; }
            if (names.Length == 0) { EndWatch("该项目未找到进行中的主轮次。", true); return; }
            int index = ChooseTurn(names.Split('\t'));
            if (worker != turnWorker) return;
            if (index < 0 || WatchBlocked) { EndWatch("已取消绑定。", false); return; }
            string reply = await TurnRequest(worker, index.ToString());
            if (worker != turnWorker) return;
            if (reply != "bound" || WatchBlocked) { EndWatch("无法确认选中轮次，请重新选择。", !WatchBlocked); return; }
            turnBound = true;
            watchNext = clock.ElapsedMilliseconds + 2000;
            watchMessage = "已绑定本地 Codex 轮次，结束时会提醒你。";
            Say(watchMessage, Inspect, false);
        }
        catch (Exception)
        {
            if (worker == turnWorker) EndWatch("本地监测启动失败，请检查环境。", !WatchBlocked);
        }
    }

    private async void TurnTick(long now)
    {
        if (WatchBlocked)
        {
            if (!turnBound) { EndWatch("绑定已取消。", false); return; }
            if (!watchPaused) { watchPaused = true; turnPauseAt = now; }
            return;
        }
        if (!turnBound || turnReading || (!watchPaused && now < watchNext)) return;
        string command = watchPaused ? "resume " + (now - turnPauseAt) : "tick";
        watchPaused = false;
        watchNext = now + 2000;
        var worker = turnWorker;
        turnReading = true;
        string state;
        try { state = await TurnRequest(worker, command); }
        catch (Exception) { state = null; }
        if (worker != turnWorker) return;
        turnReading = false;
        if (state == null) { EndWatch("本地监测中断，请重新绑定。", !WatchBlocked); return; }
        if (WatchBlocked || watchPaused)
        {
            if (!watchPaused) { watchPaused = true; turnPauseAt = clock.ElapsedMilliseconds; }
            return;
        }
        switch (state)
        {
            case "running": watchMessage = "正在监测选中的 Codex 轮次。"; break;
            case "retry": watchMessage = "暂时读不到原轮次，正在重试。"; break;
            case "completed": EndWatch("Codex 本轮已结束，请核对结果。", true); break;
            case "failed": EndWatch("Codex 本轮失败，请查看。", true); break;
            case "interrupted": EndWatch("Codex 本轮已中断。", true); break;
            default: EndWatch("无法确认原轮次，已停止监测。", true); break;
        }
    }
}
