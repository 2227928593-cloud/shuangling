param(
    [ValidateSet('interrupt', 'resume')]
    [string]$Case,
    [string]$DataDirectory
)

$ErrorActionPreference = 'Stop'
$latestTitle = '确认后中断的最新草稿'
$firstTitle = '上一版草稿'

function Assert-Case($condition, $message) {
    if (!$condition) { throw $message }
}

function Read-Todos($directory) {
    $file = Join-Path $directory 'todos.json'
    if (Test-Path -LiteralPath $file) {
        Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json
    }
}

function Read-Draft($directory) {
    $files = @(Get-ChildItem -LiteralPath $directory -Filter 'todo-draft-*.json')
    if ($files.Count -eq 1) {
        Get-Content -LiteralPath $files[0].FullName -Raw -Encoding UTF8 | ConvertFrom-Json
    }
}

function Run-WpfCase {
    Add-Type -AssemblyName PresentationFramework, UIAutomationProvider
    $assembly = [Reflection.Assembly]::LoadFrom((Join-Path $DataDirectory '大肥龙桌宠.exe'))
    $type = $assembly.GetType('ShuanglingDesktop', $true)
    $flags = [Reflection.BindingFlags]'Instance,NonPublic'
    $app = New-Object Windows.Application
    $app.ShutdownMode = [Windows.ShutdownMode]::OnExplicitShutdown
    $pet = [Activator]::CreateInstance($type, $true)

    function Read-PetField($name) { $type.GetField($name, $flags).GetValue($pet) }

    function Invoke-Button($button) {
        Assert-Case $button.IsEnabled "Button '$($button.Content)' is disabled before invocation."
        $peer = [Windows.Automation.Peers.ButtonAutomationPeer]::new($button)
        $method = [Windows.Automation.Provider.IInvokeProvider].GetMethod('Invoke')
        [void]$method.Invoke($peer, @())
    }

    function Write-Evidence($value) {
        $target = Join-Path $DataDirectory "$Case.json"
        [IO.File]::WriteAllText($target + '.pending', ($value | ConvertTo-Json -Compress))
        [IO.File]::Move($target + '.pending', $target)
    }

    $store = Read-PetField 'todos'
    $gate = $store.GetType().GetField('gate', $flags).GetValue($store)
    $pet.Show()
    (Read-PetField 'timer').Stop()
    [void]$type.GetMethod('OpenPersonality', $flags).Invoke($pet, @())
    $window = Read-PetField 'personalityWindow'
    $tabs = $window.Content.Children[1]
    $tabs.SelectedIndex = 1
    $window.UpdateLayout()
    $chat = $tabs.Items[1].Content.Children[1].Content

    $script:step = 0
    $script:storeLocked = $false
    $script:exitCode = 0
    $timer = [Windows.Threading.DispatcherTimer]::new()
    $timer.Interval = [TimeSpan]::FromMilliseconds(25)
    $timer.add_Tick({
        try {
            $dialog = @($app.Windows | Where-Object { $_.Title -eq '确认添加待办' -and $_.IsVisible })[0]
            if ($dialog) {
                $entry = $dialog.Content.Children[2]
                $confirm = $dialog.Content.Children[3].Children[0]
                $status = $dialog.Content.Children[4]
            }
            if ($Case -eq 'interrupt') {
                if (!$dialog) { return }
                switch ($script:step) {
                    0 {
                        $entry.Text = $firstTitle
                        $script:step = 1
                    }
                    1 {
                        if (!$confirm.IsEnabled) { return }
                        Assert-Case ((Read-Draft $DataDirectory).Title -ceq $firstTitle) 'First draft version was not persisted.'
                        $entry.Text = $latestTitle
                        $script:step = 2
                    }
                    2 {
                        if (!$confirm.IsEnabled) { return }
                        $script:latest = Read-Draft $DataDirectory
                        Assert-Case ($script:latest.Title -ceq $latestTitle) 'Confirm enabled before the latest edit persisted.'
                        Assert-Case (@(Read-Todos $DataDirectory).Count -eq 0) 'Unexpected todo before confirmation.'
                        # Hold the production store gate only after checkpointing so the accepted write cannot commit.
                        [Threading.Monitor]::Enter($gate)
                        $script:storeLocked = $true
                        Invoke-Button $confirm
                        $script:step = 3
                    }
                    3 {
                        $write = Read-PetField 'todoWrite'
                        if (!$write) { return }
                        Assert-Case (!$write.IsCompleted -and !$confirm.IsEnabled -and $status.Text -ceq '正在保存…') 'The click did not enter the real pending write state.'
                        Assert-Case (@(Read-Todos $DataDirectory).Count -eq 0) 'The write committed before interruption.'
                        Write-Evidence @{
                            ClickAccepted = $true
                            WritePending = $true
                            TodosBeforeKill = 0
                            RequestId = $script:latest.RequestId
                            Title = $script:latest.Title
                            Date = $script:latest.Date
                        }
                        $timer.Stop()
                        # The parent will terminate this child while the gate is still held.
                    }
                }
            } elseif ($script:step -eq 0 -and $dialog -and $confirm.IsEnabled) {
                $accepted = Get-Content -LiteralPath (Join-Path $DataDirectory 'interrupt.json') -Raw -Encoding UTF8 | ConvertFrom-Json
                $draft = Read-Draft $DataDirectory
                Assert-Case ($entry.Text -ceq $latestTitle -and $draft.RequestId -eq $accepted.RequestId -and $draft.Date -eq $accepted.Date) 'Resume did not retain the latest title, request ID and date.'
                Assert-Case ($status.Text.Contains('请重新确认')) 'Preview does not request a fresh confirmation.'
                Assert-Case (@(Read-Todos $DataDirectory).Count -eq 0 -and $null -eq (Read-PetField 'todoWrite')) 'Resume replayed the previous authorization.'
                $script:reconfirmAfter = [DateTime]::UtcNow.AddMilliseconds(200)
                $script:step = 1
            } elseif ($script:step -eq 1 -and [DateTime]::UtcNow -ge $script:reconfirmAfter) {
                Assert-Case ($dialog -and $confirm.IsEnabled -and @(Read-Todos $DataDirectory).Count -eq 0 -and $null -eq (Read-PetField 'todoWrite')) 'A todo appeared without a second click.'
                Invoke-Button $confirm
                $script:step = 2
            } elseif ($script:step -eq 2 -and !$dialog) {
                $todos = @(Read-Todos $DataDirectory)
                $accepted = Get-Content -LiteralPath (Join-Path $DataDirectory 'interrupt.json') -Raw -Encoding UTF8 | ConvertFrom-Json
                Assert-Case ($todos.Count -eq 1 -and $todos[0].Title -ceq $latestTitle -and
                    $todos[0].RequestId -eq $accepted.RequestId -and $todos[0].Date -eq $accepted.Date) 'Reconfirmation did not persist exactly one matching todo.'
                Assert-Case ((Read-PetField 'taskQueryResult').Text.Contains('已保存待办')) 'UI did not report the completed write.'
                Write-Evidence @{ Reconfirmed = $true; TodosAfterConfirm = $todos.Count }
                $timer.Stop()
                $pet.Close()
                $app.Shutdown()
            }
        } catch {
            [IO.File]::WriteAllText((Join-Path $DataDirectory "$Case.error"), $_.ToString())
            $script:exitCode = 1
            $timer.Stop()
            if ($script:storeLocked) { [Threading.Monitor]::Exit($gate) }
            $app.Shutdown()
        }
    })
    $timer.Start()
    [void]$window.Dispatcher.BeginInvoke([Action]{ Invoke-Button ($chat.Children.Children | Where-Object { $_.Content -eq '添加明日待办' }) })
    [void]$app.Run()
    exit $script:exitCode
}

if ($Case) {
    Run-WpfCase
    return
}

$dist = Join-Path (Split-Path -Parent $PSScriptRoot) 'dist'
$build = Join-Path $dist '大肥龙桌宠.exe'
Assert-Case (Test-Path -LiteralPath $build -PathType Leaf) 'Run build.ps1 before the WPF interrupt test.'
$DataDirectory = Join-Path $dist ('todo-interrupt-test-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($DataDirectory)
$children = @()

function Start-WpfChild($name) {
    $hostExe = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $launch = @('-NoProfile', '-STA', '-ExecutionPolicy', 'Bypass', '-File', ('"' + $PSCommandPath + '"'),
        '-Case', $name, '-DataDirectory', ('"' + $DataDirectory + '"'))
    Start-Process -FilePath $hostExe -ArgumentList $launch -PassThru -WindowStyle Hidden
}

function Wait-Evidence($name, $process) {
    $file = Join-Path $DataDirectory "$name.json"
    $failure = Join-Path $DataDirectory "$name.error"
    $until = [DateTime]::UtcNow.AddSeconds(15)
    while (!(Test-Path -LiteralPath $file) -and [DateTime]::UtcNow -lt $until) {
        if (Test-Path -LiteralPath $failure) { throw (Get-Content -LiteralPath $failure -Raw -Encoding UTF8) }
        if ($process.HasExited) { throw "WPF case '$name' exited early with code $($process.ExitCode)." }
        Start-Sleep -Milliseconds 40
    }
    Assert-Case (Test-Path -LiteralPath $file) "Timed out waiting for WPF case '$name'."
    Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json
}

try {
    Copy-Item -LiteralPath $build -Destination $DataDirectory
    $interrupted = Start-WpfChild 'interrupt'
    $children += $interrupted
    $accepted = Wait-Evidence 'interrupt' $interrupted
    Assert-Case ($accepted.ClickAccepted -and $accepted.WritePending -and $accepted.TodosBeforeKill -eq 0) 'Missing proof of an accepted, uncommitted write.'
    Write-Output "PASS: enabled confirmation was accepted for $($accepted.RequestId); UI shows saving, write is pending, committed todos = 0."
    $interrupted.Kill()
    Assert-Case ($interrupted.WaitForExit(5000)) 'The isolated WPF process did not terminate.'
    Assert-Case (@(Read-Todos $DataDirectory).Count -eq 0) 'A todo was committed by the interrupted process.'

    $resumed = Start-WpfChild 'resume'
    $children += $resumed
    $result = Wait-Evidence 'resume' $resumed
    Assert-Case ($resumed.WaitForExit(5000) -and $resumed.ExitCode -eq 0) 'The recovery WPF process did not exit normally.'
    Assert-Case ($result.Reconfirmed -and $result.TodosAfterConfirm -eq 1 -and
        @(Read-Todos $DataDirectory).Count -eq 1) 'Expected one persisted todo after a new confirmation.'
    Write-Output 'PASS: restarted WPF restored the latest draft with zero committed todos; a new confirmation persisted exactly one todo.'
} finally {
    foreach ($process in $children) {
        if (!$process.HasExited) { $process.Kill(); [void]$process.WaitForExit(5000) }
    }
    Get-ChildItem -LiteralPath $DataDirectory -File | ForEach-Object { Remove-Item -LiteralPath $_.FullName }
    if (!(Get-ChildItem -LiteralPath $DataDirectory -Force)) { Remove-Item -LiteralPath $DataDirectory }
}
