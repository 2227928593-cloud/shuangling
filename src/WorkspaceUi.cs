using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Markup;

internal sealed partial class ShuanglingDesktop
{
    private enum Page { Chat, Assistant, Settings, Execute, Workflows, Schedule, History, Recovery,
        General, Appearance, Persona, Voice, Model, Privacy, Advanced }
    private TabControl assistantTabs, settingsTabs;
    private StackPanel chatPanel, memoryPanel;
    private TextBox chatInput, agentInput;
    private Button executeButton, screenButton;
    private CheckBox quietOption;
    private TextBlock startupTarget;

    private static void RestoreWindow(Window window)
    {
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    private static TextBlock Heading(string title)
    {
        var heading = Label(title);
        heading.FontSize = 19;
        heading.FontWeight = FontWeights.SemiBold;
        heading.Margin = new Thickness(0,10,0,10);
        return heading;
    }

    private static void Accent(Button button)
    {
        if (SystemParameters.HighContrast) return;
        button.Background = new SolidColorBrush(Color.FromRgb(105,73,152));
        button.Foreground = Brushes.White;
        button.FontWeight = FontWeights.SemiBold;
        button.Padding = new Thickness(16,6,16,6);
    }

    private static void StylePetWindow(Window window)
    {
        window.FontFamily = new FontFamily("Microsoft YaHei UI");
        window.FontSize = 14;
        window.UseLayoutRounding = true;
        window.MaxHeight = SystemParameters.WorkArea.Height;
        window.MaxWidth = SystemParameters.WorkArea.Width;
        window.MinWidth = Math.Min(window.MinWidth, window.MaxWidth);
        window.MinHeight = Math.Min(window.MinHeight, window.MaxHeight);
        window.Background = SystemColors.WindowBrush;
        if (SystemParameters.HighContrast) return;
        window.Background = new SolidColorBrush(Color.FromRgb(248,247,252));
        window.Foreground = new SolidColorBrush(Color.FromRgb(41,38,53));
        window.Resources = (ResourceDictionary)XamlReader.Parse(@"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
 xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
 <Style TargetType='TabControl'>
  <Setter Property='Background' Value='White'/><Setter Property='BorderThickness' Value='0'/>
 </Style>
 <Style TargetType='TabItem'>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='TabItem'>
   <Border x:Name='tile' CornerRadius='8' Background='Transparent' Padding='14,10' Margin='2,2'>
    <ContentPresenter x:Name='caption' ContentSource='Header' VerticalAlignment='Center'/>
   </Border>
   <ControlTemplate.Triggers>
    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='tile' Property='Background' Value='#F2EFF8'/></Trigger>
    <Trigger Property='IsSelected' Value='True'>
     <Setter TargetName='tile' Property='Background' Value='#E9DFF9'/>
     <Setter TargetName='caption' Property='TextElement.Foreground' Value='#503378'/><Setter TargetName='caption' Property='TextElement.FontWeight' Value='SemiBold'/>
    </Trigger>
   </ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style TargetType='Button'>
  <Setter Property='Background' Value='#F3F0FA'/><Setter Property='Foreground' Value='#483363'/>
  <Setter Property='MinHeight' Value='34'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'>
   <Border x:Name='body' Background='{TemplateBinding Background}' CornerRadius='8' Padding='{TemplateBinding Padding}'>
    <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' RecognizesAccessKey='True'/>
   </Border>
   <ControlTemplate.Triggers>
    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='body' Property='Opacity' Value='0.78'/></Trigger>
    <Trigger Property='IsPressed' Value='True'><Setter TargetName='body' Property='Opacity' Value='0.60'/></Trigger>
    <Trigger Property='IsEnabled' Value='False'><Setter TargetName='body' Property='Opacity' Value='0.45'/></Trigger>
   </ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style TargetType='TextBox'>
  <Setter Property='BorderBrush' Value='#D9D4E6'/><Setter Property='CaretBrush' Value='#5D3B8C'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='TextBox'>
   <Border x:Name='box' CornerRadius='8' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1'>
    <ScrollViewer x:Name='PART_ContentHost' Focusable='False'/>
   </Border>
   <ControlTemplate.Triggers>
    <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='box' Property='BorderBrush' Value='#8064AF'/></Trigger>
    <Trigger Property='IsReadOnly' Value='True'><Setter TargetName='box' Property='Background' Value='#F8F7FC'/></Trigger>
   </ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style TargetType='ProgressBar'><Setter Property='Foreground' Value='#8064AF'/></Style>
</ResourceDictionary>");
    }

    private static TabItem AddPage(TabControl tabs, object id, string title, FrameworkElement content)
    {
        var page = new TabItem { Tag = id, Header = title, Content = content };
        tabs.Items.Add(page);
        return page;
    }

    private static void SelectPage(TabControl tabs, object id)
    {
        tabs.SelectedItem = tabs.Items.Cast<TabItem>().Single(t => Equals(t.Tag, id));
    }

    private void Navigate(Page page)
    {
        OpenPersonality();
        RestoreWindow(personalityWindow);
        if (page == Page.Chat)
        {
            SelectPage(personalityTabs, page);
            personalityWindow.UpdateLayout();
            chatInput.Focus();
            return;
        }
        bool assistant = assistantTabs.Items.Cast<TabItem>().Any(t => Equals(t.Tag, page));
        SelectPage(personalityTabs, assistant ? Page.Assistant : Page.Settings);
        SelectPage(assistant ? assistantTabs : settingsTabs, page);
        personalityWindow.UpdateLayout();
        if (page == Page.Execute) agentInput.Focus();
    }

    private static StackPanel Section(TabControl tabs, Page id, string text)
    {
        var panel = FormPanel();
        panel.Children.Add(Heading(text));
        AddPage(tabs, id, text, Scroll(panel));
        return panel;
    }

    private void BuildWorkspace(DockPanel shell)
    {
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        stopAgentButton = FormButton("停止执行", StopAgentTask);
        stopAgentButton.IsEnabled = socialRequest != null;
        emergencyToggle = FormButton(taskManager.Halted ? "恢复调度" : "全部急停", () => SetEmergencyStop(!taskManager.Halted));
        if (!SystemParameters.HighContrast) emergencyToggle.Foreground = Brushes.Firebrick;
        stopAgentButton.ToolTip = "只取消当前请求，不影响之后的任务。";
        emergencyToggle.ToolTip = "中止当前操作并暂停后续调度。恢复时不会重放取消的任务。";
        actions.Children.Add(stopAgentButton);
        actions.Children.Add(emergencyToggle);
        var bar = new DockPanel { Margin = new Thickness(4,0,0,8) };
        DockPanel.SetDock(actions, Dock.Right);
        bar.Children.Add(actions);
        var brand = Heading("霜铃");
        brand.Margin = new Thickness(8,4,0,4);
        bar.Children.Add(brand);
        DockPanel.SetDock(bar, Dock.Top);
        shell.Children.Add(bar);
        personalityTabs = new TabControl();
        shell.Children.Add(personalityTabs);
        assistantTabs = new TabControl { TabStripPlacement = Dock.Left };
        settingsTabs = new TabControl { TabStripPlacement = Dock.Left };
        AddPage(personalityTabs, Page.Chat, "和我聊天", ChatEditor());
        var assistant = AddPage(personalityTabs, Page.Assistant, "AI 助手", assistantTabs);
        Action updateActions = delegate {
            stopAgentButton.Visibility = stopAgentButton.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
            emergencyToggle.Visibility = assistant.IsSelected || taskManager.Halted || stopAgentButton.IsEnabled
                ? Visibility.Visible : Visibility.Collapsed;
        };
        stopAgentButton.IsEnabledChanged += delegate { if (stopAgentButton != null) updateActions(); };
        personalityTabs.SelectionChanged += delegate { if (stopAgentButton != null) updateActions(); };
        updateActions();
        AddPage(personalityTabs, Page.Settings, "设置中心", settingsTabs);
        var general = Section(settingsTabs, Page.General, "常规设置");
        general.Children.Add(startupSettings = Option("开机自动启动 · 登录时问候，关机时道别", companion.Startup, ChangeStartup));
        general.Children.Add(startupTarget = Label(""));
        RefreshStartupOptions();
        personalityWindow.Activated += delegate { RefreshStartupOptions(); };
        general.Children.Add(Heading("安静陪伴"));
        general.Children.Add(quietOption = Option("勿扰模式", companion.Quiet, SetQuiet));
        general.Children.Add(Label(QuietHelp + " 专注期间会自动安静，不更改此开关。"));
        general.Children.Add(captureHotkeyOption = Option("启用全局截图快捷键（Alt+S · 截图贴图与本地识字）", captureHotkeyEnabled, SetCaptureHotkeyEnabled));
        AddAppearance(Section(settingsTabs, Page.Appearance, "外观与行为"));
        var persona = Section(settingsTabs, Page.Persona, "人格与记忆");
        AddMemorySettings();
        persona.Children.Add(new Expander { Header = "本地记忆与专注偏好", IsExpanded = true, Content = memoryPanel });
        persona.Children.Add(ProfileEditor());
        var voice = Section(settingsTabs, Page.Voice, "提醒与语音");
        SocialSettings(voice, Section(settingsTabs, Page.Model, "AI 与模型"));
        AddVoiceAndWeather(voice);
        var privacy = Section(settingsTabs, Page.Privacy, "权限与隐私");
        var advanced = Section(settingsTabs, Page.Advanced, "高级设置");
        var experimental = new StackPanel();
        advanced.Children.Add(new Expander { Header = "实验功能 · 仅本次窗口生效", Content = experimental });
        AddExecutionOptions(privacy, experimental);
        privacy.Children.Add(Label("发送记忆笔记的授权在「人格与记忆」中管理。文件选择与操作仍需通过原有权限检查。"));
        advanced.Children.Add(Heading("Windows 回收站"));
        var shellOption = new CheckBox { Content = "在文件右键菜单中添加回收选项", IsChecked = ShellVerbEnabled() };
        shellOption.Click += delegate {
            if (!SetShellVerb(shellOption.IsChecked == true)) ShowEffect("文件右键菜单设置失败");
            shellOption.IsChecked = ShellVerbEnabled();
        };
        advanced.Children.Add(shellOption);
        advanced.Children.Add(FormButton("打开 Windows 回收站", OpenRecycleBin));
        BuildAssistant();
    }

    private void AddAppearance(StackPanel panel)
    {
        var scale = new ComboBox { ItemsSource = PetSizes.Select(n => n + "%").ToArray(), Margin = new Thickness(0,4,0,12) };
        var layer = new ComboBox { ItemsSource = new[] { "正常显示", "仅全屏时置顶", "始终置顶" }, Margin = scale.Margin };
        panel.Children.Add(Label("桌宠大小"));
        panel.Children.Add(scale);
        panel.Children.Add(Label("窗口置顶"));
        panel.Children.Add(layer);
        var auto = Option("桌宠自动活动", autonomyEnabled, SetAutonomy);
        panel.Children.Add(auto);
        panel.Children.Add(Label("允许桌宠自行活动和感知应用类别，不授予操作电脑的权限。"));
        var roam = Option("置顶时允许走动", freeRoamEnabled, SetFreeRoam);
        panel.Children.Add(roam);
        panel.Children.Add(Option("模拟日常作息 · 随时间和空闲状态休息", lifeEnabled, ChangeLife));
        bool syncing = false;
        Action refresh = delegate {
            syncing = true;
            scale.SelectedItem = petSize + "%";
            layer.SelectedIndex = alwaysOnTop ? 2 : floatInFullScreen ? 1 : 0;
            auto.IsChecked = autonomyEnabled;
            roam.IsChecked = freeRoamEnabled;
            roam.IsEnabled = autonomyEnabled;
            syncing = false;
        };
        scale.SelectionChanged += delegate { if (!syncing && scale.SelectedIndex >= 0) { ApplyPetSize(PetSizes[scale.SelectedIndex]); refresh(); } };
        layer.SelectionChanged += delegate { if (!syncing) SetLayerMode(layer.SelectedIndex == 2 ? LayerMode.Always : layer.SelectedIndex == 1 ? LayerMode.FullScreen : LayerMode.Normal); };
        auto.Click += delegate { refresh(); };
        panel.Loaded += delegate { refresh(); };
        personalityWindow.Activated += delegate { refresh(); };
        refresh();
    }

    private void BuildAssistant()
    {
        var panel = Section(assistantTabs, Page.Execute, "执行任务");
        panel.Children.Add(BuildAutonomousBanner());
        panel.Children.Add(Label("想让我帮你做什么？例如：打开记事本并最大化窗口。"));
        panel.Children.Add(agentInput = SocialBox(1000, 110));
        System.Windows.Automation.AutomationProperties.SetName(agentInput, "任务目标或读屏问题");
        var permissions = Label("");
        Action refresh = delegate {
            permissions.Text = (identities.Data.AutoControl ? "常规操作免逐次确认" : "操作逐次确认") +
                (identities.Data.DesktopScreenshot ? "   ·   附带截图" : "   ·   截图关闭") +
                "   ·   可能向模型发送窗口与控件摘要";
        };
        desktopScreenshotOption.Click += delegate { refresh(); };
        autoControlOption.Click += delegate { refresh(); };
        refresh();
        panel.Children.Add(permissions);
        panel.Children.Add(Label("开始执行会按目标操作电脑。查看屏幕只分析当前画面和窗口信息。"));
        var actions = new WrapPanel();
        actions.Children.Add(executeButton = FormButton("开始执行", () => RequestAgentTask(agentInput.Text.Trim())));
        Accent(executeButton);
        actions.Children.Add(screenButton = FormButton("看看当前屏幕", () => RequestDesktopPerception(agentInput.Text.Trim())));
        actions.Children.Add(FormButton("修改权限", () => Navigate(Page.Privacy)));
        panel.Children.Add(actions);
        panel.Children.Add(Heading("窗口操作"));
        var windows = new WrapPanel();
        windows.Children.Add(FormButton("打开应用…", () => RequestLaunch(ToolIntent.OpenApp)));
        windows.Children.Add(FormButton("切换窗口", RequestAppWindowSwitch));
        windows.Children.Add(FormButton("最大化窗口", RequestAppWindowMaximize));
        panel.Children.Add(windows);
        AddAssistantPage(Page.Workflows, "自动化", BuildWorkflowExpander());
        AddAssistantPage(Page.Schedule, "定时任务", BuildSchedulerExpander());
        AddAssistantPage(Page.History, "执行记录", BuildRunHistory());
        AddAssistantPage(Page.Recovery, "恢复任务", BuildTaskRecovery());
    }

    private void AddAssistantPage(Page id, string title, FrameworkElement content)
    {
        var panel = FormPanel();
        panel.Children.Add(content);
        var expander = (Expander)content;
        var page = AddPage(assistantTabs, id, title, Scroll(panel));
        assistantTabs.SelectionChanged += delegate(object sender, SelectionChangedEventArgs args) {
            if (args.OriginalSource == assistantTabs) expander.IsExpanded = page.IsSelected;
        };
    }
}
