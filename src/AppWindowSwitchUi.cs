using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

internal sealed partial class ShuanglingDesktop
{
    private readonly AppWindowSwitch appWindowSwitch = new AppWindowSwitch(new WindowSystem());

    private async void RequestAppWindowSwitch()
    {
        if (launchPreviewOpen || socialRequest != null) { SocialStatus("请先处理当前请求。"); return; }
        var owner = personalityWindow;
        int version = personalityVersion;
        launchPreviewOpen = true;
        bool opened = false;
        try
        {
            var catalog = await launchPresets.LoadAsync();
            if (owner != personalityWindow || version != personalityVersion) return;
            var choices = await Task.Run(() => appWindowSwitch.List(catalog));
            if (owner != personalityWindow || version != personalityVersion) return;
            if (choices.Length == 0)
            {
                string notice = catalog.Version.Length == 0 && catalog.Notices.Length > 0 ? "\n" + catalog.Notices[0] : "";
                ShowTaskResult("没有符合本地预设的已打开窗口。" + notice);
                return;
            }
            ShowAppWindowPreview(owner, version, catalog.Version, choices);
            opened = true;
        }
        catch (Exception)
        {
            if (owner == personalityWindow && version == personalityVersion) ShowTaskResult("无法读取可切换窗口。");
        }
        finally { if (!opened) launchPreviewOpen = false; }
    }

    private void ShowAppWindowPreview(Window owner, int version, string configVersion, AppWindowSwitch.Choice[] entries)
    {
        var approval = new ToolApproval();
        var window = new Window {
            Title = "确认切到已打开的应用", Owner = owner, Width = 540,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var panel = FormPanel();
        window.Content = panel;
        panel.Children.Add(Label("请选择一个窗口。确认后仅尝试将它切到前台。"));
        var choices = new ListBox { MaxHeight = 220 };
        foreach (var entry in entries) choices.Items.Add(Label(entry.Label));
        panel.Children.Add(choices);
        var buttons = new WrapPanel();
        var confirm = new Button { Content = "确认切换", IsEnabled = false };
        buttons.Children.Add(confirm);
        buttons.Children.Add(FormButton("取消", window.Close));
        panel.Children.Add(buttons);

        bool attempted = false, closed = false;
        AgentToolCall preview = null;
        choices.SelectionChanged += delegate {
            preview = choices.SelectedIndex < 0 ? null : new AgentToolCall("switch_local_window",
                new Dictionary<string, object> { { "selection", choices.SelectedIndex } });
            approval.Update(preview);
            confirm.IsEnabled = preview != null && !attempted;
        };
        window.Closed += delegate {
            closed = true;
            approval.Revoke();
            launchPreviewOpen = false;
        };
        confirm.Click += async delegate {
            if (attempted || closed || preview == null) return;
            if (owner != personalityWindow || version != personalityVersion)
            {
                window.Close();
                if (owner == personalityWindow) ShowTaskResult("人格已切换，请重新预览。");
                return;
            }
            var grant = approval.Confirm();
            if (grant == null || grant.Match(approval.RequestId, preview) == null) return;
            var choice = entries[choices.SelectedIndex];
            attempted = true;
            choices.IsEnabled = confirm.IsEnabled = false;
            string message;
            try
            {
                var result = await launchPresets.WithCurrentAppAsync(choice.Preset, configVersion, () =>
                    appWindowSwitch.Execute(choice, () => !closed && owner == personalityWindow &&
                        version == personalityVersion && grant.Consume()));
                message = result.Text;
            }
            catch (Exception) { message = "无法确认窗口切换结果。"; }
            if (closed) return;
            window.Close();
            if (owner == personalityWindow && version == personalityVersion) ShowTaskResult(message);
        };
        window.Show();
    }
}
