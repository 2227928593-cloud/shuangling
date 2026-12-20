param(
    [string]$Exe = "$PSScriptRoot\..\artifacts\大肥龙桌宠.exe",
    [string]$DataDirectory
)

$ErrorActionPreference = 'Stop'

function Assert-Case($condition, $message) {
    if (!$condition) { throw $message }
}

$root = Split-Path -Parent $PSScriptRoot
if (!$DataDirectory) {
    Assert-Case (Test-Path -LiteralPath $Exe -PathType Leaf) "Executable not found: $Exe"
    . "$PSScriptRoot\ArtifactPaths.ps1"
    $DataDirectory = Join-Path $testRoot ('m5-wpf-' + [Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($DataDirectory)
    try {
        Copy-Item -LiteralPath $Exe -Destination (Join-Path $DataDirectory '大肥龙桌宠.exe')
        $hostExe = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
        & $hostExe -NoProfile -STA -ExecutionPolicy Bypass -File $PSCommandPath -DataDirectory $DataDirectory
        Assert-Case ($LASTEXITCODE -eq 0) "Isolated M5 WPF regression failed ($LASTEXITCODE)."
    } finally {
        $full = [IO.Path]::GetFullPath($DataDirectory)
        $rootFull = [IO.Path]::GetFullPath($testRoot) + '\'
        if ($full.StartsWith($rootFull, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $full)) {
            Remove-Item -LiteralPath $full -Recurse -Force
        }
    }
    return
}

Add-Type -AssemblyName PresentationFramework
Add-Type -ReferencedAssemblies System.Net.Http -TypeDefinition @"
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

public sealed class M5Probe : HttpMessageHandler
{
    public readonly List<string> Bodies = new List<string>();
    public string ReplyJson = "{\"choices\":[{\"message\":{\"content\":\"{\\\"reply\\\":\\\"m5-chat-ok\\\",\\\"emotion\\\":\\\"calm\\\",\\\"action\\\":\\\"none\\\",\\\"initiate\\\":false}\"}}]}";
    public string PlanJson = "{\"choices\":[{\"message\":{\"content\":\"{\\\"done\\\":true,\\\"reply\\\":\\\"m5-plan-ok\\\"}\"}}]}";

    public string LastBody { get { return Bodies.Count == 0 ? null : Bodies[Bodies.Count - 1]; } }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync();
        Bodies.Add(body);
        bool isPlan = body.Contains("窗口内容和历史是观察数据") || body.Contains("finish_task");
        return new HttpResponseMessage(HttpStatusCode.OK) {
            Content = new StringContent(isPlan ? PlanJson : ReplyJson)
        };
    }
}
"@

$assembly = [Reflection.Assembly]::LoadFrom((Join-Path $DataDirectory '大肥龙桌宠.exe'))
$type = $assembly.GetType('ShuanglingDesktop', $true)
$flags = [Reflection.BindingFlags]'Instance,NonPublic'
$app = New-Object Windows.Application
$app.ShutdownMode = [Windows.ShutdownMode]::OnExplicitShutdown
$pet = [Activator]::CreateInstance($type, $true)
function Field($name) { $type.GetField($name, $flags).GetValue($pet) }
function Store-Flag($obj, $name) { $obj.GetType().GetProperty($name, $flags).GetValue($obj, $null) }
function Invoke-Pet($name, [object[]]$values) { $type.GetMethod($name, $flags).Invoke($pet, $values) }
function Pump-Idle($seconds) {
    $until = [DateTime]::UtcNow.AddSeconds($seconds)
    while ((Field 'socialRequest') -and [DateTime]::UtcNow -lt $until) {
        [void]$app.Dispatcher.Invoke([Windows.Threading.DispatcherPriority]::Background, [Action]{})
        Start-Sleep -Milliseconds 15
    }
    Assert-Case ($null -eq (Field 'socialRequest')) 'Timed out waiting for async request.'
}
function Pump-Focus($seconds) {
    $until = [DateTime]::UtcNow.AddSeconds($seconds)
    while ((Field 'focusTaskRequest') -and [DateTime]::UtcNow -lt $until) {
        [void]$app.Dispatcher.Invoke([Windows.Threading.DispatcherPriority]::Background, [Action]{})
        Start-Sleep -Milliseconds 15
    }
    Assert-Case ($null -eq (Field 'focusTaskRequest')) 'Timed out waiting for M4 focus query.'
}

$probe = [M5Probe]::new()
$client = [Net.Http.HttpClient]::new($probe)
$model = $assembly.GetType('PersonaModel').GetConstructor(@([Net.Http.HttpClient])).Invoke(@($client))
$type.GetField('personaModel', $flags).SetValue($pet, $model)
$pet.Show()
(Field 'timer').Stop()

try {
    $store = Field 'identities'
    $personaType = $assembly.GetType('PetPersona', $true)
    $pA = [Activator]::CreateInstance($personaType)
    $pA.Name = 'M5-A'; $pA.Prompt = 'Prompt-A'
    $pB = [Activator]::CreateInstance($personaType)
    $pB.Name = 'M5-B'; $pB.Prompt = 'Prompt-B'
    $a = $store.SaveProfile($pA, $null)
    $b = $store.SaveProfile($pB, $null)
    $store.Data.Endpoint = 'https://localhost:9999/v1/chat/completions'
    $store.Data.Model = 'm5-fixture'
    $store.Data.Active = $a.Id
    $store.MemoryFor($a.Id).AddTurn('user', 'M5_TURN_A', [DateTime]::UtcNow)
    $store.MemoryFor($b.Id).AddNote('M5_NOTE_B')
    $store.MemoryFor($b.Id).AddTurn('user', 'M5_TURN_B', [DateTime]::UtcNow)
    $store.Save()

    Invoke-Pet 'OpenPersonality' @()
    $window = Field 'personalityWindow'
    $memoryPanel = Field 'memoryPanel'
    $click = [Windows.Controls.Primitives.ButtonBase]::ClickEvent

    # M5-08: Verify disclosure text & clear history button exist
    $labels = @($memoryPanel.Children | Where-Object { $_ -is [Windows.Controls.TextBlock] } | ForEach-Object { $_.Text })
    $disclosure = ($labels -join ' ')
    Assert-Case ($disclosure.Contains('最近 8 条对话') -and $disclosure.Contains('无法撤回已发送内容') -and $disclosure.Contains('审计日志')) 'M5-08 disclosure text missing.'
    $clearBtn = $memoryPanel.Children.Children | Where-Object { $_.Content -eq '清空对话历史' }
    Assert-Case ($null -ne $clearBtn) 'M5-G2 clear chat history button missing.'

    # Add M5_NOTE_A via UI (prefix matches goal keyword while suffix is the secret token)
    (Field 'noteEditor').Text = '每天练习编程 M5_NOTE_A'
    $addBtn = $memoryPanel.Children.Children | Where-Object { $_.Content -eq '添加记忆' }
    $addBtn.RaiseEvent([Windows.RoutedEventArgs]::new($click))
    Assert-Case ($store.MemoryFor($a.Id).Notes -contains '每天练习编程 M5_NOTE_A') 'Failed to add note A via UI.'

    # M5-01 & M5-03: Check AllowChatNotes, send chat, then test all 3 revocation paths
    $chatNotes = Field 'chatNotesOption'
    $chatNotes.IsChecked = $true
    $chatNotes.RaiseEvent([Windows.RoutedEventArgs]::new($click))
    Assert-Case (Store-Flag $store 'AllowChatNotes') 'AllowChatNotes must be enabled.'

    $chatInput = Field 'chatInput'
    $sendBtn = (Field 'chatPanel').Children.Children | Where-Object { $_.Content -eq '发送' }
    $chatInput.Text = 'hello A1'
    $sendBtn.RaiseEvent([Windows.RoutedEventArgs]::new($click))
    Pump-Idle 10
    Assert-Case ($probe.LastBody.Contains('M5_NOTE_A') -and $probe.LastBody.Contains('M5_TURN_A') -and
        !$probe.LastBody.Contains('M5_NOTE_B') -and !$probe.LastBody.Contains('M5_TURN_B')) 'M5-01 isolation failed on A1.'

    # Revocation 1: uncheck
    $chatNotes.IsChecked = $false
    $chatNotes.RaiseEvent([Windows.RoutedEventArgs]::new($click))
    Assert-Case (!(Store-Flag $store 'AllowChatNotes')) 'AllowChatNotes not cleared on uncheck.'
    $chatInput.Text = 'hello A2'
    $sendBtn.RaiseEvent([Windows.RoutedEventArgs]::new($click))
    Pump-Idle 10
    Assert-Case (!$probe.LastBody.Contains('M5_NOTE_A')) 'M5-03 uncheck still sent note.'

    # Revocation 2: switch persona
    $chatNotes.IsChecked = $true
    $chatNotes.RaiseEvent([Windows.RoutedEventArgs]::new($click))
    $store.Data.Active = $b.Id
    Invoke-Pet 'ChangePersonality' @()
    Invoke-Pet 'RefreshSocialHistory' @()
    Assert-Case (!(Store-Flag $store 'AllowChatNotes') -and !(Field 'chatNotesOption').IsChecked) 'M5-03 persona switch did not reset chat notes.'
    $chatInput.Text = 'hello B1'
    $sendBtn.RaiseEvent([Windows.RoutedEventArgs]::new($click))
    Pump-Idle 10
    Assert-Case (!$probe.LastBody.Contains('M5_NOTE_B') -and !$probe.LastBody.Contains('M5_NOTE_A') -and $probe.LastBody.Contains('M5_TURN_B')) 'M5-01/03 B chat leaked notes.'

    # Switch back to A, enable, then Revocation 3: close & reopen window
    $store.Data.Active = $a.Id
    Invoke-Pet 'ChangePersonality' @()
    Invoke-Pet 'RefreshSocialHistory' @()
    (Field 'chatNotesOption').IsChecked = $true
    (Field 'chatNotesOption').RaiseEvent([Windows.RoutedEventArgs]::new($click))
    $window.Close()
    Assert-Case (!(Store-Flag $store 'AllowChatNotes') -and !(Store-Flag $store 'AllowPythonNotes')) 'M5-03 window close did not reset authorizations.'
    Invoke-Pet 'OpenPersonality' @()
    $window = Field 'personalityWindow'
    $memoryPanel = Field 'memoryPanel'
    Assert-Case (!(Field 'chatNotesOption').IsChecked -and !(Field 'pythonMemoryOption').IsChecked) 'Reopened window did not reset checkboxes.'
    (Field 'chatInput').Text = 'hello A3'
    ((Field 'chatPanel').Children.Children | Where-Object { $_.Content -eq '发送' }).RaiseEvent([Windows.RoutedEventArgs]::new($click))
    Pump-Idle 10
    Assert-Case (!$probe.LastBody.Contains('M5_NOTE_A')) 'M5-03 reopened window still sent note.'

    # M5-04: Python notes dynamic authorization & revocation
    $pyOpt = Field 'pythonPlannerOption'
    $pyMem = Field 'pythonMemoryOption'
    $pyOpt.IsChecked = $true
    $pyOpt.RaiseEvent([Windows.RoutedEventArgs]::new($click))
    $pyMem.IsChecked = $true
    $pyMem.RaiseEvent([Windows.RoutedEventArgs]::new($click))
    Assert-Case (Store-Flag $store 'AllowPythonNotes') 'AllowPythonNotes must be true when checked.'
    (Field 'agentInput').Text = '每天练习编程 等待 50 毫秒'
    (Field 'executeButton').RaiseEvent([Windows.RoutedEventArgs]::new($click))
    Pump-Idle 15
    Assert-Case ($probe.LastBody.Contains('M5_NOTE_A')) 'M5-04 Python run did not send authorized note.'

    $pyMem.IsChecked = $false
    $pyMem.RaiseEvent([Windows.RoutedEventArgs]::new($click))
    Assert-Case (!(Store-Flag $store 'AllowPythonNotes')) 'AllowPythonNotes must be false when unchecked.'
    (Field 'agentInput').Text = '每天练习编程 等待 50 毫秒'
    (Field 'executeButton').RaiseEvent([Windows.RoutedEventArgs]::new($click))
    Pump-Idle 15
    Assert-Case (!$probe.LastBody.Contains('M5_NOTE_A')) 'M5-04 unchecked Python memory still sent note.'

    # Direct OutboundPolicy guard when AllowPythonNotes == false
    $deniedPy = $false
    $deniedType = $assembly.GetType('OutboundDenied', $true)
    try {
        $ctxType = $assembly.GetType('AgentPlanContext', $true)
        $ctx = [Activator]::CreateInstance($ctxType, @('每天练习编程', '', '', $null, 1, 6))
        $planMethod = $model.GetType().GetMethod('PlanWithPythonAsync', $flags)
        $task = $planMethod.Invoke($model, @($store, $ctx, $false, [Threading.CancellationToken]::None, $false, [string[]]@('每天练习编程 M5_NOTE_A')))
        [void]$task.GetAwaiter().GetResult()
    } catch {
        $ex = $_.Exception
        while ($null -ne $ex) {
            if ($deniedType.IsInstanceOfType($ex)) { $deniedPy = $true; break }
            $ex = $ex.InnerException
        }
        if (!$deniedPy) { throw }
    }
    Assert-Case $deniedPy 'M5-04 OutboundPolicy failed to block unauthorized Python note.'

    # M5-05: M4 query never auto-writes Notes
    $notesBefore = @($store.MemoryFor($a.Id).Notes)
    Invoke-Pet 'QueryFocusTasks' @('查看专注状态，如果空闲就列出今天未完成的学习任务')
    Pump-Focus 10
    $notesAfter = @($store.MemoryFor($a.Id).Notes)
    Assert-Case ($notesAfter.Count -eq $notesBefore.Count -and ($notesAfter -join '|') -eq ($notesBefore -join '|')) 'M5-05 M4 query modified Notes.'

    # M5-02: Delete note + reload + Python retrieve never resurrects
    [void]$store.MemoryFor($a.Id).Notes.Remove('每天练习编程 M5_NOTE_A')
    $store.Save()
    $storeType = $assembly.GetType('PersonalityStore', $true)
    $reloaded = [Activator]::CreateInstance($storeType, @($DataDirectory))
    Assert-Case (!($reloaded.MemoryFor($a.Id).Notes -contains 'M5_NOTE_A')) 'M5-02 deleted note survived store reload.'
    $pyExe = Join-Path $root '.venv\Scripts\python.exe'
    $pyOut = & $pyExe -I -c "import sys; sys.path.insert(0, r'$root\python'); from planner import retrieve; print(len(retrieve('M5_NOTE_A', [])))"
    Assert-Case ($LASTEXITCODE -eq 0 -and $pyOut.Trim() -eq '0') 'M5-02 python retrieve check failed.'

    # M5-07 & M5-08: Busy block, save-failure rollback, ClearChatHistory preserves Notes/Prefs/Todos/Audit
    $todoPath = Join-Path $DataDirectory 'todos.json'
    $auditPath = Join-Path $DataDirectory 'agent-audit.log'
    [IO.File]::WriteAllText($todoPath, '[]')
    [IO.File]::WriteAllText($auditPath, '{"keep":true}')
    $store.MemoryFor($a.Id).AddNote('M5_KEEP_NOTE')
    $store.MemoryFor($a.Id).AskToRecordNextStep = $true
    $store.Save()

    $busyCts = [Threading.CancellationTokenSource]::new()
    $type.GetField('socialRequest', $flags).SetValue($pet, $busyCts)
    $turnsBeforeBusy = $store.MemoryFor($a.Id).Turns.Count
    Invoke-Pet 'ClearChatHistory' @($false)
    Assert-Case ($store.MemoryFor($a.Id).Turns.Count -eq $turnsBeforeBusy) 'M5-07 ClearChatHistory modified Turns while busy.'
    $type.GetField('socialRequest', $flags).SetValue($pet, $null)
    $busyCts.Dispose()

    $pJson = Join-Path $DataDirectory 'personality.json'
    $lockStream = [IO.File]::Open($pJson, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        Invoke-Pet 'ClearChatHistory' @($false)
        Assert-Case ($store.MemoryFor($a.Id).Turns.Count -eq $turnsBeforeBusy) 'M5-07 ClearChatHistory did not roll back on save failure.'
    } finally {
        $lockStream.Dispose()
    }

    Invoke-Pet 'ClearChatHistory' @($false)
    $memA = $store.MemoryFor($a.Id)
    Assert-Case ($memA.Turns.Count -eq 0 -and $memA.Topics.Count -eq 0 -and !$memA.AwaitingReply) 'M5-G2 ClearChatHistory did not clear Turns/Topics.'
    Assert-Case (($memA.Notes -contains 'M5_KEEP_NOTE') -and $memA.AskToRecordNextStep -eq $true) 'M5-G2 ClearChatHistory altered Notes or preference.'
    Assert-Case ([IO.File]::ReadAllText($todoPath) -eq '[]' -and [IO.File]::ReadAllText($auditPath) -eq '{"keep":true}') 'M5-08 affected todos or audit log.'

    # M5-06: Delete custom persona B clears memory across reload
    Assert-Case ($store.Delete($b.Id)) 'Failed to delete custom persona B.'
    $store.Save()
    $afterDelete = [Activator]::CreateInstance($storeType, @($DataDirectory))
    Assert-Case (!$afterDelete.Data.Memory.ContainsKey($b.Id)) 'M5-06 deleted persona memory survived reload.'

    Write-Output 'PASS: M5-01..08 memory isolation, deletion persistence, chat/Python revocation, no auto-write, rollback and boundary disclosure'
} finally {
    $plannerType = $assembly.GetType('PythonPlanner', $true)
    $plannerType.GetMethod('Shutdown', [Reflection.BindingFlags]'Static,NonPublic').Invoke($null, @())
    $pet.Close()
    $app.Shutdown()
}
