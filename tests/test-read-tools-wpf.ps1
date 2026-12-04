param([string]$DataDirectory)

$ErrorActionPreference = 'Stop'

function Assert-Case($condition, $message) {
    if (!$condition) { throw $message }
}

if (!$DataDirectory) {
    $dist = Join-Path (Split-Path -Parent $PSScriptRoot) 'dist'
    $build = Join-Path $dist '大肥龙桌宠.exe'
    Assert-Case (Test-Path -LiteralPath $build -PathType Leaf) 'Run build.ps1 first.'
    $DataDirectory = Join-Path $dist ('read-tools-wpf-' + [Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($DataDirectory)
    try {
        Copy-Item -LiteralPath $build -Destination $DataDirectory
        $desktopPowerShell = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
        & $desktopPowerShell -NoProfile -STA -ExecutionPolicy Bypass -File $PSCommandPath -DataDirectory $DataDirectory
        Assert-Case ($LASTEXITCODE -eq 0) 'Isolated WPF read-tools regression failed.'
    } finally {
        Get-ChildItem -LiteralPath $DataDirectory -File | ForEach-Object { Remove-Item -LiteralPath $_.FullName }
        if (!(Get-ChildItem -LiteralPath $DataDirectory -Force)) { Remove-Item -LiteralPath $DataDirectory }
    }
    return
}

Add-Type -AssemblyName PresentationFramework
$assembly = [Reflection.Assembly]::LoadFrom((Join-Path $DataDirectory '大肥龙桌宠.exe'))
$type = $assembly.GetType('ShuanglingDesktop', $true)
$flags = [Reflection.BindingFlags]'Instance,NonPublic'
$app = New-Object Windows.Application
$app.ShutdownMode = [Windows.ShutdownMode]::OnExplicitShutdown
$pet = [Activator]::CreateInstance($type, $true)
$auditPath = Join-Path $DataDirectory 'agent-audit.log'
$todoPath = Join-Path $DataDirectory 'todos.json'
$title = '隔离回归专用待办标题'
$rows = @(
    @{ RequestId = [Guid]::NewGuid(); Title = $title; Date = [DateTime]::Today.ToString('yyyy-MM-dd') }
    @{ RequestId = [Guid]::NewGuid(); Title = '明日测试标题'; Date = [DateTime]::Today.AddDays(1).ToString('yyyy-MM-dd') }
)
[IO.File]::WriteAllText($todoPath, (ConvertTo-Json -InputObject $rows -Compress))
$todoHash = (Get-FileHash -LiteralPath $todoPath).Hash

function Read-PetField($name) { $type.GetField($name, $flags).GetValue($pet) }
function Open-Chat {
    [void]$type.GetMethod('OpenPersonality', $flags).Invoke($pet, @())
    $window = Read-PetField 'personalityWindow'
    $tabs = $window.Content.Children[1]
    $tabs.SelectedIndex = 1
    $window.UpdateLayout()
    $script:chat = $tabs.Items[1].Content.Children[1].Content
}
function Send-Question($text) {
    $script:chat.Children[1].Text = $text
    $script:chat.Children[2].Children[0].RaiseEvent(
        [Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
}
function Read-Result { (Read-PetField 'taskQueryResult').Text }
function Read-Audit {
    if ([IO.File]::Exists($auditPath)) {
        try { $stream = [IO.File]::Open($auditPath, 'Open', 'Read', 'ReadWrite') }
        catch [IO.IOException] { return }
        $reader = [IO.StreamReader]::new($stream)
        try { $content = $reader.ReadToEnd() }
        finally { $reader.Dispose() }
        $lines = $content.Split("`n")
        for ($i = 0; $i -lt $lines.Count - 1; $i++) { ConvertFrom-Json -InputObject $lines[$i] }
    }
}
function Hold-DisplayUntilRead($expectedCount) {
    # The current WPF callback holds the dispatcher. The store and audit can finish on background threads.
    [Threading.Monitor]::Enter($storeGate)
    try {
        Send-Question '今天有哪些待办？'
        Assert-Case ((Read-PetField 'socialRequest') -and (Read-Result) -ceq '正在查询…') 'The real UI request must wait at the store lock.'
    } finally { [Threading.Monitor]::Exit($storeGate) }
    $until = [DateTime]::UtcNow.AddSeconds(5)
    do {
        $reads = @(Read-Audit | Where-Object { $_.tool -eq 'list_todos' })
        if ($reads.Count -ge $expectedCount) { break }
        Start-Sleep -Milliseconds 15
    } while ([DateTime]::UtcNow -lt $until)
    Assert-Case ($reads.Count -eq $expectedCount -and $reads[-1].result -eq 'success' -and
        $reads[-1].decision -eq 'approved_local_intent' -and (Read-Result) -ceq '正在查询…') 'Read must be audited successfully while WPF display is still paused.'
}

$pet.Show()
(Read-PetField 'timer').Stop()
Open-Chat
$tools = Read-PetField 'agentTools'
$store = Read-PetField 'todos'
$storeGate = $store.GetType().GetField('gate', $flags).GetValue($store)
$setEnabled = $tools.GetType().GetMethod('SetEnabled')
$script:step = 0
$script:exitCode = 1
$script:staleTitleWasShown = $false
$resultTextProperty = [ComponentModel.DependencyPropertyDescriptor]::FromProperty(
    [Windows.Controls.TextBlock]::TextProperty, [Windows.Controls.TextBlock])
$watchedResult = Read-PetField 'taskQueryResult'
$watchResult = [EventHandler]{
    param($sender, $eventArgs)
    if ($sender.Text.Contains($title)) { $script:staleTitleWasShown = $true }
}
$resultTextProperty.AddValueChanged($watchedResult, $watchResult)
$deadline = [DateTime]::UtcNow.AddSeconds(20)
$timer = [Windows.Threading.DispatcherTimer]::new()
$timer.Interval = [TimeSpan]::FromMilliseconds(25)
$timer.add_Tick({
    try {
        Assert-Case ([DateTime]::UtcNow -lt $deadline) "WPF query scenario timed out at step $script:step."
        switch ($script:step) {
            0 {
                Send-Question '查看专注状态'
                Assert-Case ((Read-Result) -ceq '空闲 · 剩余 0 秒') 'Idle focus query failed.'
                [void]$type.GetMethod('StartFocus', $flags).Invoke($pet, @(25))
                $until = Read-PetField 'focusUntil'
                Send-Question '番茄钟还剩多久?'
                Assert-Case ((Read-Result).StartsWith('专注中') -and $until -eq (Read-PetField 'focusUntil')) 'Focus query changed the timer.'
                [void]$type.GetMethod('PauseOrResume', $flags).Invoke($pet, @())
                $paused = Read-PetField 'pausedSeconds'
                Send-Question '现在是什么专注状态？'
                Assert-Case ((Read-Result) -ceq "专注已暂停 · 剩余 $paused 秒" -and (Read-PetField 'pausedSeconds') -eq $paused) 'Paused seconds must remain frozen.'
                [void]$type.GetMethod('PauseOrResume', $flags).Invoke($pet, @())
                $expired = [DateTime]::UtcNow.AddSeconds(-1)
                $type.GetField('focusUntil', $flags).SetValue($pet, $expired)
                Send-Question '查看专注状态'
                Assert-Case ((Read-Result) -ceq '专注中 · 剩余 0 秒' -and !(Read-PetField 'breakTime') -and
                    (Read-PetField 'focusUntil') -eq $expired) 'Query advanced the expired timer.'
                [void]$type.GetMethod('CompletePhase', $flags).Invoke($pet, @([DateTime]::UtcNow))
                Send-Question '查看专注状态'
                Assert-Case ((Read-Result).StartsWith('休息中')) 'Normal phase completion still enters break.'
                [void]$type.GetMethod('PauseOrResume', $flags).Invoke($pet, @())
                Send-Question '查看专注状态'
                Assert-Case ((Read-Result).StartsWith('休息已暂停')) 'Paused break query failed.'

                Send-Question '今天还有哪些学习任务没完成'
                Assert-Case ((Read-Result).Contains('学习任务')) 'Existing study task entry stopped working.'
                foreach ($negative in @('不要查看今日待办', '「查看专注状态」', '查看今日待办并查看专注状态')) {
                    $previous = Read-Result
                    Send-Question $negative
                    Assert-Case ((Read-Result) -ceq $previous) "Non-matching question ran a tool: $negative"
                }

                Hold-DisplayUntilRead 1
                Assert-Case ($setEnabled.Invoke($tools, @('list_todos', $false))) 'Disable failed.'
                Assert-Case ($setEnabled.Invoke($tools, @('list_todos', $true))) 'Re-enable failed.'
                $script:step = 1
            }
            1 {
                if (Read-PetField 'socialRequest') { return }
                Assert-Case (!$script:staleTitleWasShown -and (Read-Result) -ceq '工具权限已变更，请重新查询。') 'Old title was not suppressed at the final WPF permission check.'
                $resultTextProperty.RemoveValueChanged($watchedResult, $watchResult)
                $reads = @(Read-Audit | Where-Object { $_.tool -eq 'list_todos' })
                Assert-Case ($reads.Count -eq 1 -and $reads[0].result -eq 'success') 'Suppressed display must preserve the actual successful read audit.'
                Hold-DisplayUntilRead 2
                (Read-PetField 'personalityWindow').Close()
                Open-Chat
                $script:step = 2
            }
            2 {
                if (Read-PetField 'socialRequest') { return }
                Assert-Case ([string]::IsNullOrEmpty((Read-Result))) 'A completed read was shown in a replacement window.'
                Send-Question '查看今日待办'
                $script:step = 3
            }
            3 {
                if (Read-PetField 'socialRequest') { return }
                Assert-Case ((Read-Result) -ceq "今日未完成待办 1 条`n• $title") 'A fresh authorized read did not display the complete current-day title.'
                Assert-Case ((Get-FileHash -LiteralPath $todoPath).Hash -eq $todoHash) 'A query altered todo storage.'
                $entries = @(Read-Audit)
                $reads = @($entries | Where-Object { $_.tool -eq 'list_todos' })
                $focus = @($entries | Where-Object { $_.tool -eq 'get_focus_status' })
                Assert-Case ($reads.Count -eq 3 -and $focus.Count -eq 6) 'Unexpected read executions.'
                $fields = @('access', 'decision', 'requestId', 'result', 'time', 'tool') -join ','
                foreach ($entry in ($reads + $focus)) {
                    Assert-Case ((($entry.PSObject.Properties.Name | Sort-Object) -join ',') -ceq $fields -and
                        $entry.access -eq 'read_only' -and $entry.decision -eq 'approved_local_intent' -and
                        $entry.result -eq 'success') 'New queries must keep the six-field successful local-intent audit.'
                }
                [Console]::WriteLine('PASS: WPF focus stages, explicit intents, and unchanged todo file.')
                [Console]::WriteLine('PASS: WPF withheld a completed read after disable/re-enable and window replacement; audits stayed successful; a fresh read displayed the title.')
                Send-Question '完成待办'
                $script:step = 4
            }
            { $_ -in 4,5,6 } {
                $dialog = @($app.Windows | Where-Object { $_.Title -eq '确认完成待办' })[0]
                if (!$dialog) { return }
                $choices = $dialog.Content.Children[1]
                $buttons = $dialog.Content.Children[2].Children
                Assert-Case ($choices.Items.Count -eq 2 -and !$buttons[0].IsEnabled) 'Expect all dates and explicit selection.'
                $choices.SelectedIndex = 0
                Assert-Case ($buttons[0].IsEnabled -and $choices.SelectedItem.Contains($title)) 'Selected preview must show the full title.'
                if ($script:step -eq 4) {
                    $buttons[2].RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
                } elseif ($script:step -eq 5) {
                    $dialog.Close()
                } else {
                    $buttons[0].RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
                }
                if ($script:step -lt 6) {
                    Assert-Case ((Get-FileHash -LiteralPath $todoPath).Hash -eq $todoHash) 'Abandoned preview changed the file.'
                    Send-Question '完成待办'
                }
                $script:step++
            }
            7 {
                if (Read-PetField 'todoPreviewOpen') { return }
                $saved = [IO.File]::ReadAllText($todoPath) | ConvertFrom-Json
                Assert-Case ($saved[0].Completed -and !$saved[1].Completed -and (Read-Result).Contains('已完成')) 'Only selected item should be completed.'
                Send-Question '查看今日待办'
                $script:step = 8
            }
            8 {
                if (Read-PetField 'socialRequest') { return }
                Assert-Case ((Read-Result) -ceq '今日未完成待办 0 条') 'Completed item still visible in today query.'
                [Console]::WriteLine('PASS: real WPF cancel, close, explicit completion and filtered list.')
                [void]$type.GetMethod('OpenTodoList', $flags).Invoke($pet, @())
                $script:step = 9
            }
            9 {
                $list = @($app.Windows | Where-Object { $_.Title -eq '独立待办' })[0]
                if (!$list -or $list.Content.Text -eq '正在读取待办…') { return }
                Assert-Case ($list.Content.Text.Contains("[已完成] $title") -and $list.Content.Text.Contains('[未完成] 明日测试标题')) 'Full list must include both states.'
                $list.Close()
                Send-Question '完成待办'
                $script:step = 10
            }
            10 {
                $dialog = @($app.Windows | Where-Object { $_.Title -eq '确认完成待办' })[0]
                if (!$dialog) { return }
                $choices = $dialog.Content.Children[1]
                Assert-Case ($choices.Items.Count -eq 1) 'Completed item appeared as a candidate.'
                $choices.SelectedIndex = 0
                [Threading.Monitor]::Enter($storeGate)
                try {
                    $dialog.Content.Children[2].Children[0].RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
                } finally { [Threading.Monitor]::Exit($storeGate) }
                $until = [DateTime]::UtcNow.AddSeconds(5)
                do {
                    $writes = @(Read-Audit | Where-Object { $_.tool -eq 'complete_todo' -and $_.result -eq 'success' })
                    if ($writes.Count -eq 2) { break }
                    Start-Sleep -Milliseconds 15
                } while ([DateTime]::UtcNow -lt $until)
                Assert-Case ($writes.Count -eq 2) 'Second completion must commit before toggling permission.'
                [void]$setEnabled.Invoke($tools, @('complete_todo', $false))
                [void]$setEnabled.Invoke($tools, @('complete_todo', $true))
                $script:step = 11
            }
            11 {
                if (Read-PetField 'todoPreviewOpen') { return }
                Assert-Case ((Read-Result).Contains('工具权限已变更')) 'Stale write result was presented.'
                $audit = @(Read-Audit | Where-Object { $_.tool -eq 'complete_todo' })
                Assert-Case ($audit.Count -eq 4 -and $audit[-1].decision -eq 'approved_confirmation' -and $audit[-1].result -eq 'success') 'Presentation must not change the committed audit result.'
                [Console]::WriteLine('PASS: full list marks both states; completed write audit survives withheld WPF display.')
                $script:exitCode = 0
                $timer.Stop()
                (Read-PetField 'personalityWindow').Close()
                $pet.Close()
                $app.Shutdown()
            }
        }
    } catch {
        [Console]::Error.WriteLine($_.ToString())
        $script:exitCode = 1
        $timer.Stop()
        $app.Shutdown()
    }
})
$timer.Start()
[void]$app.Run()
exit $script:exitCode
