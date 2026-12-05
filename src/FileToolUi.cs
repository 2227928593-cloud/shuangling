using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

internal sealed partial class ShuanglingDesktop
{
    private FileRoots fileRoots;
    private FileTools fileTools;
    private bool openingFiles;
    private Window fileBrowser;

    private bool HandleFileIntent(string input)
    {
        string command = input.TrimEnd('。', '？', '?');
        if (command == FileTools.ListIntent || command == FileTools.ReadIntent)
        {
            RequestFileBrowser(command == FileTools.ReadIntent);
            return true;
        }
        if (!command.StartsWith(FileTools.ListIntent, StringComparison.Ordinal) &&
            !command.StartsWith(FileTools.ReadIntent, StringComparison.Ordinal)) return false;
        ShowTaskResult("请发送「查看文件夹」或「读取文件」，再在本地选择目录或文件。");
        return true;
    }

    private async void RequestFileBrowser(bool allowRead)
    {
        if (openingFiles || socialRequest != null) return;
        if (fileBrowser != null) fileBrowser.Close();
        var owner = personalityWindow;
        int version = personalityVersion;
        bool online = PersonaModel.Configured(identities.Data);
        var request = agentTools.BeginRequest(allowRead ? ToolIntent.ReadTextFile : ToolIntent.ListDir, online);
        if (request.Catalog.Count == 0) { ShowTaskResult(agentTools.Reject(request).Text); return; }
        openingFiles = true;
        try
        {
            var catalog = await fileRoots.LoadAsync();
            if (owner != personalityWindow || version != personalityVersion) { agentTools.Reject(request); return; }
            if (catalog.Roots.Length == 0)
            {
                agentTools.Reject(request);
                ShowTaskResult(catalog.Notice.Length == 0 ? "没有可用的文件根目录。" : catalog.Notice);
                return;
            }
            if (online)
            {
                if (socialRequest != null) { agentTools.Reject(request); return; }
                using (var source = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
                {
                    socialRequest = source;
                    try
                    {
                        var proposal = await personaModel.ProposeToolAsync(identities.Data, request, source.Token);
                        source.Token.ThrowIfCancellationRequested();
                        var error = agentTools.ValidateProposal(request, proposal);
                        if (error != null)
                        {
                            if (owner == personalityWindow && version == personalityVersion) ShowTaskResult(error.Text);
                            return;
                        }
                    }
                    finally { socialRequest = null; }
                }
            }
            if (owner != personalityWindow || version != personalityVersion) { agentTools.Reject(request); return; }
            if (!agentTools.TryPresent(request, ToolAccess.ReadOnly, () => ShowFileBrowser(owner, request, catalog, allowRead)))
                ShowTaskResult(agentTools.Reject(request).Text);
        }
        catch (OutboundDenied)
        {
            agentTools.Reject(request);
            if (owner == personalityWindow && version == personalityVersion) ShowTaskResult("本地数据政策已阻止请求。");
        }
        catch (Exception)
        {
            agentTools.Reject(request);
            if (owner == personalityWindow && version == personalityVersion) ShowTaskResult("无法准备本地文件浏览。");
        }
        finally { openingFiles = false; }
    }

    private void ShowFileBrowser(Window owner, AgentTools.Request session, FileRoots.Catalog catalog, bool allowRead)
    {
        var window = new Window {
            Owner = owner, Title = allowRead ? "读取文件" : "查看文件夹", Width = 670, Height = 680,
            MinWidth = 450, MinHeight = 430, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var panel = new DockPanel { Margin = new Thickness(16) };
        window.Content = panel;
        var controls = new StackPanel();
        DockPanel.SetDock(controls, Dock.Top);
        panel.Children.Add(controls);
        var rootPicker = new ComboBox { ItemsSource = catalog.Roots, DisplayMemberPath = "Label" };
        controls.Children.Add(Label("选择文件根目录"));
        controls.Children.Add(rootPicker);
        var currentPath = Label("");
        controls.Children.Add(currentPath);
        var buttons = new WrapPanel();
        controls.Children.Add(buttons);
        var status = Label(catalog.Notice);
        controls.Children.Add(status);

        var content = new TextBox {
            IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var entries = new ListBox { DisplayMemberPath = "Label" };
        if (allowRead)
        {
            var split = new Grid();
            split.RowDefinitions.Add(new RowDefinition());
            split.RowDefinitions.Add(new RowDefinition());
            Grid.SetRow(content, 1);
            split.Children.Add(entries);
            split.Children.Add(content);
            panel.Children.Add(split);
        }
        else panel.Children.Add(entries);

        FileTools.Location location = null;
        FileTools.Result listing = null;
        CancellationTokenSource pending = null;
        bool reading = false;
        Button back = null, refresh = null, navigate = null, read = null;
        Func<bool> sessionValid = () => agentTools.TryPresent(session, ToolAccess.ReadOnly, () => { });
        Action cancel = delegate {
            if (pending == null) return;
            pending.Cancel();
            pending.Dispose();
            pending = null;
        };
        Action update = delegate {
            var selected = entries.SelectedItem as LocalFileHandles.Entry;
            back.IsEnabled = location != null && location.Parent != null;
            refresh.IsEnabled = location != null;
            navigate.IsEnabled = listing != null && selected != null && selected.Directory && !selected.Reparse;
            if (read != null)
                read.IsEnabled = listing != null && selected != null && !selected.Directory && !selected.Reparse && !reading;
        };

        Action<FileTools.Location, LocalFileHandles.Entry> run = async delegate(FileTools.Location next, LocalFileHandles.Entry selected) {
            if (next == null) return;
            cancel();
            pending = new CancellationTokenSource();
            var token = pending.Token;
            bool isRead = selected != null;
            var operation = isRead ? listing.SelectFile(selected, token, sessionValid) :
                new FileTools.Operation(next, token, sessionValid);
            if (operation == null) return;
            var request = agentTools.BeginRequest(isRead ? ToolIntent.ReadTextFile : ToolIntent.ListDir);
            reading = isRead;
            content.Clear();
            if (!isRead)
            {
                listing = null;
                entries.ItemsSource = null;
                location = next;
                currentPath.Text = next.Label;
            }
            status.Text = isRead ? "正在读取…" : "正在列出目录…";
            update();

            ToolResult result = await agentTools.ExecuteAsync(request, operation.Call());
            if (token.IsCancellationRequested || fileBrowser != window || personalityWindow != owner) return;
            reading = false;
            bool shown = false;
            fileTools.TryPublish(operation, result.Status == ToolStatus.Success, () =>
                shown = agentTools.TryPresent(request, ToolAccess.ReadOnly, delegate {
                    if (isRead && result.Status == ToolStatus.Success)
                    {
                        content.Text = result.Text;
                        status.Text = "";
                    }
                    else
                    {
                        status.Text = result.Text;
                        if (result.Status != ToolStatus.Success)
                        {
                            listing = null;
                            entries.ItemsSource = null;
                        }
                    }
                    var list = result as FileTools.Result;
                    if (list != null)
                    {
                        listing = list;
                        entries.ItemsSource = list.Entries;
                        if (list.Entries.Length == 0) status.Text = "当前目录为空。";
                    }
                }));
            if (!shown)
            {
                listing = null;
                entries.ItemsSource = null;
                content.Clear();
                status.Text = "根目录或授权已变化，请重新浏览。";
            }
            update();
        };

        back = FormButton("返回上一级", () => run(location.Parent, null));
        refresh = FormButton("刷新目录", () => run(location, null));
        Action enter = delegate {
            var child = listing == null ? null : listing.Enter(entries.SelectedItem as LocalFileHandles.Entry);
            if (child != null) run(child, null);
        };
        navigate = FormButton("进入目录", enter);
        buttons.Children.Add(back);
        buttons.Children.Add(refresh);
        buttons.Children.Add(navigate);
        if (allowRead)
        {
            read = FormButton("读取所选文件", delegate {
                var selected = entries.SelectedItem as LocalFileHandles.Entry;
                if (listing != null && selected != null && read.IsEnabled) run(location, selected);
            });
            buttons.Children.Add(read);
        }
        rootPicker.SelectionChanged += delegate {
            var root = rootPicker.SelectedItem as FileRoots.Root;
            if (root != null) run(new FileTools.Location(root), null);
        };
        entries.SelectionChanged += delegate {
            if (reading)
            {
                cancel();
                reading = false;
                status.Text = "";
            }
            content.Clear();
            update();
        };
        entries.MouseDoubleClick += delegate(object sender, MouseButtonEventArgs args) {
            if (ItemsControl.ContainerFromElement(entries, args.OriginalSource as DependencyObject) != null) enter();
        };
        window.Closed += delegate { cancel(); fileBrowser = null; };
        fileBrowser = window;
        update();
        window.Show();
    }
}
