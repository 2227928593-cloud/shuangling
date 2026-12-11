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
        if (launchPreviewOpen || activeLocalApp != null || socialRequest != null)
        {
            SocialStatus("请先处理当前请求。");
            return;
        }
        var run = BeginLocalApp("切到已打开的应用");
        bool opened = false;
        try
        {
            var catalog = await launchPresets.LoadAsync();
            if (!IsCurrentLocalApp(run)) return;
            var choices = await Task.Run(() => appWindowSwitch.List(catalog));
            if (!IsCurrentLocalApp(run)) return;
            if (choices.Length == 0)
            {
                string notice = catalog.Version.Length == 0 && catalog.Notices.Length > 0 ? "\n" + catalog.Notices[0] : "";
                PublishLocalApp(run, LocalAppState.NotExecuted, "没有符合本地预设的已打开窗口。" + notice);
                return;
            }
            ShowAppWindowPreview(run, catalog.Version, choices);
            opened = true;
        }
        catch (Exception) { PublishLocalApp(run, LocalAppState.Failed, "无法读取可切换窗口。"); }
        finally { if (!opened) ReleaseLocalApp(run); }
    }

    private void ShowAppWindowPreview(LocalAppRun run, string configVersion, AppWindowSwitch.Choice[] entries)
    {
        var window = new Window {
            Title = "确认切到已打开的应用", Owner = run.Owner, Width = 540,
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

        BindLocalAppPreview(run, window, panel, choices, confirm, new ToolApproval(),
            index => new AgentToolCall("switch_local_window", new Dictionary<string, object> { { "selection", index } }),
            (index, preview, grant) => launchPresets.WithCurrentAppAsync(entries[index].Preset, configVersion, () =>
                appWindowSwitch.Execute(entries[index], () => {
                    if (!IsCurrentLocalApp(run) || !grant.Consume()) return false;
                    run.Started = true;
                    return true;
                })));
    }
}
