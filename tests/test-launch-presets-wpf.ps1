param([string]$DataDirectory, [string]$MappedExe, [switch]$OpenBrowser)

$ErrorActionPreference = 'Stop'

function Assert-Case($condition, $message) {
    if (!$condition) { throw $message }
}

if (!$DataDirectory) {
    $dist = Join-Path (Split-Path -Parent $PSScriptRoot) 'dist'
    $build = Join-Path $dist '大肥龙桌宠.exe'
    Assert-Case (Test-Path -LiteralPath $build -PathType Leaf) 'Run build.ps1 first.'
    $DataDirectory = Join-Path $dist ('launch-wpf-' + [Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($DataDirectory)
    try {
        Copy-Item -LiteralPath $build -Destination $DataDirectory
        $appDirectory = Join-Path $DataDirectory 'local plain'
        $otherDirectory = Join-Path $DataDirectory 'other'
        [void][IO.Directory]::CreateDirectory($appDirectory)
        [void][IO.Directory]::CreateDirectory($otherDirectory)
        $source = Join-Path $DataDirectory 'Probe.cs'
        @'
using System;
using System.IO;
internal static class Probe
{
    public static void Main(string[] args)
    {
        File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "launch.txt"), args.Length + Environment.NewLine);
    }
}
'@ | Set-Content -LiteralPath $source -Encoding UTF8
        $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
        $exe = Join-Path $appDirectory 'Launch Probe.exe'
        & $compiler /nologo /target:winexe "/out:$exe" $source
        Assert-Case ($LASTEXITCODE -eq 0) 'Probe compilation failed.'
        Copy-Item -LiteralPath $exe -Destination $otherDirectory
        [void](New-Item -ItemType Junction -Path (Join-Path $DataDirectory 'junction') -Target $otherDirectory)
        try {
            [void](New-Item -ItemType SymbolicLink -Path (Join-Path $DataDirectory 'linked.exe') -Target $exe)
        } catch [UnauthorizedAccessException], [ComponentModel.Win32Exception] {
            [Console]::WriteLine('UNVERIFIED: the environment did not permit creating an executable symbolic link.')
        }

        $desktopPowerShell = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
        $childArgs = @('-NoProfile', '-STA', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath, '-DataDirectory', $DataDirectory)
        if ($MappedExe) { $childArgs += @('-MappedExe', $MappedExe) }
        if ($OpenBrowser) { $childArgs += '-OpenBrowser' }
        & $desktopPowerShell @childArgs
        Assert-Case ($LASTEXITCODE -eq 0) 'Isolated WPF launch regression failed.'
    } finally {
        $root = [IO.Path]::GetFullPath($DataDirectory)
        $distRoot = [IO.Path]::GetFullPath($dist) + '\'
        Assert-Case ($root.StartsWith($distRoot, [StringComparison]::OrdinalIgnoreCase)) 'Test path escaped dist.'
        foreach ($name in @('junction', 'local plain')) {
            $link = Join-Path $root $name
            if ((Test-Path -LiteralPath $link) -and ([IO.File]::GetAttributes($link) -band [IO.FileAttributes]::ReparsePoint)) {
                [IO.Directory]::Delete($link)
            }
        }
        $fileLink = Join-Path $root 'linked.exe'
        if (Test-Path -LiteralPath $fileLink) { [IO.File]::Delete($fileLink) }
        Remove-Item -LiteralPath $root -Recurse -Force
    }
    return
}

Add-Type -AssemblyName PresentationFramework
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
public sealed class LaunchCallRecorder
{
    private readonly Action<ProcessStartInfo> launcher;
    public readonly List<ProcessStartInfo> Calls = new List<ProcessStartInfo>();
    public bool FailBrowser, OpenBrowser;
    public LaunchCallRecorder(Action<ProcessStartInfo> launcher) { this.launcher = launcher; }
    public void Invoke(ProcessStartInfo info)
    {
        Calls.Add(info);
        if (info.UseShellExecute && FailBrowser) throw new Win32Exception(1155);
        if (!info.UseShellExecute || OpenBrowser) launcher(info);
    }
}
'@

$assembly = [Reflection.Assembly]::LoadFrom((Join-Path $DataDirectory '大肥龙桌宠.exe'))
$type = $assembly.GetType('ShuanglingDesktop', $true)
$flags = [Reflection.BindingFlags]'Instance,NonPublic'
$app = New-Object Windows.Application
$app.ShutdownMode = [Windows.ShutdownMode]::OnExplicitShutdown
$pet = [Activator]::CreateInstance($type, $true)
function Read-PetField($name) { $type.GetField($name, $flags).GetValue($pet) }
function Result { (Read-PetField 'taskQueryResult').Text }
function Preview($title) { @($app.Windows | Where-Object { $_.Title -eq $title })[0] }
function Click($button) {
    $button.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
}
function Send-Question($text) {
    $entry = $chat.Children | Where-Object { [Windows.Automation.AutomationProperties]::GetName($_) -eq '输入消息或指令' }
    $entry.Text = $text
    Click ($chat.Children.Children | Where-Object { $_.Content -eq '发送' })
}
function Read-Audit($path) {
    if (![IO.File]::Exists($path)) { return }
    try { $stream = [IO.File]::Open($path, 'Open', 'Read', 'ReadWrite') }
    catch [IO.IOException] { return }
    $reader = [IO.StreamReader]::new($stream)
    try { $lines = $reader.ReadToEnd().Split("`n") }
    finally { $reader.Dispose() }
    for ($i = 0; $i -lt $lines.Count - 1; $i++) { ConvertFrom-Json -InputObject $lines[$i] }
}
function Write-Presets($first) {
    [IO.File]::WriteAllText($config, (ConvertTo-Json -Depth 4 -InputObject @{
        urls = @(@{ id = 'a'; name = '同名站点'; url = $first }, @{ id = 'b'; name = '同名站点'; url = $otherUrl })
        apps = $apps
    }))
}

$pet.Show()
(Read-PetField 'timer').Stop()
[void]$type.GetMethod('OpenPersonality', $flags).Invoke($pet, @())
$window = Read-PetField 'personalityWindow'
$tabs = $window.Content.Children[1]
$tabs.SelectedIndex = 1
$window.UpdateLayout()
$chat = $tabs.Items[1].Content.Children[1].Content

$presets = Read-PetField 'launchPresets'
$start = $presets.GetType().GetMethod('StartProcess', [Reflection.BindingFlags]'Static,NonPublic')
$actual = [Delegate]::CreateDelegate([Action[Diagnostics.ProcessStartInfo]], $start)
$probe = [LaunchCallRecorder]::new($actual)
$probe.OpenBrowser = $OpenBrowser.IsPresent
$presets.GetType().GetField('start', $flags).SetValue($presets,
    [Delegate]::CreateDelegate([Action[Diagnostics.ProcessStartInfo]], $probe, 'Invoke'))

$config = Join-Path $DataDirectory 'launch-presets.json'
$appDirectory = Join-Path $DataDirectory 'local plain'
$savedDirectory = Join-Path $DataDirectory 'original'
$otherDirectory = Join-Path $DataDirectory 'other'
$exe = Join-Path $appDirectory 'Launch Probe.exe'
$marker = Join-Path $appDirectory 'launch.txt'
$linkedExe = Join-Path $DataDirectory 'linked.exe'
$junctionExe = Join-Path $DataDirectory 'junction\Launch Probe.exe'
$apps = @(@{ id = 'regular'; name = '可启动应用'; path = $exe },
    @{ id = 'junction'; name = '父目录为 junction'; path = $junctionExe })
$hasSymlink = Test-Path -LiteralPath $linkedExe
if ($hasSymlink) { $apps += @{ id = 'link'; name = '符号链接 .exe'; path = $linkedExe } }
if ($MappedExe) {
    Assert-Case ((Test-Path -LiteralPath $MappedExe -PathType Leaf) -and
        [IO.DriveInfo]::new([IO.Path]::GetPathRoot($MappedExe)).DriveType -eq 'Network') 'MappedExe must be an existing test executable on a genuine Windows mapped network drive.'
    $apps += @{ id = 'mapped'; name = '映射盘'; path = $MappedExe }
}
$firstUrl = 'https://example.com/?name=a%20b&n=2#One'
$otherUrl = 'https://example.com/?name=other#Two'
Write-Presets $firstUrl
$initialHash = (Get-FileHash -LiteralPath $config).Hash
$script:step = 0
$script:exitCode = 1
$deadline = [DateTime]::UtcNow.AddSeconds(25)
$timer = [Windows.Threading.DispatcherTimer]::new()
$timer.Interval = [TimeSpan]::FromMilliseconds(25)
$timer.add_Tick({
    try {
        Assert-Case ([DateTime]::UtcNow -lt $deadline) "Launch scenario timed out at step $script:step."
        switch ($script:step) {
            0 {
                Send-Question '打开网页 https://outside.example/'
                Assert-Case (!(Preview '确认打开网页') -and (Result).Contains('从本地预设')) 'URL suffix entered a preview.'
                Send-Question '打开应用 C:\outside.exe'
                Assert-Case (!(Preview '确认打开应用') -and (Result).Contains('从本地预设')) 'App suffix entered a preview.'
                Send-Question '打开应用。'
                $script:step = 1
            }
            1 {
                $dialog = Preview '确认打开应用'
                if (!$dialog) { return }
                $panel = $dialog.Content
                Assert-Case ($panel.Children[0].Text -ceq '应用审批绑定路径而非二进制身份。' -and
                    $panel.Children[1].Items.Count -eq 1 -and !$panel.Children[3].Children[0].IsEnabled) 'Expect exact approval boundary and one valid, initially unselected app.'
                $notices = $panel.Children[4].Content.Text
                $blocked = [regex]::Matches($notices, '重解析点').Count
                Assert-Case ($blocked -eq $(if ($hasSymlink) { 2 } else { 1 })) 'Existing exe behind a junction or symlink was not refused at preview.'
                if ($MappedExe) { Assert-Case ($notices.Contains('本地固定卷')) 'Mapped drive was not refused.' }
                Assert-Case ((Test-Path -LiteralPath $junctionExe) -and $probe.Calls.Count -eq 0) 'Junction fixture or zero-call guard failed.'
                $panel.Children[1].SelectedIndex = 0
                Assert-Case ($panel.Children[2].Text -ceq $exe) 'Preview shows a different path.'
                [IO.Directory]::Move($appDirectory, $savedDirectory)
                [void](New-Item -ItemType Junction -Path $appDirectory -Target $otherDirectory)
                Assert-Case ((Get-FileHash -LiteralPath $config).Hash -eq $initialHash -and (Test-Path -LiteralPath $exe)) 'Changed path condition must preserve both the config and the resolved file existence.'
                Click $panel.Children[3].Children[0]
                $script:step = 2
            }
            2 {
                if (Read-PetField 'activeLocalApp') { return }
                Assert-Case ((Result).Contains('重新预览') -and $probe.Calls.Count -eq 0) 'Late junction must cause explicit rejection and zero launches.'
                [IO.Directory]::Delete($appDirectory)
                [IO.Directory]::Move($savedDirectory, $appDirectory)
                Send-Question '打开应用'
                $script:step = 3
            }
            3 {
                $dialog = Preview '确认打开应用'
                if (!$dialog) { return }
                $dialog.Content.Children[1].SelectedIndex = 0
                $confirm = $dialog.Content.Children[3].Children[0]
                Click $confirm
                Click $confirm
                $script:step = 4
            }
            4 {
                if ((Read-PetField 'activeLocalApp') -or !(Test-Path -LiteralPath $marker)) { return }
                Assert-Case ((Result) -ceq "打开预设应用 · 已执行`n系统已启动应用进程。" -and $probe.Calls.Count -eq 1 -and
                    $probe.Calls[0].FileName -ceq $exe -and !$probe.Calls[0].UseShellExecute -and
                    $probe.Calls[0].Arguments -ceq '' -and [IO.File]::ReadAllText($marker).Trim() -ceq '0') 'Real local app should run once with zero arguments.'
                Send-Question '打开网页'
                $script:step = 5
            }
            { $_ -in 5,7,9 } {
                $dialog = Preview '确认打开网页'
                if (!$dialog) { return }
                $panel = $dialog.Content
                Assert-Case ($panel.Children[0].Text -ceq '网页审批只覆盖交给默认浏览器的初始 URL。' -and
                    $panel.Children[1].Items.Count -eq 2 -and !$panel.Children[3].Children[0].IsEnabled) 'URL preview lost boundary, same-name choices or initial disallow.'
                $panel.Children[1].SelectedIndex = 0
                Assert-Case ($panel.Children[2].Text -ceq $firstUrl) 'Preview must retain the exact URL.'
                if ($script:step -eq 5) { Write-Presets 'https://example.com/?changed=1' }
                $probe.FailBrowser = $script:step -eq 7
                Click $panel.Children[3].Children[0]
                $script:step++
            }
            6 {
                if (Read-PetField 'launchPreviewOpen') { return }
                Assert-Case ((Result).Contains('重新预览') -and $probe.Calls.Count -eq 1) 'Changing config must block browser launch.'
                Write-Presets $firstUrl
                Send-Question '打开网页'
                $script:step = 7
            }
            8 {
                if (Read-PetField 'launchPreviewOpen') { return }
                Assert-Case ((Result) -ceq '无法交给默认浏览器。' -and $probe.Calls.Count -eq 2) 'Browser failure must not try an alternative.'
                Send-Question '打开网页'
                $script:step = 9
            }
            10 {
                if (Read-PetField 'launchPreviewOpen') { return }
                Assert-Case ((Result) -ceq '已交给默认浏览器。' -and $probe.Calls.Count -eq 3 -and
                    $probe.Calls[2].FileName -ceq $firstUrl -and $probe.Calls[2].Arguments -ceq '' -and $probe.Calls[2].UseShellExecute) 'Exact browser handoff must retain the originally displayed address.'
                $auditPath = Join-Path $DataDirectory 'agent-audit.log'
                $audit = @(Read-Audit $auditPath)
                if ($audit.Count -lt 5) { return }
                Assert-Case ($audit.Count -eq 5 -and @($audit | Where-Object {
                    @($_.PSObject.Properties).Count -eq 6 -and $_.decision -eq 'approved_confirmation' -and $_.result -eq 'success'
                }).Count -eq 2 -and @($audit | Where-Object { $_.decision -eq 'denied' -and $_.result -eq 'failed' }).Count -eq 2 -and
                    @($audit | Where-Object { $_.decision -eq 'approved_confirmation' -and $_.result -eq 'failed' }).Count -eq 1) 'Audit should reflect actual system calls and the six existing fields.'
                [Console]::WriteLine('PASS: real junction blocked both before preview and after preview with zero launches; real local test executable ran with zero arguments.')
                if ($hasSymlink) { [Console]::WriteLine('PASS: real .exe symbolic link excluded at preview.') }
                else { [Console]::WriteLine('UNVERIFIED: no real .exe symbolic link fixture.') }
                if ($MappedExe) { [Console]::WriteLine('PASS: Windows mapped network drive excluded at preview.') }
                else { [Console]::WriteLine('UNVERIFIED: no real mapped network drive fixture. Network drive type is covered in the personality test.') }
                if ($OpenBrowser) { [Console]::WriteLine('PASS: Windows accepted a real default-browser handoff.') }
                else { [Console]::WriteLine('PASS: default-browser handoff and failure with a recording launcher. Real browser not invoked.') }
                $script:exitCode = 0
                $timer.Stop()
                $window.Close()
                $pet.Close()
                $app.Shutdown()
            }
        }
    } catch {
        [Console]::Error.WriteLine($_.ToString())
        $timer.Stop()
        $app.Shutdown()
    }
})
$timer.Start()
[void]$app.Run()
exit $script:exitCode
