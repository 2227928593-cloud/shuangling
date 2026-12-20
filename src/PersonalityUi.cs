using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

internal sealed partial class ShuanglingDesktop
{
    private Window personalityWindow;
    private TabControl personalityTabs;
    private TextBlock personalityStatus, activePersonaLabel, focusPreferenceStatus, taskQueryResult;
    private ComboBox profilePicker;
    private TextBox personaName, personaDescription, personaPrompt, personaIdea, socialHistory, noteEditor;
    private ListBox memoryHistory;
    private string noteOwner;
    private Slider initiativeSlider, closenessSlider, humorSlider;
    private CheckBox proactiveOption, chatNotesOption;
    private int editorVersion;
    private bool loadingProfiles;

    private void OpenPersonality()
    {
        if (personalityWindow != null) { personalityWindow.Activate(); return; }
        personalityWindow = new Window {
            Title = "霜铃 · 聊天与助手", Width = 760, Height = 700, MinWidth = 540, MinHeight = 440,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Background = new SolidColorBrush(Color.FromRgb(247, 243, 251))
        };
        StylePetWindow(personalityWindow);
        var shell = new DockPanel { Margin = new Thickness(14) };
        var status = new StackPanel();
        status.Children.Add(personalityStatus = Label(""));
        taskQueryResult = Label("");
        taskQueryResult.Padding = new Thickness(12, 9, 12, 9);
        taskQueryResult.Background = SystemColors.ControlBrush;
        taskQueryResult.Foreground = SystemColors.ControlTextBrush;
        System.Windows.Automation.AutomationProperties.SetName(taskQueryResult, "本地执行结果");
        taskQueryResult.Visibility = Visibility.Collapsed;
        var results = Scroll(taskQueryResult);
        results.MaxHeight = 145;
        status.Children.Add(results);
        DockPanel.SetDock(status, Dock.Bottom);
        shell.Children.Add(status);
        BuildWorkspace(shell);
        personalityWindow.Content = shell;
        personalityWindow.Closed += delegate {
            EndFocusTaskQuery();
            InvalidateLocalApp();
            editorVersion++;
            weatherLookupVersion++;
            startupSettings = quietOption = captureHotkeyOption = null;
            startupTarget = weatherStatus = null;
            chatPanel = memoryPanel = null;
            chatInput = agentInput = null;
            screenButton = executeButton = null;
            assistantTabs = settingsTabs = null;
            personalityWindow = null; personalityTabs = null;
            personalityStatus = null; activePersonaLabel = focusPreferenceStatus = null;
            identities.AllowChatNotes = false;
            identities.AllowPythonNotes = false;
            OutboundPolicy.Invalidate();
            if (taskManager.Current != null) taskManager.Current.Cancellation.Cancel();
            socialHistory = noteEditor = null;
            memoryHistory = recoveryList = null;
            noteOwner = null;
            taskQueryResult = null;
            proactiveOption = null;
            desktopScreenshotOption = null;
            pythonPlannerOption = pythonMemoryOption = nativeToolsOption = null;
            autoControlOption = null;
            autonomousWatchOption = null;
            stopAgentButton = emergencyToggle = null;
            chatNotesOption = null;
            autonomousBanner = null;
            autonomousBannerText = null;
            scheduledTaskList = null;
            workflowList = null;
            runHistory = null;
        };
        personalityWindow.Show();
        RefreshSocialHistory();
    }

    private static ScrollViewer Scroll(object child)
    {
        return new ScrollViewer { Content = child, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private static TextBox SocialBox(int limit, double height = 0)
    {
        var field = new TextBox { MaxLength = limit, Margin = new Thickness(0, 2, 0, 5), Padding = new Thickness(5), TextWrapping = TextWrapping.Wrap };
        if (height > 0) { field.AcceptsReturn = true; field.Height = height; field.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; }
        return field;
    }

    private static Slider SliderRow(Panel panel, string name, int min, int max, int value)
    {
        var label = Label(name + "  " + value);
        var slider = new Slider { Minimum = min, Maximum = max, Value = value, TickFrequency = 1, IsSnapToTickEnabled = true };
        slider.ValueChanged += delegate { label.Text = name + "  " + (int)slider.Value; };
        panel.Children.Add(label);
        panel.Children.Add(slider);
        return slider;
    }

    private FrameworkElement ProfileEditor()
    {
        var panel = FormPanel();
        profilePicker = new ComboBox { DisplayMemberPath = "Name", Margin = new Thickness(0, 4, 0, 3) };
        profilePicker.SelectionChanged += delegate {
            if (loadingProfiles) return;
            editorVersion++;
            WriteDraft(profilePicker.SelectedItem as PetPersona ?? new PetPersona());
        };
        panel.Children.Add(Label("人格预设和自定义角色"));
        panel.Children.Add(profilePicker);
        var folder = new WrapPanel();
        folder.Children.Add(FormButton("切换到选中人格", delegate {
            var chosen = profilePicker.SelectedItem as PetPersona;
            if (chosen == null) { SocialStatus("先保存这个草稿。"); return; }
            identities.Data.Active = chosen.Id; ChangePersonality(); SavePersonality();
            RefreshSocialHistory(); SocialStatus("当前人格已切换为「" + chosen.Name + "」。");
        }));
        folder.Children.Add(FormButton("新建草稿", delegate { profilePicker.SelectedIndex = -1; editorVersion++; WriteDraft(new PetPersona()); }));
        folder.Children.Add(FormButton("保存", SaveDraft));
        folder.Children.Add(FormButton("删除", DeleteProfile));
        folder.Children.Add(FormButton("导入 JSON", ImportPersona));
        folder.Children.Add(FormButton("导出 JSON", ExportPersona));
        panel.Children.Add(folder);
        panel.Children.Add(Label("编辑预设后保存，会创建一个可独立切换的自定义人格。"));
        panel.Children.Add(Label("名称"));
        panel.Children.Add(personaName = SocialBox(40));
        panel.Children.Add(Label("角色简介"));
        panel.Children.Add(personaDescription = SocialBox(500, 49));
        panel.Children.Add(Label("System Prompt"));
        panel.Children.Add(personaPrompt = SocialBox(5000, 114));
        initiativeSlider = SliderRow(panel, "主动程度", 0, 100, 50);
        closenessSlider = SliderRow(panel, "亲密表达", 0, 100, 50);
        humorSlider = SliderRow(panel, "幽默程度", 0, 100, 50);
        panel.Children.Add(FormButton("预览一句话和动作", PreviewPersona));
        panel.Children.Add(Label("用自然语言描述角色，让已配置的模型生成人格草稿。"));
        panel.Children.Add(personaIdea = SocialBox(1500, 63));
        panel.Children.Add(FormButton("AI 生成草稿", GeneratePersona));
        ReloadProfiles(identities.Active.Id);
        return panel;
    }

    private PetPersona ReadDraft()
    {
        var draft = new PetPersona { Name = personaName.Text, Description = personaDescription.Text, Prompt = personaPrompt.Text,
            Initiative = (int)initiativeSlider.Value, Closeness = (int)closenessSlider.Value, Humor = (int)humorSlider.Value };
        draft.Normalize();
        return draft;
    }

    private void WriteDraft(PetPersona draft)
    {
        if (personaName == null || humorSlider == null) return;
        personaName.Text = draft.Name ?? ""; personaDescription.Text = draft.Description ?? ""; personaPrompt.Text = draft.Prompt ?? "";
        initiativeSlider.Value = draft.Initiative; closenessSlider.Value = draft.Closeness; humorSlider.Value = draft.Humor;
    }

    private void ReloadProfiles(string id)
    {
        loadingProfiles = true;
        profilePicker.ItemsSource = identities.Profiles.ToArray();
        profilePicker.SelectedItem = profilePicker.Items.Cast<PetPersona>().FirstOrDefault(p => p.Id == id);
        loadingProfiles = false;
        WriteDraft(profilePicker.SelectedItem as PetPersona ?? new PetPersona());
    }

    private void SaveDraft()
    {
        try
        {
            var draft = ReadDraft();
            if (draft.Prompt.Length == 0) { SocialStatus("请填写 System Prompt。"); return; }
            var previous = profilePicker.SelectedItem as PetPersona;
            var saved = identities.SaveProfile(draft, previous == null ? null : previous.Id);
            editorVersion++;
            if (identities.Active.Id == saved.Id) ChangePersonality();
            ReloadProfiles(saved.Id);
            if (SavePersonality()) SocialStatus("人格已保存。点击「切换到选中人格」即可使用。");
        }
        catch (Exception error) { identities.Log("profile", error.GetType().Name); SocialStatus("保存失败，请检查人格数量和输入。"); }
    }

    private void DeleteProfile()
    {
        var chosen = profilePicker.SelectedItem as PetPersona;
        if (chosen == null || chosen.Id.StartsWith("preset-")) { SocialStatus("只能删除自定义人格。"); return; }
        if (MessageBox.Show(personalityWindow, "删除这个人格及其本地对话和记忆？", "删除人格", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        if (!identities.Delete(chosen.Id)) return;
        ChangePersonality(); ReloadProfiles(identities.Active.Id); RefreshSocialHistory();
        if (SavePersonality()) SocialStatus("人格已删除。");
    }

    private void ImportPersona()
    {
        var dialog = new OpenFileDialog { Filter = "人格 JSON (*.json)|*.json", CheckFileExists = true };
        if (dialog.ShowDialog(personalityWindow) != true) return;
        try { var value = identities.Import(dialog.FileName); editorVersion++; ReloadProfiles(value.Id); if (SavePersonality()) SocialStatus("已作为新人格导入。"); }
        catch (Exception error) { identities.Log("import", error.GetType().Name); SocialStatus("导入失败，请确认文件是有效的人格 JSON。"); }
    }

    private void ExportPersona()
    {
        var dialog = new SaveFileDialog { Filter = "人格 JSON (*.json)|*.json", FileName = "personality-profile.json", AddExtension = true };
        if (dialog.ShowDialog(personalityWindow) != true) return;
        try { identities.Export(dialog.FileName, ReadDraft()); SocialStatus("已导出人格设定。"); }
        catch (Exception error) { identities.Log("export", error.GetType().Name); SocialStatus("无法写入导出文件。"); }
    }

    private bool generatingPersona;
    private async void PreviewPersona()
    {
        var draft = ReadDraft();
        var chosen = profilePicker.SelectedItem as PetPersona;
        if (chosen != null && chosen.Id.StartsWith("preset-") && draft.Prompt == chosen.Prompt) draft.Id = chosen.Id;
        var context = SocialContext();
        var memory = new PersonaMemory();
        memory.AddTurn("user", "用一句话让我感受一下你的语气。", DateTime.UtcNow);
        int revision = editorVersion;
        try
        {
            PersonaReply sample;
            using (var request = new CancellationTokenSource(TimeSpan.FromSeconds(25)))
                sample = PersonaModel.Configured(identities.Data)
                    ? await personaModel.PreviewAsync(identities.Data, draft, request.Token)
                    : LocalReply(draft, memory, context, "timer-1", true);
            if (revision != editorVersion || personalityWindow == null) return;
            if (String.IsNullOrWhiteSpace(sample.Text)) { SocialStatus("这次预览没有收到对白。"); return; }
            SocialRender(sample, false);
            SocialStatus("预览 · " + sample.Text);
        }
        catch (OutboundDenied) { SocialStatus("本地数据政策已阻止请求。"); }
        catch (Exception) { identities.Log("preview", "request_failed"); SocialStatus("预览失败，请检查模型配置。"); }
    }
    private async void GeneratePersona()
    {
        string idea = personaIdea.Text.Trim();
        if (idea.Length == 0 || generatingPersona) return;
        if (!PersonaModel.Configured(identities.Data)) { SocialStatus("请先保存模型服务地址和模型名。"); return; }
        generatingPersona = true;
        int revision = editorVersion;
        SocialStatus("正在生成角色草稿…");
        try
        {
            using (var request = new CancellationTokenSource(TimeSpan.FromSeconds(25)))
            {
                var result = await personaModel.GenerateAsync(identities.Data, idea, request.Token);
                if (revision != editorVersion || personalityWindow == null) return;
                profilePicker.SelectedIndex = -1;
                WriteDraft(result);
                SocialStatus("草稿生成完成，可继续编辑后保存。");
            }
        }
        catch (OutboundDenied) { SocialStatus("本地数据政策已阻止请求。"); }
        catch (Exception) { identities.Log("generate", "request_failed"); SocialStatus("生成失败，请核对模型配置或稍后重试。"); }
        finally { generatingPersona = false; }
    }

    private FrameworkElement ChatEditor()
    {
        var editor = new DockPanel();
        var header = new StackPanel { Margin = new Thickness(16, 12, 16, 0) };
        header.Children.Add(activePersonaLabel = Label(""));
        activePersonaLabel.FontSize = 19;
        activePersonaLabel.FontWeight = FontWeights.SemiBold;
        header.Children.Add(Label("发消息、查任务，或让霜铃打开一个预设应用。"));
        memoryPanel = new StackPanel { Margin = new Thickness(8, 5, 8, 8) };
        memoryPanel.Children.Add(focusPreferenceStatus = Label(""));
        var preferenceControls = new WrapPanel();
        preferenceControls.Children.Add(FormButton("询问", delegate { SetFocusNextStepPreference(true); }));
        preferenceControls.Children.Add(FormButton("不询问", delegate { SetFocusNextStepPreference(false); }));
        preferenceControls.Children.Add(FormButton("删除偏好", delegate { SetFocusNextStepPreference(null); }));
        memoryPanel.Children.Add(preferenceControls);
        DockPanel.SetDock(header, Dock.Top);
        editor.Children.Add(header);

        var panel = chatPanel = FormPanel();
        panel.Children.Add(socialHistory = SocialBox(0, 138));
        socialHistory.IsReadOnly = true;
        socialHistory.Padding = new Thickness(9);
        var history = socialHistory;
        personalityWindow.SizeChanged += delegate(object sender, SizeChangedEventArgs e) {
            history.Height = Math.Max(100, e.NewSize.Height - 470);
        };
        System.Windows.Automation.AutomationProperties.SetName(socialHistory, "对话记录");
        var input = chatInput = SocialBox(1000, 64);
        input.Padding = new Thickness(9);
        System.Windows.Automation.AutomationProperties.SetName(input, "输入消息或指令");
        System.Windows.Automation.AutomationProperties.SetHelpText(input, "例如：开始专注。输入后用 Tab 前往发送按钮。");
        panel.Children.Add(input);
        var controls = new WrapPanel();
        controls.Children.Add(FormButton("发送", delegate {
            if (socialRequest != null) { SocialStatus("她还在想上一条消息。"); return; }
            string value = input.Text.Trim();
            if (value.Length == 0) return;
            if (FocusTaskRun.Matches(value))
            {
                input.Clear();
                QueryFocusTasks(value);
                return;
            }
            if (HandleDesktopIntent(value) || HandleFileIntent(value) || HandleLaunchIntent(value))
            {
                input.Clear();
                return;
            }
            if (TodayTaskQuery.Matches(value))
            {
                input.Clear();
                QueryReadTool(ToolIntent.TodayTasks);
                return;
            }
            if (CompleteTodoTool.Matches(value))
            {
                RequestTodoChange(ToolIntent.CompleteTodo);
                input.Clear();
                return;
            }
            if (UpdateTodoTool.Matches(value))
            {
                RequestTodoChange(ToolIntent.UpdateTodo);
                input.Clear();
                return;
            }
            if (TodoListQuery.Matches(value))
            {
                input.Clear();
                QueryReadTool(ToolIntent.ListTodos);
                return;
            }
            if (StartFocusTool.Matches(value))
            {
                input.Clear();
                RequestStartFocus();
                return;
            }
            if (FocusStatusQuery.Matches(value))
            {
                input.Clear();
                QueryReadTool(ToolIntent.GetFocusStatus);
                return;
            }
            string title;
            if (TodoTool.TryReadIntent(value, out title))
            {
                RequestTodo(title, delegate { if (input.Text.Trim() == value) input.Clear(); });
                return;
            }
            var profile = identities.Active;
            identities.MemoryFor(profile.Id).AddTurn("user", value, DateTime.UtcNow);
            input.Clear(); SavePersonality(); RefreshSocialHistory();
            RunSocial(profile, SocialContext(), null, false);
        }));
        var more = new WrapPanel();
        more.Children.Add(FormButton("略过这次", delegate {
            foreach (var memory in identities.Data.Memory.Values.Where(m => m != null)) memory.AwaitingReply = false;
            ResetProactive(); SavePersonality(); RefreshSocialHistory(); SocialStatus("已略过待回复的主动消息。");
        }));
        controls.Children.Add(FormButton("查询今日任务", delegate { QueryReadTool(ToolIntent.TodayTasks); }));
        controls.Children.Add(FormButton("专注状态", delegate { QueryReadTool(ToolIntent.GetFocusStatus); }));
        controls.Children.Add(FormButton("添加明日待办", delegate { RequestTodo("", null, false); }));
        more.Children.Add(FormButton("打开应用…", delegate { RequestLaunch(ToolIntent.OpenApp); }));
        more.Children.Add(FormButton("搜索白名单文件…", RequestFileSearch));
        more.Children.Add(FormButton("切到已打开的应用", RequestAppWindowSwitch));
        more.Children.Add(FormButton("最大化已打开的应用窗口", RequestAppWindowMaximize));
        more.Children.Add(FormButton("查看屏幕…", delegate { Navigate(Page.Execute); screenButton.Focus(); }));
        more.Children.Add(FormButton("AI 助手", () => Navigate(Page.Execute)));
        more.Children.Add(FormButton("管理记忆", () => Navigate(Page.Persona)));
        foreach (Button action in controls.Children) action.MinHeight = 34;
        var send = (Button)controls.Children[0];
        send.FontWeight = FontWeights.SemiBold;
        send.MinWidth = 68;
        Accent(send);
        panel.Children.Add(controls);
        panel.Children.Add(new Expander { Header = "更多操作", Content = more, Margin = new Thickness(0,8,0,0) });
        editor.Children.Add(Scroll(panel));
        return editor;
    }

    private void AddExecutionOptions(StackPanel panel, StackPanel advanced)
    {
        panel.Children.Add(Label("桌面权限 · 读屏和自主任务可向已配置的模型发送窗口、控件与操作摘要。"));
        advanced.Children.Add(pythonPlannerOption = Option("实验 · 让 Python 规划手动自主任务（仅本窗口，关闭即恢复 C#）", false, delegate(bool enabled) {
            nativeToolsOption.IsEnabled = pythonMemoryOption.IsEnabled = enabled;
            if (!enabled)
            {
                if (pythonMemoryOption.IsChecked == true && runningSession != null && socialRequest != null) socialRequest.Cancel();
                pythonMemoryOption.IsChecked = false;
                identities.AllowPythonNotes = false;
            }
            SocialStatus(enabled ? "下一次手动自主任务使用 Python，仍由 C# 检查权限和执行。" : "下一次自主任务使用 C#。");
        }));
        advanced.Children.Add(nativeToolsOption = Option("Python · 使用模型原生工具调用（需服务支持 tools）", false, delegate(bool v) { }));
        advanced.Children.Add(pythonMemoryOption = Option("Python · 允许每步向模型发送最多两条相关的当前人格笔记", false, delegate(bool v) {
            identities.AllowPythonNotes = v;
            OutboundPolicy.Invalidate();
            if (!v && socialRequest != null) socialRequest.Cancel();
        }));
        pythonMemoryOption.Checked += delegate { identities.AllowPythonNotes = true; };
        pythonMemoryOption.Unchecked += delegate { identities.AllowPythonNotes = false; };
        nativeToolsOption.IsEnabled = pythonMemoryOption.IsEnabled = false;
        panel.Children.Add(desktopScreenshotOption = Option("读取桌面/执行任务时附带屏幕截图（供视觉模型分析）", identities.Data.DesktopScreenshot, delegate(bool v) {
            if (v && MessageBox.Show(personalityWindow,
                "手动或定时读屏、执行自主任务时，屏幕截图会随窗口和控件摘要发送到已配置的模型服务，可能包含私人信息。关闭截图后仍会发送文字摘要。允许附带截图吗？",
                "截图出网授权", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                desktopScreenshotOption.IsChecked = false;
                return;
            }
            identities.Data.DesktopScreenshot = v;
            OutboundPolicy.Invalidate();
            if (!v && socialRequest != null) socialRequest.Cancel();
            if (!SavePersonality() && v) desktopScreenshotOption.IsChecked = identities.Data.DesktopScreenshot = false;
        }));
        panel.Children.Add(autoControlOption = Option("常规操作免逐次确认（高风险仍弹窗，" + StopHint + "）", identities.Data.AutoControl, delegate(bool v) {
            identities.Data.AutoControl = v;
            if (!v && socialRequest != null) socialRequest.Cancel();
            if (!SavePersonality())
            {
                if (v) autoControlOption.IsChecked = identities.Data.AutoControl = false;
                return;
            }
            SocialStatus(v ? "已开启自主控电脑模式（高风险操作仍需确认，" + StopHint + "）。" : "已切回逐次确认模式。");
        }));
        panel.Children.Add(autonomousWatchOption = Option("主动检查桌面状态（发现报错窗口或久坐时主动提醒）", identities.Data.AutonomousWatch, delegate(bool v) {
            identities.Data.AutonomousWatch = v;
            if (!v) ClearAutonomousSuggestion();
            autonomousWatcher.Reset();
            nextAutonomousWatchTick = 0;
            if (!SavePersonality())
            {
                if (v) autonomousWatchOption.IsChecked = identities.Data.AutonomousWatch = false;
                return;
            }
            SocialStatus(v ? "已主动检查桌面状态（每 30 秒轻量检查窗口状态）。" : "已关闭桌面自主巡检。");
        }));
    }

    private void AddMemorySettings()
    {
        memoryPanel.Children.Add(Label("普通聊天会发送当前人格设定与最近 8 条对话（每条截断 400 字）。手动笔记仅归当前人格且须勾选才出网；删除笔记或清空对话无法撤回已发送内容，也不会清理任务库、运行日志和审计日志。"));
        memoryPanel.Children.Add(chatNotesOption = Option("允许普通聊天发送当前人格最近 6 条笔记（仅本窗口）", false, delegate(bool enabled) {
            identities.AllowChatNotes = enabled;
            OutboundPolicy.Invalidate();
            if (!enabled && socialRequest != null) socialRequest.Cancel();
        }));
        memoryPanel.Children.Add(memoryHistory = new ListBox { Height = 95 });
        System.Windows.Automation.AutomationProperties.SetName(memoryHistory, "当前人格的本地记忆");
        memoryPanel.Children.Add(noteEditor = SocialBox(350));
        System.Windows.Automation.AutomationProperties.SetName(noteEditor, "输入要记住的内容");
        memoryHistory.SelectionChanged += delegate {
            if (memoryHistory != null && memoryHistory.SelectedItem != null)
                noteEditor.Text = (string)memoryHistory.SelectedItem;
        };
        var noteActions = new WrapPanel();
        noteActions.Children.Add(FormButton("添加记忆", delegate { EditNote("add"); }));
        noteActions.Children.Add(FormButton("保存修改", delegate { EditNote("edit"); }));
        noteActions.Children.Add(FormButton("删除所选", delegate { EditNote("delete"); }));
        memoryPanel.Children.Add(noteActions);
        var historyActions = new WrapPanel();
        historyActions.Children.Add(FormButton("清空对话历史", delegate { ClearChatHistory(true); }));
        memoryPanel.Children.Add(historyActions);
    }

    private void OpenAppFromStudy()
    {
        Navigate(Page.Chat);
        RequestLaunch(ToolIntent.OpenApp);
    }

    private void ShowTaskResult(string message)
    {
        focusTaskVisible = false;
        localAppReceiptOwner = null;
        if (taskQueryResult == null) return;
        taskQueryResult.Text = message;
        taskQueryResult.Visibility = Visibility.Visible;
        taskQueryResult.BringIntoView(new Rect(0, 0, 1, 1));
    }

    private void SetFocusNextStepPreference(bool? value)
    {
        var memory = identities.MemoryFor(identities.Active.Id);
        bool? previous = memory.AskToRecordNextStep;
        memory.AskToRecordNextStep = value;
        if (SavePersonality())
            SocialStatus(value.HasValue ? "当前人格的本地偏好已保存。" : "已删除偏好，恢复默认。");
        else
            memory.AskToRecordNextStep = previous;
        RefreshSocialHistory();
    }

    private void EditNote(string action)
    {
        if (socialRequest != null || noteOwner != identities.Active.Id) { SocialStatus("请等当前任务结束再编辑。"); return; }
        var notes = identities.MemoryFor(noteOwner).Notes;
        int index = memoryHistory.SelectedIndex;
        string value = noteEditor.Text.Trim();
        if (action != "add" && (index < 0 || index >= notes.Count || notes[index] != (string)memoryHistory.SelectedItem))
        { SocialStatus("请先选择笔记。"); return; }
        if (action != "delete" && (value.Length == 0 || notes.Contains(value)))
        { SocialStatus("请填写新的笔记内容。"); return; }
        if (action == "add" && notes.Count >= 24) { SocialStatus("最多 24 条，请先删除旧笔记。"); return; }
        var old = notes.ToArray();
        if (action == "delete")
        {
            if (MessageBox.Show(personalityWindow, "删除选中的笔记？", "本地记忆", MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (socialRequest != null || noteOwner != identities.Active.Id || notes != identities.MemoryFor(noteOwner).Notes ||
                index >= notes.Count || notes[index] != old[index]) return;
            notes.RemoveAt(index);
        }
        else if (action == "edit") notes[index] = value;
        else notes.Add(value);
        OutboundPolicy.Invalidate();
        if (!SavePersonality()) { notes.Clear(); notes.AddRange(old); return; }
        noteEditor.Clear();
        RefreshSocialHistory();
        SocialStatus("本地记忆已更新。");
    }

    private void ClearChatHistory(bool confirm = true)
    {
        if (socialRequest != null || noteOwner != identities.Active.Id) { SocialStatus("请等当前任务结束再编辑。"); return; }
        var memory = identities.MemoryFor(noteOwner);
        if (memory.Turns.Count == 0 && memory.Topics.Count == 0 && !memory.AwaitingReply)
        { SocialStatus("当前人格暂无对话历史。"); return; }
        if (confirm && MessageBox.Show(personalityWindow, "清空当前人格的对话历史？\n不会删除手动笔记与本地偏好，也无法撤回已发送内容。", "清空对话历史",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (socialRequest != null || noteOwner != identities.Active.Id || memory != identities.MemoryFor(noteOwner)) return;
        var oldTurns = memory.Turns.ToArray();
        var oldTopics = memory.Topics.ToArray();
        bool oldAwaiting = memory.AwaitingReply;
        memory.Turns.Clear();
        memory.Topics.Clear();
        memory.AwaitingReply = false;
        OutboundPolicy.Invalidate();
        if (!SavePersonality())
        {
            memory.Turns.Clear();
            memory.Turns.AddRange(oldTurns);
            memory.Topics.Clear();
            memory.Topics.AddRange(oldTopics);
            memory.AwaitingReply = oldAwaiting;
            return;
        }
        RefreshSocialHistory();
        SocialStatus("已清空当前人格对话历史。");
    }

    private void RefreshSocialHistory()
    {
        if (activePersonaLabel == null) return;
        var profile = identities.Active;
        var memory = identities.MemoryFor(profile.Id);
        activePersonaLabel.Text = "正在对话 · " + profile.Name + (memory.AwaitingReply ? "（等你回应）" : "");
        socialHistory.Text = memory.Turns.Count == 0 ? "还没有对话。试试「开始专注」，或用下方的快捷操作。" :
            String.Join("\n\n", memory.Turns.Select(t => (t.Role == "user" ? "你" : profile.Name) + "  " + t.Text));
        socialHistory.ScrollToEnd();
        if (noteOwner != profile.Id)
        {
            noteEditor.Clear();
            noteOwner = profile.Id;
            if (recoveryList != null) recoveryList.ItemsSource = null;
            identities.AllowChatNotes = false;
            identities.AllowPythonNotes = false;
            if (chatNotesOption != null) chatNotesOption.IsChecked = false;
            if (pythonMemoryOption != null) pythonMemoryOption.IsChecked = false;
        }
        memoryHistory.ItemsSource = memory.Notes.ToArray();
        bool? ask = memory.AskToRecordNextStep;
        focusPreferenceStatus.Text = "专注结束后询问是否记录下一步（仅本地） · " +
            (ask.HasValue ? (ask.Value ? "询问" : "不询问") : "默认（不询问）");
    }

    private void SocialSettings(StackPanel panel, StackPanel modelPanel)
    {
        var settings = identities.Data;
        panel.Children.Add(proactiveOption = Option("允许主动聊天", settings.Proactive, SetProactive));
        panel.Children.Add(Option("对话勿扰 · 暂停主动消息、巡检和定时触发", settings.Quiet, delegate(bool v) { settings.Quiet = v; ChangePersonality(); SavePersonality(); }));
        panel.Children.Add(Option("随机定时", settings.Timer, delegate(bool v) { settings.Timer = v; OutboundPolicy.Invalidate(); ResetProactive(); SavePersonality(); }));
        panel.Children.Add(Option("事件提示（切换应用类别、回到电脑或完成专注）", settings.Events, delegate(bool v) { settings.Events = v; OutboundPolicy.Invalidate(); ResetProactive(); SavePersonality(); }));
        panel.Children.Add(Option("智能判断（本地筛选，可用模型进一步判断）", settings.Smart, delegate(bool v) { settings.Smart = v; OutboundPolicy.Invalidate(); ResetProactive(); SavePersonality(); }));
        var frequency = SliderRow(panel, "平均间隔（分钟）", PersonalityData.MinimumFrequency, 180, settings.Frequency);
        var cooldown = SliderRow(panel, "最短冷却（分钟）", PersonalityData.MinimumCooldown, 180, settings.Cooldown);
        panel.Children.Add(FormButton("保存频率和冷却", delegate {
            settings.Frequency = (int)frequency.Value; settings.Cooldown = (int)cooldown.Value; ChangePersonality(); SavePersonality(); SocialStatus("互动设置已保存。");
        }));
        modelPanel.Children.Add(Label("模型配置 · 留空使用本地对白"));
        modelPanel.Children.Add(Label("完整 Chat Completions 地址，例如 https://api.openai.com/v1/chat/completions"));
        var endpoint = SocialBox(500); endpoint.Text = settings.Endpoint ?? ""; modelPanel.Children.Add(endpoint);
        modelPanel.Children.Add(Label("模型名"));
        var model = SocialBox(120); model.Text = settings.Model ?? ""; modelPanel.Children.Add(model);
        modelPanel.Children.Add(Label("密钥从 Windows 环境变量 SHUANGLING_API_KEY 读取。普通联网聊天会发送当前人格设定、最近 8 条对话。仅在授权后附带最近 6 条显式笔记。主动对话仅发送固定触发码。"));
        modelPanel.Children.Add(FormButton("保存模型配置", delegate {
            string proposed = endpoint.Text.Trim();
            string tag = model.Text.Trim();
            try
            {
                if (proposed.Length != 0 || tag.Length != 0)
                {
                    proposed = PersonaModel.Endpoint(proposed).AbsoluteUri;
                    if (tag.Length == 0) throw new ArgumentException("请填写模型名。");
                }
                settings.Endpoint = proposed; settings.Model = tag;
                ChangePersonality();
                if (SavePersonality()) SocialStatus(proposed.Length == 0 ? "已切换到本地对白。" : "模型配置已保存。");
            }
            catch (ArgumentException error) { SocialStatus(error.Message); }
        }));
    }

    private void SetProactive(bool enabled)
    {
        identities.Data.Proactive = enabled;
        if (proactiveOption != null) proactiveOption.IsChecked = enabled;
        ChangePersonality(); SavePersonality();
        SocialStatus(enabled ? "主动对话已开启。" : "主动对话已关闭。");
    }

    private void SocialStatus(string message)
    {
        if (personalityStatus != null) personalityStatus.Text = message;
    }
}
