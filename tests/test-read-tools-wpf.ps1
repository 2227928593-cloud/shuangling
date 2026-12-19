param([string]$DataDirectory, [switch]$M4, [switch]$M4Restart, [string]$Exe = "$PSScriptRoot\..\dist\大肥龙桌宠.exe")

$ErrorActionPreference = 'Stop'

function Assert-Case($condition, $message) {
    if (!$condition) { throw $message }
}

if (!$DataDirectory) {
    $dist = Join-Path (Split-Path -Parent $PSScriptRoot) 'dist'
    $build = $Exe
    Assert-Case (Test-Path -LiteralPath $build -PathType Leaf) 'Run build.ps1 first.'
    $DataDirectory = Join-Path $dist ('read-tools-wpf-' + [Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($DataDirectory)
    try {
        Copy-Item -LiteralPath $build -Destination (Join-Path $DataDirectory '大肥龙桌宠.exe')
        $desktopPowerShell = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
        $extra = @()
        if ($M4) { $extra += '-M4' }
        & $desktopPowerShell -NoProfile -STA -ExecutionPolicy Bypass -File $PSCommandPath -DataDirectory $DataDirectory @extra
        Assert-Case ($LASTEXITCODE -eq 0) 'Isolated WPF read-tools regression failed.'
        if ($M4) {
            & $desktopPowerShell -NoProfile -STA -ExecutionPolicy Bypass -File $PSCommandPath -DataDirectory $DataDirectory -M4 -M4Restart
            Assert-Case ($LASTEXITCODE -eq 0) 'M4 restart failed.'
        }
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
$clockField = $type.GetField('reminderClock', $flags)
$realClock = $clockField.GetValue($pet)
$timeType = $assembly.GetType('ReminderTime', $true)
function Step-FocusPhase {
    $now = $clockField.GetValue($pet).DynamicInvoke()
    [void]$type.GetMethod('CompletePhase', $flags).Invoke($pet, @($now))
}
function Start-FocusTestClock {
    $anchor = $type.GetField('focusDeadline', $flags).GetValue($pet).Anchor
    $script:focusTestAnchor = $anchor
    $script:focusTestClock = [long[]]@($anchor.Utc.Ticks, $anchor.Interrupt, $anchor.Awake, 0)
    $expr = [Linq.Expressions.Expression]
    $constant = $expr::Constant($script:focusTestClock)
    $values = [Linq.Expressions.Expression[]]@(0..3 | ForEach-Object {
        $expr::ArrayIndex($constant, $expr::Constant($_))
    })
    $new = $expr.GetMethod('New', [type[]]@([Reflection.ConstructorInfo], [Linq.Expressions.Expression[]]))
    $dateArgs = [Linq.Expressions.Expression[]]@($values[0], $expr::Constant([DateTimeKind]::Utc))
    $date = $new.Invoke($null, [object[]]@([DateTime].GetConstructor([type[]]@([long], [DateTimeKind])), $dateArgs))
    $sampleArgs = [Linq.Expressions.Expression[]]@($date, $values[1], $values[2], $values[3])
    $sample = $new.Invoke($null, [object[]]@($timeType.GetConstructors()[0], $sampleArgs))
    $lambda = $expr.GetMethod('Lambda', [type[]]@([type], [Linq.Expressions.Expression], [Linq.Expressions.ParameterExpression[]]))
    $clockField.SetValue($pet, $lambda.Invoke($null, [object[]]@($clockField.FieldType, $sample,
        [Linq.Expressions.ParameterExpression[]]@())).Compile())
    $type.GetField('lastReminderPowerSample', $flags).SetValue($pet, $anchor)
}
function Set-FocusTestTime([DateTime]$utc) {
    $elapsed = ($utc - $script:focusTestAnchor.Utc).Ticks
    $script:focusTestClock[0] = $utc.Ticks
    $script:focusTestClock[1] = $script:focusTestAnchor.Interrupt + $elapsed
    $script:focusTestClock[2] = $script:focusTestAnchor.Awake + $elapsed
}
function Open-Chat {
    [void]$type.GetMethod('OpenPersonality', $flags).Invoke($pet, @())
    $window = Read-PetField 'personalityWindow'
    $window.UpdateLayout()
    $script:chat = Read-PetField 'chatPanel'
}
function Send-Question($text) {
    $entry = $script:chat.Children | Where-Object { [Windows.Automation.AutomationProperties]::GetName($_) -eq '输入消息或指令' }
    $entry.Text = $text
    $send = $script:chat.Children.Children | Where-Object { $_.Content -eq '发送' }
    $send.RaiseEvent(
        [Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
}
function Click-Button($button) {
    $button.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
}
function Focus-Preview { @($app.Windows | Where-Object { $_.Title -eq '确认开始专注' })[0] }
function Assert-FocusBusy($state) {
    $session = Read-PetField 'focusSessionId'
    $until = Read-PetField 'focusUntil'
    Send-Question '开始专注'
    Assert-Case (!(Focus-Preview) -and (Read-Result).Contains($state) -and
        (Read-PetField 'focusSessionId') -eq $session -and (Read-PetField 'focusUntil') -eq $until) "Busy focus state must be displayed without replacing session: $state"
}
function Rename-Preview { @($app.Windows | Where-Object { $_.Title -eq '确认修改待办标题' })[0] }
function Rename-WhilePreviewOpen($id, $newTitle) {
    $target = @($store.ListAsync().GetAwaiter().GetResult() | Where-Object { $_.RequestId -eq $id })[0]
    $intent = [Enum]::Parse($assembly.GetType('ToolIntent'), 'UpdateTodo')
    $request = $tools.BeginRequest($intent, $false, $null)
    $call = $assembly.GetType('UpdateTodoTool').GetMethod('Preview').Invoke($null, @($target.PSObject.BaseObject, [string]$newTitle))
    $approval = [Activator]::CreateInstance($assembly.GetType('ToolApproval'), @($request.RequestId))
    $approval.Update($call)
    $result = $tools.ExecuteAsync($request, $call, $approval.Confirm()).GetAwaiter().GetResult()
    Assert-Case ($result.Status.ToString() -eq 'Success') 'Concurrent approved rename must succeed.'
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
Assert-Case (!(Read-PetField 'desktopScreenshotOption').IsChecked) 'Fresh profile must disable screenshot upload.'
if ($M4) {
    . "$PSScriptRoot\M4Wpf.ps1"
    return
}
$scheduler = Read-PetField 'agentScheduler'
$now = [DateTime]::Now
foreach ($name in 'fixture-A','fixture-B') {
    [void]$scheduler.Add($name, $now.Hour, $now.Minute, 'notify', 'fixture')
}
$poll = $type.GetMethod('PollScheduledTasksTick', $flags)
$poll.Invoke($pet, @([long]15000))
$poll.Invoke($pet, @([long]30000))
$assistant = Read-PetField 'assistantTabs'
$assistant.SelectedItem = $assistant.Items | Where-Object { $_.Tag.ToString() -eq 'History' }
$historyText = (Read-PetField 'runHistory').Text
Assert-Case ($historyText.Contains('fixture-A') -and $historyText.Contains('fixture-B')) 'Both scheduled notifications must appear in WPF history.'
Assert-Case (!([IO.File]::ReadAllText((Join-Path $DataDirectory 'agent-runs.jsonl')) -match 'fixture-A|fixture-B')) 'Notification names persisted'
$toggle = Read-PetField 'emergencyToggle'
Click-Button $toggle
Assert-Case ($toggle.Content -eq '恢复调度') 'Emergency stop did not latch'
[void]$scheduler.Add('fixture-halted', $now.Hour, $now.Minute, 'notify', 'fixture')
$poll.Invoke($pet, @([long]45000))
Click-Button $toggle
$poll.Invoke($pet, @([long]60000))
Assert-Case ($toggle.Content -eq '全部急停' -and !(Read-PetField 'runHistory').Text.Contains('fixture-halted')) 'Replayed halted reminder'
$assistant.SelectedItem = $assistant.Items | Where-Object { $_.Tag.ToString() -eq 'Execute' }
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
                Step-FocusPhase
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
                [void]$type.GetMethod('OpenCompanion', $flags).Invoke($pet, @([Enum]::Parse($type.GetNestedType('StudyPage',[Reflection.BindingFlags]::NonPublic),'Focus')))
                $script:focusControls = (Read-PetField 'focusControls').Children
                Click-Button $script:focusControls[3]
                Click-Button $script:focusControls[0]
                Assert-FocusBusy '专注中'
                Click-Button $script:focusControls[2]
                Assert-FocusBusy '专注已暂停'
                Click-Button $script:focusControls[2]
                $type.GetField('focusUntil', $flags).SetValue($pet, [DateTime]::UtcNow.AddSeconds(-1))
                Assert-FocusBusy '专注中 · 剩余 0 秒'
                Step-FocusPhase
                Assert-FocusBusy '休息中'
                Click-Button $script:focusControls[2]
                Assert-FocusBusy '休息已暂停'
                Click-Button $script:focusControls[3]

                Send-Question '开始专注'
                $preview = Focus-Preview
                Assert-Case ($preview -and $preview.Content.Children[0].Text.Contains('空闲') -and
                    $preview.Content.Children[2].SelectedItem -eq 25 -and
                    ($preview.Content.Children[2].Items -join '/') -eq '15/25/45') 'Idle preview must display status and only the reviewed durations.'
                Click-Button $script:focusControls[0]
                $script:manualSession = Read-PetField 'focusSessionId'
                Click-Button $script:focusControls[3]
                Click-Button $preview.Content.Children[3].Children[0]
                $script:step = 12
            }
            12 {
                if (Focus-Preview) { return }
                Assert-Case ((Read-Result).Contains('重新预览') -and (Read-PetField 'focusSessionId') -eq $script:manualSession -and
                    (Read-PetField 'focusUntil') -eq [DateTime]::MinValue) 'Manual start and end still invalidates a now-idle preview.'
                Send-Question '开始专注'
                $preview = Focus-Preview
                Assert-Case ($null -ne $preview) 'Fresh preview should be available.'
                Click-Button $preview.Content.Children[3].Children[0]
                # The tool start is queued on the dispatcher, with this callback still running.
                Click-Button $script:focusControls[1]
                $script:manualSession = Read-PetField 'focusSessionId'
                $script:manualDeadline = Read-PetField 'focusUntil'
                $script:step = 13
            }
            13 {
                if (Focus-Preview) { return }
                Assert-Case ((Read-Result).Contains('重新预览') -and (Read-PetField 'focusSessionId') -eq $script:manualSession -and
                    (Read-PetField 'focusUntil') -eq $script:manualDeadline) 'Queued confirmation must preserve the manual session.'
                Click-Button $script:focusControls[3]
                $script:durations = @(15, 25, 45)
                $script:durationIndex = 0
                $script:step = 14
            }
            14 {
                Send-Question '开始专注'
                $preview = Focus-Preview
                Assert-Case ($null -ne $preview) 'Missing start preview.'
                $preview.Content.Children[2].SelectedItem = $script:durations[$script:durationIndex]
                $script:beforeStart = [DateTime]::UtcNow
                $script:beforeVersion = Read-PetField 'focusStateVersion'
                $script:beforeSession = Read-PetField 'focusSessionId'
                $confirm = $preview.Content.Children[3].Children[0]
                Click-Button $confirm
                Click-Button $confirm
                $script:step = 15
            }
            15 {
                if (Focus-Preview) { return }
                $minutes = $script:durations[$script:durationIndex]
                $session = Read-PetField 'focusSessionId'
                $until = Read-PetField 'focusUntil'
                Assert-Case ((Read-Result) -ceq "已开始 $minutes 分钟专注。" -and $session -ne [Guid]::Empty -and
                    $session -ne $script:beforeSession -and (Read-PetField 'focusStateVersion') -eq ($script:beforeVersion + 1) -and
                    $until -ge $script:beforeStart.AddMinutes($minutes) -and $until -le [DateTime]::UtcNow.AddMinutes($minutes)) 'Exactly one new session with selected duration must start.'
                $script:durationIndex++
                if ($script:durationIndex -lt $script:durations.Count) {
                    Click-Button $script:focusControls[3]
                    $script:step = 14
                    return
                }

                Start-FocusTestClock
                Click-Button $script:focusControls[2]
                Set-FocusTestTime $until
                Step-FocusPhase
                Assert-Case ((Read-PetField 'pausedSeconds') -gt 0 -and !(Read-PetField 'breakTime')) 'Paused session must not complete.'
                Click-Button $script:focusControls[2]
                $script:verifiedSession = $session
                $script:verifiedDue = Read-PetField 'focusUntil'
                $companion = Read-PetField 'companion'
                $companion.Quiet = $true
                $script:oldMemoryCount = $companion.Memories.Count
                Set-FocusTestTime $script:verifiedDue
                Step-FocusPhase
                $script:step = 151
            }
            151 {
                if ((Read-PetField 'speechText').Text -cne '专注完成，休息五分钟。') { return }
                $policy = Read-PetField 'proactivePolicy'
                $consumed = $policy.GetType().GetField('consumedEvents', $flags).GetValue($policy)
                $companion = Read-PetField 'companion'
                Assert-Case ((Read-PetField 'focusSessionId') -eq $script:verifiedSession -and
                    (Read-PetField 'focusUntil') -eq $script:verifiedDue.AddMinutes(5) -and
                    (Read-PetField 'breakTime') -and $consumed.Contains($script:verifiedSession) -and
                    $companion.Memories.Count -eq ($script:oldMemoryCount + 1)) 'Tool session must feed the original completion event and quiet-mode notice.'
                Step-FocusPhase
                Assert-Case ($companion.Memories.Count -eq ($script:oldMemoryCount + 1)) 'Repeated completion must not append a second event.'
                Set-FocusTestTime $script:verifiedDue.AddMinutes(5)
                Step-FocusPhase
                $script:step = 152
            }
            152 {
                if ((Read-PetField 'speechText').Text -cne '休息结束。') { return }
                Assert-Case ((Read-PetField 'focusUntil') -eq [DateTime]::MinValue) 'Original rest phase must complete.'
                $clockField.SetValue($pet, $realClock)
                $type.GetField('lastReminderPowerSample', $flags).SetValue($pet, $realClock.DynamicInvoke())
                $script:step = 16
            }
            16 {
                $entries = @(Read-Audit | Where-Object { $_.tool -eq 'start_focus' })
                if ($entries.Count -lt 10) { return }
                $started = @($entries | Where-Object { $_.decision -eq 'approved_confirmation' -and $_.result -eq 'success' })
                Assert-Case ($entries.Count -eq 10 -and $started.Count -eq 3 -and
                    @($entries | Where-Object { @($_.PSObject.Properties).Count -ne 6 -or $_.access -ne 'write' }).Count -eq 0) 'Audit must record three confirmed starts and seven denials using the six fields.'
                [Console]::WriteLine('PASS: focus preview, dispatcher version and busy checks, one-shot starts, original completion event and five-minute rest.')
                Add-Type -ReferencedAssemblies System.Net.Http -TypeDefinition @'
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

public sealed class FocusProposalProbe : HttpMessageHandler
{
    private readonly TaskCompletionSource<HttpResponseMessage> response = new TaskCompletionSource<HttpResponseMessage>();
    public int Calls { get; private set; }
    public string LastBody { get; private set; }
    public string ImmediateResponse { get; set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Calls++;
        LastBody = request.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        if (ImmediateResponse != null)
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ImmediateResponse) });
        return response.Task;
    }

    public void Complete()
    {
        response.SetResult(new HttpResponseMessage(HttpStatusCode.OK) {
            Content = new StringContent("{\"choices\":[{\"message\":{\"content\":\"{\\\"name\\\":\\\"start_focus\\\",\\\"arguments\\\":{}}\"}}]}")
        });
    }
}
'@
                $script:probe = [FocusProposalProbe]::new()
                $client = [Net.Http.HttpClient]::new($script:probe)
                $model = $assembly.GetType('PersonaModel').GetConstructor(@([Net.Http.HttpClient])).Invoke(@($client))
                $type.GetField('personaModel', $flags).SetValue($pet, $model)
                $settings = (Read-PetField 'identities').Data
                $settings.Endpoint = 'https://localhost:9999/v1/chat/completions'
                $settings.Model = 'wpf-focus-probe'
                Click-Button $script:focusControls[0]
                Assert-FocusBusy '专注中'
                Assert-Case ($script:probe.Calls -eq 0) 'Busy before proposal must generate zero model requests.'
                Click-Button $script:focusControls[3]
                Send-Question '开始专注'
                Assert-Case ($script:probe.Calls -eq 1 -and (Read-PetField 'socialRequest') -and !(Focus-Preview)) 'Idle must wait for the pending model proposal.'
                Click-Button $script:focusControls[1]
                $script:manualSession = Read-PetField 'focusSessionId'
                $script:manualDeadline = Read-PetField 'focusUntil'
                $script:probe.Complete()
                $script:step = 17
            }
            17 {
                if (Read-PetField 'socialRequest') { return }
                Assert-Case (!(Focus-Preview) -and (Read-Result).Contains('专注中') -and $script:probe.Calls -eq 1 -and
                    (Read-PetField 'focusSessionId') -eq $script:manualSession -and (Read-PetField 'focusUntil') -eq $script:manualDeadline) 'Busy after the model proposal must block preview and preserve the manual session.'
                [Console]::WriteLine('PASS: WPF checks focus state before simulated HTTP and again before opening preview.')
                $settings = (Read-PetField 'identities').Data
                $settings.Endpoint = 'http://localhost:9999/v1/chat/completions'
                Click-Button $script:focusControls[3]
                Send-Question '开始专注'
                Assert-Case ((Read-Result).Contains('本地数据政策已阻止请求') -and $script:probe.Calls -eq 1) 'Policy rejection must stop before mock transport.'
                $companion = Read-PetField 'companion'
                $companion.City = 'synthetic'
                $companion.Latitude = 999
                $type.GetMethod('RefreshWeather', $flags).Invoke($pet, @())
                Assert-Case ((Read-PetField 'weatherSummary').Contains('本地数据政策已阻止请求')) 'Weather denial must reach local status.'
                $companion.City = $null
                (Read-PetField 'companionWindow').Close()
                $settings.Model = ''
                $settings.Endpoint = ''
                $script:renameId = [Guid]::NewGuid()
                $script:renameDate = [DateTime]::Today.AddDays(-1).ToString('yyyy-MM-dd')
                $fixtures = @(
                    @{ RequestId = $script:renameId; Title = '原标题测试'; Date = $script:renameDate }
                    @{ RequestId = [Guid]::NewGuid(); Title = '明日事项'; Date = [DateTime]::Today.AddDays(1).ToString('yyyy-MM-dd')
                        TitleRevision = 2; CreatedTitle = '不得展示的创建标题' }
                    @{ RequestId = [Guid]::NewGuid(); Title = '已完成事项'; Date = $script:renameDate; Completed = $true }
                )
                [IO.File]::WriteAllText($todoPath, (ConvertTo-Json -InputObject $fixtures -Compress))
                $script:beforeRename = (Get-FileHash -LiteralPath $todoPath).Hash
                Send-Question '修改待办标题？'
                $script:step = 18
            }
            { $_ -in 18,19 } {
                $preview = Rename-Preview
                if (!$preview) { return }
                $panel = $preview.Content
                $choices = $panel.Children[1]
                $entry = $panel.Children[4]
                $buttons = $panel.Children[5].Children
                Assert-Case ($choices.Items.Count -eq 2 -and $choices.Items[1].Contains('明日事项') -and
                    !$choices.Items[1].Contains('不得展示的创建标题') -and !$entry.IsEnabled -and !$buttons[0].IsEnabled) 'Rename candidates must include all dates of unfinished rows only, with no private metadata.'
                $choices.SelectedIndex = 0
                Assert-Case ($panel.Children[2].Text.Contains('原标题测试') -and $panel.Children[2].Text.Contains($script:renameDate) -and
                    $entry.Text -ceq '原标题测试' -and !$buttons[0].IsEnabled) 'Original text and read-only date must be visible and unchanged title disabled.'
                $entry.Text = '    '
                Assert-Case (!$buttons[0].IsEnabled) 'Blank title must disable confirmation.'
                $entry.Text = "多行`n标题"
                Assert-Case (!$buttons[0].IsEnabled) 'Multiline title must disable confirmation.'
                $entry.Text = '修改后标题'
                Assert-Case ($buttons[0].IsEnabled) 'Valid new title must enable confirmation.'
                if ($script:step -eq 18) {
                    Click-Button $buttons[2]
                    Assert-Case ((Get-FileHash -LiteralPath $todoPath).Hash -eq $script:beforeRename) 'Cancel must not write.'
                    Send-Question '修改待办标题'
                } else {
                    Click-Button $buttons[0]
                }
                $script:step++
            }
            20 {
                if (Read-PetField 'todoPreviewOpen') { return }
                $saved = [IO.File]::ReadAllText($todoPath) | ConvertFrom-Json
                Assert-Case ($saved[0].Title -ceq '修改后标题' -and $saved[0].Date -ceq $script:renameDate -and
                    $saved[0].CreatedTitle -ceq '原标题测试' -and $saved[0].TitleRevision -eq 1 -and !$saved[0].Completed -and
                    $saved[1].TitleRevision -eq 2 -and (Read-Result) -ceq '已修改待办标题。') 'UI writes only the selected title and preserves creation identity.'
                Send-Question '完成待办'
                $script:step = 21
            }
            21 {
                $preview = @($app.Windows | Where-Object { $_.Title -eq '确认完成待办' })[0]
                if (!$preview) { return }
                $preview.Content.Children[1].SelectedIndex = 0
                Rename-WhilePreviewOpen $script:renameId '并发修改'
                Rename-WhilePreviewOpen $script:renameId '修改后标题'
                $script:afterRevert = (Get-FileHash -LiteralPath $todoPath).Hash
                Click-Button $preview.Content.Children[2].Children[0]
                $script:step = 22
            }
            22 {
                if (Read-PetField 'todoPreviewOpen') { return }
                Assert-Case ((Read-Result).Contains('重新预览') -and (Get-FileHash -LiteralPath $todoPath).Hash -eq $script:afterRevert) 'A real completion preview opened before rename and revert must be rejected.'
                [Console]::WriteLine('PASS: WPF title-only preview, cancel and confirmation, plus stale completion after approved rename and revert.')
                $settings = (Read-PetField 'identities').Data
                $settings.Endpoint = 'https://localhost:9999/v1/chat/completions'
                $settings.Model = 'synthetic'
                $reply = @{ text = 'synthetic reply'; name = 'synthetic'; prompt = 'synthetic profile' } | ConvertTo-Json -Compress
                $script:probe.ImmediateResponse = @{ choices = @(@{ message = @{ content = $reply } }) } | ConvertTo-Json -Depth 5 -Compress
                $identity = Read-PetField 'identities'
                $identity.MemoryFor($identity.Active.Id).AddNote('SENTINEL_NOTE')
                $consent = Read-PetField 'chatNotesOption'
                Assert-Case ($consent.IsChecked -eq $false) 'Chat note consent must default off.'
                $consent.IsChecked = $true
                Click-Button $consent
                Send-Question 'SENTINEL_CHAT'
                Assert-Case ($script:probe.LastBody.Contains('SENTINEL_CHAT') -and $script:probe.LastBody.Contains('SENTINEL_NOTE') -and
                    !$script:probe.LastBody.Contains($title) -and !$script:probe.LastBody.Contains('修改后标题')) 'Chat must use active memory and exclude displayed tool results.'
                (Read-PetField 'personaPrompt').Text = 'SENTINEL_PREVIEW'
                $type.GetMethod('PreviewPersona', $flags).Invoke($pet, @())
                Assert-Case ($script:probe.LastBody.Contains('SENTINEL_PREVIEW') -and !$script:probe.LastBody.Contains('SENTINEL_CHAT') -and !$script:probe.LastBody.Contains('SENTINEL_NOTE')) 'Preview must use only the draft and fixed example.'
                (Read-PetField 'personaIdea').Text = 'SENTINEL_IDEA'
                $type.GetMethod('GeneratePersona', $flags).Invoke($pet, @())
                Assert-Case ($script:probe.LastBody.Contains('SENTINEL_IDEA') -and !$script:probe.LastBody.Contains('SENTINEL_PREVIEW') -and !$script:probe.LastBody.Contains('SENTINEL_CHAT')) 'Generation must use only submitted idea.'
                $script:step = 23
            }
            23 {
                if (Read-PetField 'socialRequest') { return }
                $identity = Read-PetField 'identities'
                $settings = $identity.Data
                $settings.Proactive = $true
                $settings.Timer = $true
                $settings.Quiet = $false
                $context = $type.GetMethod('SocialContext', $flags).Invoke($pet, @())
                $type.GetMethod('RunSocial', $flags).Invoke($pet, @($identity.Active, $context, 'timer-1', $true))
                Assert-Case ($script:probe.LastBody.Contains('timer-1') -and !$script:probe.LastBody.Contains('SENTINEL_')) 'Proactive chat must use only the fixed trigger.'
                [Console]::WriteLine('PASS: WPF outbound chat, proactive, preview, generation and local model/weather denial.')
                $script:exitCode = 0
                $timer.Stop()
                (Read-PetField 'personalityWindow').Close()
                $pet.Close()
                $app.Shutdown()
            }
        }
    } catch {
        [Console]::Error.WriteLine($_.Exception.Message + $_.ScriptStackTrace)
        $script:exitCode = 1
        $timer.Stop()
        $app.Shutdown()
    }
})
$timer.Start()
[void]$app.Run()
exit $script:exitCode
