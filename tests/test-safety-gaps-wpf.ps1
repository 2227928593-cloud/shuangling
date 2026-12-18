param(
    [string]$Exe = "$PSScriptRoot\..\dist\大肥龙桌宠.exe",
    [ValidateSet('u009', 'audit')][string]$Case,
    [string]$DataDirectory
)

$ErrorActionPreference = 'Stop'

function Assert-Case($condition, $message) {
    if (!$condition) { throw $message }
}

function Read-Todos($directory) {
    $file = Join-Path $directory 'todos.json'
    if (Test-Path -LiteralPath $file) {
        Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json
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

    $pet.Show()
    (Read-PetField 'timer').Stop()
    [void]$type.GetMethod('OpenPersonality', $flags).Invoke($pet, @())
    $window = Read-PetField 'personalityWindow'
    $window.UpdateLayout()

    $agentTools = Read-PetField 'agentTools'
    $audit = $agentTools.GetType().GetField('audit', $flags).GetValue($agentTools)
    $auditGate = $audit.GetType().GetField('gate', $flags).GetValue($audit)

    $script:step = 0
    $script:auditLocked = $false
    $script:exitCode = 0
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    $timer = [Windows.Threading.DispatcherTimer]::new()
    $timer.Interval = [TimeSpan]::FromMilliseconds(20)
    $timer.add_Tick({
        try {
            if ([DateTime]::UtcNow -gt $deadline) {
                throw "Timed out at case '$Case' step $script:step."
            }
            if ($Case -eq 'u009') {
                $dialog = @($app.Windows | Where-Object { $_.Title -eq '确认添加待办' -and $_.IsVisible })[0]
                if ($script:step -eq 0 -and $dialog) {
                    $entry = $dialog.Content.Children[2]
                    $confirm = $dialog.Content.Children[3].Children[0]
                    if (!$confirm.IsEnabled) { return }
                    Assert-Case ($entry.Text -ceq '测试 U-009 待办') 'Unexpected todo draft title.'
                    [Threading.Monitor]::Enter($auditGate)
                    $script:auditLocked = $true
                    Invoke-Button $confirm
                    $script:step = 1
                } elseif ($script:step -eq 1) {
                    $todos = @(Read-Todos $DataDirectory)
                    $write = Read-PetField 'todoWrite'
                    if ($todos.Count -ne 1 -or $todos[0].Title -cne '测试 U-009 待办') { return }
                    Assert-Case ($null -ne $write -and !$write.IsCompleted) 'Write completed before post-commit presentation check.'
                    [void]$agentTools.SetEnabled('create_todo', $false)
                    [void]$agentTools.SetEnabled('create_todo', $true)
                    [Threading.Monitor]::Exit($auditGate)
                    $script:auditLocked = $false
                    $script:step = 2
                } elseif ($script:step -eq 2 -and !$dialog -and $null -eq (Read-PetField 'todoWrite')) {
                    $todos = @(Read-Todos $DataDirectory)
                    $resultBox = Read-PetField 'taskQueryResult'
                    Assert-Case ($todos.Count -eq 1 -and $todos[0].Title -ceq '测试 U-009 待办') 'Committed todo was not preserved.'
                    Assert-Case ($resultBox.Visibility -eq [Windows.Visibility]::Collapsed -and $resultBox.Text -eq '') 'Stale create_todo result leaked after tool enable version changed.'
                    Write-Evidence @{ CommittedTodos = $todos.Count; Suppressed = $true }
                    $timer.Stop()
                    $pet.Close()
                    $app.Shutdown()
                }
            } else {
                $resultBox = Read-PetField 'taskQueryResult'
                $statusBox = Read-PetField 'personalityStatus'
                if ($resultBox.Visibility -eq [Windows.Visibility]::Visible -and
                    $resultBox.Text -like '*空闲*' -and
                    $statusBox.Text -ceq '本地审计记录不完整，请检查目录写入权限。') {
                    Write-Evidence @{ BusinessVisible = $true; AuditStatus = $statusBox.Text }
                    $timer.Stop()
                    $pet.Close()
                    $app.Shutdown()
                }
            }
        } catch {
            [IO.File]::WriteAllText((Join-Path $DataDirectory "$Case.error"), $_.ToString())
            $script:exitCode = 1
            $timer.Stop()
            if ($script:auditLocked) {
                [Threading.Monitor]::Exit($auditGate)
                $script:auditLocked = $false
            }
            $app.Shutdown()
        }
    })
    $timer.Start()
    if ($Case -eq 'u009') {
        [void]$window.Dispatcher.BeginInvoke([Action]{
            $type.GetMethod('RequestTodo', $flags).Invoke($pet, @('测试 U-009 待办', $null, $false))
        })
    } else {
        [void]$window.Dispatcher.BeginInvoke([Action]{
            $intentType = $type.Assembly.GetType('ToolIntent', $true)
            $type.GetMethod('QueryReadTool', $flags).Invoke($pet, @([Enum]::Parse($intentType, 'GetFocusStatus')))
        })
    }
    [void]$app.Run()
    exit $script:exitCode
}

if ($Case) {
    Run-WpfCase
    return
}

$dist = Join-Path (Split-Path -Parent $PSScriptRoot) 'dist'
Assert-Case (Test-Path -LiteralPath $Exe -PathType Leaf) "Executable not found: $Exe"

function Run-ParentCase($name, $lockAudit) {
    $dir = Join-Path $dist ('safety-wpf-' + $name + '-' + [Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($dir)
    $lockStream = $null
    try {
        Copy-Item -LiteralPath $Exe -Destination (Join-Path $dir '大肥龙桌宠.exe')
        if ($lockAudit) {
            $logPath = Join-Path $dir 'agent-audit.log'
            [IO.File]::WriteAllText($logPath, '')
            $lockStream = [IO.File]::Open($logPath, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
        }
        $hostExe = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
        & $hostExe -NoProfile -STA -ExecutionPolicy Bypass -File $PSCommandPath -Case $name -DataDirectory $dir
        $errFile = Join-Path $dir "$name.error"
        if (Test-Path -LiteralPath $errFile) { throw (Get-Content -LiteralPath $errFile -Raw -Encoding UTF8) }
        Assert-Case ($LASTEXITCODE -eq 0) "WPF safety gap case '$name' failed ($LASTEXITCODE)."
        $evFile = Join-Path $dir "$name.json"
        Assert-Case (Test-Path -LiteralPath $evFile) "Missing evidence for case '$name'."
        return (Get-Content -LiteralPath $evFile -Raw -Encoding UTF8 | ConvertFrom-Json)
    } finally {
        if ($null -ne $lockStream) { $lockStream.Dispose() }
        $full = [IO.Path]::GetFullPath($dir)
        $distFull = [IO.Path]::GetFullPath($dist) + '\'
        if ($full.StartsWith($distFull, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $full)) {
            Remove-Item -LiteralPath $full -Recurse -Force
        }
    }
}

$u009 = Run-ParentCase 'u009' $false
Assert-Case ($u009.CommittedTodos -eq 1 -and $u009.Suppressed) 'U-009 verification failed.'
Write-Output 'PASS: F-001/U-009 preserved committed todo while suppressing stale UI result via TryPresent.'

$auditEv = Run-ParentCase 'audit' $true
Assert-Case ($auditEv.BusinessVisible -and $auditEv.AuditStatus -eq '本地审计记录不完整，请检查目录写入权限。') 'F-002 verification failed.'
Write-Output 'PASS: F-002 kept local read result available and surfaced non-content audit warning.'
