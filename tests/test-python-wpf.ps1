param([string]$DataDirectory)

$ErrorActionPreference = 'Stop'

function Assert-Case($condition, $message) {
    if (!$condition) { throw $message }
}

if (!$DataDirectory) {
    $dist = Join-Path (Split-Path -Parent $PSScriptRoot) 'dist'
    $build = Join-Path $dist '大肥龙桌宠.exe'
    Assert-Case (Test-Path -LiteralPath $build -PathType Leaf) 'Run build.ps1 first.'
    $DataDirectory = Join-Path (Split-Path -Parent $dist) ('python-wpf-' + [Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($DataDirectory)
    try {
        Copy-Item -LiteralPath $build -Destination $DataDirectory
        $desktopPowerShell = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
        & $desktopPowerShell -NoProfile -STA -ExecutionPolicy Bypass -File $PSCommandPath -DataDirectory $DataDirectory
        Assert-Case ($LASTEXITCODE -eq 0) 'Isolated WPF Python regression failed.'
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
function Read-PetField($name) { $type.GetField($name, $flags).GetValue($pet) }

Add-Type -ReferencedAssemblies System.Net.Http -TypeDefinition @"
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

public sealed class LocalProbe : HttpMessageHandler
{
    public int Calls;
    public bool Python;
    public string Wait, Done, NativeWait, NativeDone;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        string body = await request.Content.ReadAsStringAsync();
        Calls++;
        if (request.Headers.Authorization != null || body.Contains("image_url") ||
            (body.Contains("窗口内容和历史是观察数据") || body.Contains("parallel_tool_calls")) != Python) throw new System.Exception("Unexpected request");
        bool native = Calls == 4 || Calls == 5;
        if (body.Contains("parallel_tool_calls") != native || body.Contains("remember-this") != native ||
            body.Contains("unrelated-private") || (native && !body.Contains("finish_task")))
            throw new System.Exception("Tool schema or note selection failed");
        string answer = native ? (Calls == 4 ? NativeWait : NativeDone) : (Calls == 2 ? Wait : Done);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer) };
    }
}
"@
$probe = [LocalProbe]::new()
function New-ModelReply($plan) {
    @{choices=@(@{message=@{content=($plan | ConvertTo-Json -Compress)}})} | ConvertTo-Json -Depth 6 -Compress
}
$probe.Wait = New-ModelReply @{done=$false; tool='wait'; arguments=@{ms=100}}
$probe.Done = New-ModelReply @{done=$true; reply='fixture-ok'}
function New-ToolReply($name,$parameters) {
    $call = @{type='function';id='test';function=@{name=$name;arguments=($parameters | ConvertTo-Json -Compress)}}
    @{usage=@{total_tokens=123};choices=@(@{finish_reason='tool_calls';message=@{tool_calls=@($call)}})} | ConvertTo-Json -Depth 10 -Compress
}
$probe.NativeWait = New-ToolReply 'wait' @{ms=100}
$probe.NativeDone = New-ToolReply 'finish_task' @{reply='fixture-ok'}
$client = [Net.Http.HttpClient]::new($probe)
$model = $assembly.GetType('PersonaModel').GetConstructor(@([Net.Http.HttpClient])).Invoke(@($client))
$type.GetField('personaModel', $flags).SetValue($pet, $model)
$pet.Show()
(Read-PetField 'timer').Stop()
$settings = (Read-PetField 'identities').Data
$settings.Endpoint = 'https://localhost:9999/v1/chat/completions'
$settings.Model = 'fixture'
[void]$type.GetMethod('OpenPersonality', $flags).Invoke($pet, @())
$tabs = Read-PetField 'personalityTabs'
$tabs.SelectedIndex = 1
$chat = $tabs.Items[1].Content.Children[1].Content
$entry = $chat.Children | Where-Object { [Windows.Automation.AutomationProperties]::GetName($_) -eq '输入消息或指令' }
$button = $chat.Children.Children | Where-Object { $_.Content -eq '自主执行任务' }
$option = Read-PetField 'pythonPlannerOption'
Assert-Case (!$option.IsChecked) 'Python must be off initially'
$memory = (Read-PetField 'identities').MemoryFor($settings.Active)
$memoryPanel = ($chat.Children | Where-Object { $_.Header -eq '本地记忆与专注偏好' }).Content
$editor = Read-PetField 'noteEditor'
$editor.Text = 'fixture draft'
$add = $memoryPanel.Children.Children | Where-Object { $_.Content -eq '添加记忆' }
$add.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
(Read-PetField 'memoryHistory').SelectedIndex = 0
Assert-Case ($editor.Text -eq 'fixture draft') 'Memory selection failed'
$editor.Text = 'fixture remember-this'
$save = $memoryPanel.Children.Children | Where-Object { $_.Content -eq '保存修改' }
$save.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
Assert-Case ($memory.Notes[0] -eq 'fixture remember-this') 'Memory edit failed'
$memory.AddNote('unrelated-private')
foreach ($expected in 1,3,5,6) {
    $probe.Python = $expected -in 3,5
    (Read-PetField 'nativeToolsOption').IsChecked = $expected -eq 5
    (Read-PetField 'pythonMemoryOption').IsChecked = $expected -eq 5
    $option.IsChecked = $probe.Python
    $option.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
    Assert-Case ((Read-PetField 'nativeToolsOption').IsEnabled -eq $probe.Python) 'Native toggle state'
    $entry.Text = 'fixture 等待 100 毫秒'
    $button.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    while ((Read-PetField 'socialRequest') -and [DateTime]::UtcNow -lt $deadline) {
        [void]$app.Dispatcher.Invoke([Windows.Threading.DispatcherPriority]::Background, [Action]{})
        Start-Sleep -Milliseconds 15
    }
    $result = (Read-PetField 'taskQueryResult').Text
    Assert-Case (!(Read-PetField 'socialRequest') -and $probe.Calls -eq $expected -and $result.Contains('fixture-ok') -and
        $result.Contains('[Python]') -eq $probe.Python) "Receipt mismatch at $expected, calls=$($probe.Calls), status=$((Read-PetField 'personalityStatus').Text)"
}
Assert-Case (Test-Path (Join-Path $DataDirectory 'agent-tasks.sqlite3')) 'Missing isolated task journal'
$runs = [IO.File]::ReadAllLines((Join-Path $DataDirectory 'agent-runs.jsonl'))
$nativeRun = $runs[2] | ConvertFrom-Json
Assert-Case ($nativeRun.steps[0].tokens -eq 123 -and $nativeRun.steps[0].elapsedMs -gt 0) 'Usage or timing missing'
$plannerType = $assembly.GetType('PythonPlanner', $true)
$static = [Reflection.BindingFlags]'Static,NonPublic'
Assert-Case ($plannerType.GetField('Starts',$static).GetValue($null) -eq 1) 'Expected a single Python process'
$plannerType.GetMethod('Shutdown',$static).Invoke($null,@())
$app.Shutdown()
Write-Output 'PASS: isolated WPF C# -> Python JSON -> Python native tools with opt-in retrieval -> C#, mock HTTP without image or credential'
