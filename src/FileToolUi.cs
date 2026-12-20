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
    private Window fileSearchWindow;

    private bool HandleFileIntent(string input)
    {
        string command = input.TrimEnd('。', '？', '?');
        if (command == FileTools.ListIntent || command == FileTools.ReadIntent)
        {
            RequestFileBrowser(command == FileTools.ReadIntent);
            return true;
        }
        if (command == FileSearchEngine.SearchIntent)
        {
            RequestFileSearch();
            return true;
        }
        if (!command.StartsWith(FileTools.ListIntent, StringComparison.Ordinal) &&
            !command.StartsWith(FileTools.ReadIntent, StringComparison.Ordinal) &&
            !command.StartsWith(FileSearchEngine.SearchIntent, StringComparison.Ordinal)) return false;
        ShowTaskResult("请发送「查看文件夹」「读取文件」或「搜索文件」，再在本地选择目录或输入关键字。");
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

    private async void RequestFileSearch()
    {
        if (openingFiles || socialRequest != null) return;
        if (fileSearchWindow != null) fileSearchWindow.Close();
        var owner = personalityWindow;
        int version = personalityVersion;
        bool online = PersonaModel.Configured(identities.Data);
        var request = agentTools.BeginRequest(ToolIntent.SearchTextFiles, online);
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
            if (!agentTools.TryPresent(request, ToolAccess.ReadOnly, () => ShowFileSearchWindow(owner, request, catalog)))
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
            if (owner == personalityWindow && version == personalityVersion) ShowTaskResult("无法准备本地文件搜索。");
        }
        finally { openingFiles = false; }
    }

    private void ShowFileSearchWindow(Window owner, AgentTools.Request session, FileRoots.Catalog catalog)
    {
        var window = new Window {
            Owner = owner, Title = "搜索白名单文件", Width = 720, Height = 680,
            MinWidth = 480, MinHeight = 440, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var panel = new DockPanel { Margin = new Thickness(16) };
        window.Content = panel;
        var controls = new StackPanel();
        DockPanel.SetDock(controls, Dock.Top);
        panel.Children.Add(controls);

        var rootPicker = new ComboBox { ItemsSource = catalog.Roots, DisplayMemberPath = "Label" };
        System.Windows.Automation.AutomationProperties.SetName(rootPicker, "选择文件根目录");
        controls.Children.Add(Label("选择文件根目录"));
        controls.Children.Add(rootPicker);

        controls.Children.Add(Label("关键字（纯字面量，最多 120 字；仅扫描 .txt/.md/.json/.csv/.log）"));
        var queryRow = new DockPanel { Margin = new Thickness(0, 2, 0, 6) };
        var caseSensitive = new CheckBox { Content = "区分大小写", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        DockPanel.SetDock(caseSensitive, Dock.Right);
        var queryBox = new TextBox { MaxLength = FileSearchEngine.MaxQueryLength, MinHeight = 28, VerticalContentAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(queryBox, "搜索关键字");
        queryRow.Children.Add(caseSensitive);
        queryRow.Children.Add(queryBox);
        controls.Children.Add(queryRow);

        var buttons = new WrapPanel();
        controls.Children.Add(buttons);
        var status = Label(catalog.Notice);
        controls.Children.Add(status);

        var matchesList = new ListBox { DisplayMemberPath = "Label" };
        System.Windows.Automation.AutomationProperties.SetName(matchesList, "搜索命中结果");
        var previewBox = new TextBox {
            IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        System.Windows.Automation.AutomationProperties.SetName(previewBox, "命中文件预览");
        var split = new Grid();
        split.RowDefinitions.Add(new RowDefinition());
        split.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(previewBox, 1);
        split.Children.Add(matchesList);
        split.Children.Add(previewBox);
        panel.Children.Add(split);

        FileSearchEngine.SearchResult currentResult = null;
        CancellationTokenSource pendingSearch = null;
        CancellationTokenSource pendingPreview = null;
        bool searching = false;
        bool previewing = false;
        bool manualCancel = false;
        Button searchButton = null, cancelButton = null, previewButton = null;
        Func<bool> sessionValid = () => agentTools.TryPresent(session, ToolAccess.ReadOnly, () => { });

        Action cancelSearch = delegate {
            if (pendingSearch == null) return;
            manualCancel = true;
            pendingSearch.Cancel();
            pendingSearch.Dispose();
            pendingSearch = null;
            searching = false;
        };
        Action cancelPreview = delegate {
            if (pendingPreview == null) return;
            pendingPreview.Cancel();
            pendingPreview.Dispose();
            pendingPreview = null;
            previewing = false;
        };
        Action update = delegate {
            var rootSelected = rootPicker.SelectedItem as FileRoots.Root;
            var matchSelected = matchesList.SelectedItem as FileSearchEngine.SearchMatch;
            searchButton.IsEnabled = rootSelected != null && !String.IsNullOrWhiteSpace(queryBox.Text);
            cancelButton.IsEnabled = searching || previewing;
            previewButton.IsEnabled = !searching && !previewing && currentResult != null && matchSelected != null;
        };

        Action runSearch = async delegate {
            var root = rootPicker.SelectedItem as FileRoots.Root;
            if (root == null) { status.Text = "请先选择一个文件根目录。"; update(); return; }
            string normalized, queryError;
            if (!FileSearchEngine.TryNormalizeQuery(queryBox.Text, out normalized, out queryError))
            {
                status.Text = queryError;
                update();
                return;
            }
            cancelPreview();
            cancelSearch();
            manualCancel = false;
            var source = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            pendingSearch = source;
            var token = source.Token;
            var operation = new FileSearchEngine.SearchOperation(root, normalized, caseSensitive.IsChecked == true, token, sessionValid);
            var request = agentTools.BeginRequest(ToolIntent.SearchTextFiles);
            if (request.Catalog.Count == 0)
            {
                cancelSearch();
                currentResult = null;
                matchesList.ItemsSource = null;
                previewBox.Clear();
                status.Text = agentTools.Reject(request).Text;
                update();
                return;
            }
            searching = true;
            currentResult = null;
            matchesList.ItemsSource = null;
            previewBox.Clear();
            status.Text = "正在搜索…";
            update();

            ToolResult result = await agentTools.ExecuteAsync(request, operation.Call());
            if (pendingSearch != source || fileSearchWindow != window || personalityWindow != owner) return;
            bool timedOut = token.IsCancellationRequested && !manualCancel;
            searching = false;
            pendingSearch = null;
            source.Dispose();
            if (token.IsCancellationRequested && !timedOut) return;

            bool shown = false;
            if (timedOut)
            {
                shown = agentTools.TryPresent(request, ToolAccess.ReadOnly, delegate {
                    currentResult = null;
                    matchesList.ItemsSource = null;
                    previewBox.Clear();
                    status.Text = "搜索超时（10 秒上限），请缩小目录或使用更精确的关键字。";
                });
            }
            else
            {
                fileTools.TryPublishSearch(operation, result.Status == ToolStatus.Success, () =>
                    shown = agentTools.TryPresent(request, ToolAccess.ReadOnly, delegate {
                        var searchRes = result as FileSearchEngine.SearchResult;
                        if (searchRes != null && result.Status == ToolStatus.Success)
                        {
                            currentResult = searchRes;
                            matchesList.ItemsSource = searchRes.Matches;
                            status.Text = searchRes.Text;
                        }
                        else
                        {
                            currentResult = null;
                            matchesList.ItemsSource = null;
                            status.Text = result.Text;
                        }
                    }));
            }
            if (!shown)
            {
                currentResult = null;
                matchesList.ItemsSource = null;
                previewBox.Clear();
                status.Text = "根目录或授权已变化，请重新搜索。";
            }
            update();
        };

        Action runPreview = async delegate {
            var match = matchesList.SelectedItem as FileSearchEngine.SearchMatch;
            if (currentResult == null || match == null || searching) return;
            cancelPreview();
            var source = new CancellationTokenSource();
            pendingPreview = source;
            var token = source.Token;
            var operation = currentResult.SelectMatch(match, token, sessionValid);
            if (operation == null) { cancelPreview(); update(); return; }
            var request = agentTools.BeginRequest(ToolIntent.ReadTextFile);
            if (request.Catalog.Count == 0)
            {
                cancelPreview();
                previewBox.Clear();
                status.Text = agentTools.Reject(request).Text;
                update();
                return;
            }
            previewing = true;
            previewBox.Clear();
            status.Text = "正在读取预览…";
            update();

            ToolResult result = await agentTools.ExecuteAsync(request, operation.Call());
            if (pendingPreview != source || fileSearchWindow != window || personalityWindow != owner) return;
            previewing = false;
            pendingPreview = null;
            source.Dispose();
            if (token.IsCancellationRequested) return;

            bool shown = false;
            fileTools.TryPublish(operation, result.Status == ToolStatus.Success, () =>
                shown = agentTools.TryPresent(request, ToolAccess.ReadOnly, delegate {
                    if (result.Status == ToolStatus.Success)
                    {
                        previewBox.Text = result.Text;
                        status.Text = "已预览 " + match.RelativePath + "（命中第 " + match.LineNumber + " 行）";
                    }
                    else
                    {
                        previewBox.Clear();
                        status.Text = result.Text;
                    }
                }));
            if (!shown)
            {
                previewBox.Clear();
                status.Text = "根目录或授权已变化，请重新搜索。";
            }
            update();
        };

        searchButton = FormButton("开始搜索", runSearch);
        cancelButton = FormButton("取消搜索", delegate {
            cancelSearch();
            cancelPreview();
            status.Text = "已取消搜索。";
            update();
        });
        previewButton = FormButton("预览所选文件", runPreview);
        buttons.Children.Add(searchButton);
        buttons.Children.Add(cancelButton);
        buttons.Children.Add(previewButton);

        rootPicker.SelectionChanged += delegate {
            cancelSearch();
            cancelPreview();
            currentResult = null;
            matchesList.ItemsSource = null;
            previewBox.Clear();
            if (rootPicker.SelectedItem != null) status.Text = "已选择根目录，请输入关键字后开始搜索。";
            update();
        };
        queryBox.TextChanged += delegate { update(); };
        queryBox.KeyDown += delegate(object sender, KeyEventArgs args) {
            if (args.Key == Key.Enter && searchButton.IsEnabled)
            {
                args.Handled = true;
                runSearch();
            }
        };
        matchesList.SelectionChanged += delegate {
            cancelPreview();
            previewBox.Clear();
            update();
        };
        matchesList.MouseDoubleClick += delegate(object sender, MouseButtonEventArgs args) {
            if (ItemsControl.ContainerFromElement(matchesList, args.OriginalSource as DependencyObject) != null && previewButton.IsEnabled)
                runPreview();
        };
        window.Closed += delegate { cancelSearch(); cancelPreview(); fileSearchWindow = null; };
        if (catalog.Roots.Length == 1) rootPicker.SelectedIndex = 0;
        fileSearchWindow = window;
        update();
        window.Show();
    }
}
