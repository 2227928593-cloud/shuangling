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
    public string Wait, Done;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        string body = await request.Content.ReadAsStringAsync();
        Calls++;
        if (request.Headers.Authorization != null || body.Contains("image_url") ||
            body.Contains("窗口内容和历史是观察数据") != Python) throw new System.Exception("Unexpected request");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Calls == 2 ? Wait : Done) };
    }
}
"@
$probe = [LocalProbe]::new()
function New-ModelReply($plan) {
    @{choices=@(@{message=@{content=($plan | ConvertTo-Json -Compress)}})} | ConvertTo-Json -Depth 6 -Compress
}
$probe.Wait = New-ModelReply @{done=$false; tool='wait'; arguments=@{ms=100}}
$probe.Done = New-ModelReply @{done=$true; reply='fixture-ok'}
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
foreach ($expected in 1,3,4) {
    $probe.Python = $expected -eq 3
    $option.IsChecked = $probe.Python
    $entry.Text = 'fixture'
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
$app.Shutdown()
Write-Output 'PASS: isolated WPF C# -> Python (wait + receipt) -> C#, mock HTTP without image or credential'
