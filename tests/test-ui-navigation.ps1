param([string]$Fixture, [switch]$Preview, [string]$Exe = "$PSScriptRoot\..\artifacts\大肥龙桌宠.exe")
$ErrorActionPreference = 'Stop'
if (!$Fixture) {
    . "$PSScriptRoot\ArtifactPaths.ps1"
    $dir = Join-Path $testRoot ('ui-test-' + [Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($dir)
    try {
        Copy-Item -LiteralPath $Exe -Destination (Join-Path $dir '大肥龙桌宠.exe')
        $extra = @()
        if ($Preview) { $extra += '-Preview' }
        & "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -STA -ExecutionPolicy Bypass -File $PSCommandPath -Fixture $dir @extra
        if ($LASTEXITCODE) { throw 'UI navigation failed' }
    } finally {
        Get-ChildItem -LiteralPath $dir -File | ForEach-Object { Remove-Item -LiteralPath $_.FullName }
        if (!(Get-ChildItem -LiteralPath $dir -Force)) { Remove-Item -LiteralPath $dir }
    }
    return
}

Add-Type -AssemblyName PresentationFramework,System.Windows.Forms
$type = [Reflection.Assembly]::LoadFrom((Join-Path $Fixture '大肥龙桌宠.exe')).GetType('ShuanglingDesktop',$true)
$flags = [Reflection.BindingFlags]'Instance,NonPublic'
$app = New-Object Windows.Application
$app.ShutdownMode = 'OnExplicitShutdown'
$pet = [Activator]::CreateInstance($type,$true)
function Field($name) { $type.GetField($name,$flags).GetValue($pet) }
function Check($ok,$label) { if (!$ok) { throw $label } }
function Command-Item($root,$label) {
    $item = $root.Items | Where-Object { $_.Header -like "$label*" } | Select-Object -First 1
    Check ($null -ne $item) "No menu entry for $label"
    $item.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.MenuItem]::ClickEvent))
}
function Save-View($view,$name) {
    $view.UpdateLayout()
    Check ($view.ActualWidth -gt 100 -and $view.ActualHeight -gt 100) "Empty view $name"
    if (!$Preview) { return }
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new([int]$view.ActualWidth,[int]$view.ActualHeight,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $visual = New-Object Windows.Media.DrawingVisual
    $ctx = $visual.RenderOpen()
    $rect = [Windows.Rect]::new(0,0,$view.ActualWidth,$view.ActualHeight)
    $ctx.DrawRectangle([Windows.Media.BrushConverter]::new().ConvertFromString('#F8F7FC'),$null,$rect)
    $ctx.DrawRectangle([Windows.Media.VisualBrush]::new($view),$null,$rect)
    $ctx.Close()
    $bitmap.Render($visual)
    $encoder = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [IO.File]::Create((Join-Path (Split-Path -Parent $Fixture) "ui-$name.png"))
    try { $encoder.Save($stream) } finally { $stream.Dispose() }
}
(Field 'timer').Stop()
$menu = (Field 'picture').ContextMenu
$menu.Placement = 'MousePoint'
$menu.IsOpen = $true
Save-View $menu 'menu'
$menu.IsOpen = $false
$items = @($menu.Items | Where-Object { $_ -is [Windows.Controls.MenuItem] -and $_.Visibility -eq 'Visible' -and $_.IsEnabled })
Check ($items.Count -eq 9) 'Expected nine menu entries'
$tray = New-Object Windows.Forms.ContextMenuStrip
$type.GetMethod('CopyTrayItems',[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,@($menu.Items,$tray.Items))
$trayNames = @($tray.Items | Where-Object { $_.Enabled -and $_ -is [Windows.Forms.ToolStripMenuItem] } | ForEach-Object { $_.Text })
Check (($trayNames -join '|') -eq ($items.Header -join '|')) 'Tray mismatch'
$play = $items | Where-Object { $_.Header -eq '桌宠互动' }
Command-Item $play '坐到窗口边缘'
Check ((Field 'seatPickUntil') -gt 0 -and (Field 'seatedWindow') -eq [IntPtr]::Zero) 'Menu must wait for the next window click'
$target = New-Object Windows.Forms.Form
$marker = New-Object Windows.Forms.Form
try {
    $area = [Windows.Forms.Screen]::PrimaryScreen.WorkingArea
    $marker.SetBounds($area.Left,$area.Top,140,100)
    $target.SetBounds($area.Left + 40,$area.Top + 150,480,230)
    $type.GetField('handle',$flags).SetValue($pet,$marker.Handle)
    $pick = $type.GetMethod('PickSeatWindow',$flags)
    $pick.Invoke($pet,@($target.Handle))
    Check ((Field 'seatedWindow') -eq $target.Handle -and (Field 'seatPickUntil') -eq 0) 'Click must bind the selected window once'
    Check ($marker.Top -lt $target.Top -and $marker.Bottom -gt $target.Top) 'Pet must straddle the upper edge'
    $target.Bounds = $area
    Check ($type.GetMethod('UpdateSeat',$flags).Invoke($pet,@())) 'Seat lost on full work area'
    Check ($marker.Bottom -le $area.Bottom -and $marker.Bottom -gt $area.Bottom - 20) 'Pet must remain visible at bottom edge'
    Command-Item $play '离开当前位置'
    Check ((Field 'seatedWindow') -eq [IntPtr]::Zero) 'Leave seat'
    Command-Item $play '坐到窗口边缘'
    $type.GetMethod('PollSeatPick',$flags).Invoke($pet,@([long]::MaxValue))
    Check ((Field 'seatPickUntil') -eq 0) 'Selection must expire'
} finally {
    $type.GetField('handle',$flags).SetValue($pet,[IntPtr]::Zero)
    $target.Dispose()
    $marker.Dispose()
}
Write-Output 'PASS window seat selection, edge placement, full work area, leave and timeout'
Command-Item $menu '和我聊天'
$window = Field 'personalityWindow'
Save-View $window.Content 'chat'
(Field 'chatInput').Text = '草稿'
$ai = $items | Where-Object { $_.Header -eq 'AI 助手' }
$monitor = $ai.Items | Where-Object { $_.Header -eq '任务监测' }
Check ($monitor.Items.Count -eq 5 -and $null -eq (Field 'watch') -and $null -eq (Field 'turnWorker')) 'Monitor must default to off'
Check ($null -ne ($monitor.Items | Where-Object { $_.Header -like '监测本地 Codex*' })) 'Missing local monitor'
Command-Item $monitor '开始监测 Codex'
Check ($null -ne (Field 'watch') -and $null -eq (Field 'watchWindow')) 'Must wait before binding'
Command-Item $monitor '查看当前监测状态'
Command-Item $monitor '停止监测'
Check ($null -eq (Field 'watch')) 'Monitor did not stop'
function Send-WatchSample($key,$state) {
    $value = [Enum]::Parse($type.Assembly.GetType('WatchState'),$state)
    $type.GetMethod('AcceptWatchSample',$flags).Invoke($pet,@($key,$value))
}
foreach ($final in 'Completed','Error','Stopped','Reply') {
    Command-Item $monitor '开始监测 Codex'
    Send-WatchSample 'turn-1' Running
    Send-WatchSample 'turn-1' Running
    Send-WatchSample 'turn-1' Waiting
    Send-WatchSample 'turn-1' Waiting
    Check ((Field 'watchMessage') -like '*等待*') 'Approval not shown'
    Send-WatchSample 'turn-1' $final
    Check ($null -ne (Field 'watch')) 'Ended without second sample'
    Send-WatchSample 'turn-1' $final
    Check ($null -eq (Field 'watch') -and $null -eq (Field 'watchTask')) 'Terminal state retained task'
}
Command-Item $monitor '开始监测 Codex'
Send-WatchSample 'turn-1' Running
Send-WatchSample 'turn-1' Running
Send-WatchSample 'turn-1' Completed
Send-WatchSample 'turn-2' Completed
Send-WatchSample 'turn-2' Completed
Check ($null -ne (Field 'watch') -and (Field 'watchTask') -eq 'turn-1') 'Transient turn change lost original binding'
Send-WatchSample '' Unknown
Send-WatchSample 'turn-1' Completed
Check ($null -ne (Field 'watch')) 'Accepted first sample after identity gap'
Send-WatchSample 'turn-1' Completed
Check ($null -eq (Field 'watch') -and (Field 'watchMessage') -like '*已完成*') 'Did not recover original'
# Observed samples 145..171. The reply toolbar is evidence of a reply only.
Command-Item $monitor '开始监测 Codex'
foreach ($sample in 145..169) { Send-WatchSample '7/10' Running }
Send-WatchSample '7/10' Reply
Check ($null -ne (Field 'watch')) 'One toolbar observation notified too early'
Send-WatchSample '7/10' Reply
Check ($null -eq (Field 'watch') -and (Field 'watchMessage') -like '*新回复*' -and
    (Field 'watchMessage') -notlike '*已完成*') 'Reply was reported as completion'
Command-Item $monitor '开始监测 Codex'
Send-WatchSample '4/5' Running
Send-WatchSample '4/5' Running
Send-WatchSample '7/8' Reply
$session = Field 'watch'
$session.GetType().GetField('verifyUntil',$flags).SetValue($session,[long]1)
Send-WatchSample '7/8' Reply
Check ($null -eq (Field 'watch') -and (Field 'watchMessage') -like '*重新绑定*') 'Expired identity followed another conversation'
Command-Item $monitor '开始监测 Codex'
Send-WatchSample '' Unknown
Send-WatchSample '' Unknown
Check ($null -eq (Field 'watch') -and (Field 'watchMessage') -like '*重新绑定*') 'Missing identity not handled'
Command-Item $monitor '开始监测 Codex'
$type.GetMethod('SetEmergencyStop',$flags).Invoke($pet,@($true))
Send-WatchSample 'late-turn' Running
Check ($null -eq (Field 'watchTask')) 'Emergency stop accepted pending sample'
$type.GetMethod('SetEmergencyStop',$flags).Invoke($pet,@($false))
Command-Item $monitor '停止监测'
Write-Output 'PASS monitor commands, simulated state transitions and turn change'
Command-Item $ai '让霜铃帮我做事'
$window.UpdateLayout()
Check ((Field 'agentInput').IsVisible) 'Missing agent input'
Save-View $window.Content 'assistant'
(Field 'agentInput').Text = '任务草稿'
Command-Item $menu '设置中心'
Save-View $window.Content 'settings'
foreach ($tabs in @('settingsTabs','assistantTabs')) {
    $control = Field $tabs
    (Field 'personalityTabs').SelectedItem = (Field 'personalityTabs').Items | Where-Object { $_.Content -eq $control }
    foreach ($page in $control.Items) {
        $control.SelectedItem = $page
        $window.UpdateLayout()
        Check $page.Content.IsVisible "Hidden page $($page.Header)"
    }
}
Command-Item $menu '勿扰模式'
Check (Field 'quietOption').IsChecked 'Quiet state not synced'
Command-Item $monitor '开始监测 Codex'
Check ($null -eq (Field 'watch')) 'Quiet mode must block monitoring'
Command-Item $menu '勿扰模式'
($tray.Items | Where-Object { $_.Text -eq '和我聊天' }).PerformClick()
$window.UpdateLayout()
Check ((Field 'chatInput').IsVisible -and (Field 'chatInput').Text -eq '草稿' -and (Field 'agentInput').Text -eq '任务草稿') 'Lost draft'
Command-Item $menu '今日任务'
$study = Field 'companionWindow'
Save-View $study.Content 'study'
Command-Item ($items | Where-Object { $_.Header -eq '专注计时' }) '打开专注面板'
$study.UpdateLayout()
Check (Field 'focusControls').IsVisible 'Focus tab not selected'
Save-View $study.Content 'focus'
# Exercise layout at the logical sizes of a 1280 x 900 desktop. Do not change system DPI.
foreach ($scale in 1.0,1.25,1.5,2.0) {
    $window.Width = [Math]::Min(760.0,1280/$scale)
    $window.Height = [Math]::Min(700.0,900/$scale)
    $study.Width = [Math]::Min(550.0,1280/$scale)
    $study.Height = [Math]::Min(585.0,900/$scale)
    foreach ($root in @($window,$study)) {
        $root.UpdateLayout()
        $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new([int]($root.Content.ActualWidth*$scale),[int]($root.Content.ActualHeight*$scale),96*$scale,96*$scale,[Windows.Media.PixelFormats]::Pbgra32)
        $bitmap.Render($root.Content)
        Check ($bitmap.PixelWidth -gt 300 -and $bitmap.PixelHeight -gt 200) "Invalid render at $scale"
    }
    foreach ($rootTabs in @('personalityTabs','companionTabs')) {
        $tabs = Field $rootTabs
        foreach ($tab in $tabs.Items) {
            Check ($tab.ActualWidth -ge 45 -and $tab.ActualHeight -ge 20) "Clipped header at $scale"
        }
    }
}
$area = [Windows.SystemParameters]::WorkArea
$menu.Placement = 'AbsolutePoint'
foreach ($x in @($area.Left,($area.Right-2))) {
    foreach ($y in @($area.Top,($area.Bottom-2))) {
        $menu.HorizontalOffset = $x
        $menu.VerticalOffset = $y
        $menu.IsOpen = $true
        $menu.UpdateLayout()
        $origin = $menu.PointToScreen([Windows.Point]::new(0,0))
        $end = $menu.PointToScreen([Windows.Point]::new($menu.ActualWidth,$menu.ActualHeight))
        $screen = [Windows.Forms.Screen]::FromPoint([Drawing.Point]::new([int]$origin.X,[int]$origin.Y)).Bounds
        Check ($origin.X -ge $screen.Left-1 -and $origin.Y -ge $screen.Top-1 -and $end.X -le $screen.Right+1 -and $end.Y -le $screen.Bottom+1) "Menu edge $x $y"
        $menu.IsOpen = $false
    }
}
$focus = $items | Where-Object { $_.Header -eq '专注计时' }
Command-Item $focus '开始 25 分钟'
Command-Item $monitor '开始监测 Codex'
Check ($null -eq (Field 'watch')) 'Focus must block monitoring'
$type.GetMethod('RefreshPetMenu',$flags).Invoke($pet,@())
Check ((Field 'shortFocus').Visibility -eq 'Collapsed' -and (Field 'pauseFocus').Visibility -eq 'Visible' -and (Field 'quietMenu').Header -like '*自动安静*') 'Focus menu state'
Command-Item $focus '暂停'
$type.GetMethod('RefreshPetMenu',$flags).Invoke($pet,@())
Check ((Field 'pauseFocus').Header -eq '继续计时') 'Paused state'
Command-Item $focus '结束专注'
Write-Output 'PASS layout simulation 100/125/150/200%, four screen corners and timer commands'
$window.Close()
$study.Close()
$tray.Dispose()
$app.Shutdown()
Write-Output 'PASS menu, tray, study, focus, chat, settings, assistant and draft retention'
