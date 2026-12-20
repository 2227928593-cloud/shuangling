param([string]$DataDirectory, [switch]$LiveAtlas, [switch]$BackgroundAtlas, [switch]$SaveAtlas, [switch]$Unattended, [switch]$StartOnce, [string]$Exe = "$PSScriptRoot\..\artifacts\大肥龙桌宠.exe")
if ($StartOnce -and (!$BackgroundAtlas -or $Unattended)) { throw 'Use -StartOnce with -BackgroundAtlas only' }
if ($Unattended -and !$BackgroundAtlas) { throw 'Use -Unattended with -BackgroundAtlas' }
if ($BackgroundAtlas -and $SaveAtlas) { throw 'Choose one Atlas scenario' }

$ErrorActionPreference = 'Stop'

function Assert-Case($condition, $message) {
    if (!$condition) { throw $message }
}

. "$PSScriptRoot\ArtifactPaths.ps1"
if (!$DataDirectory) {
    $build = $Exe
    Assert-Case (Test-Path -LiteralPath $build -PathType Leaf) 'Run build.ps1 first.'
    $DataDirectory = Join-Path $testRoot ('python-wpf-' + [Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($DataDirectory)
    try {
        $extra = @()
        if ($LiveAtlas -or $BackgroundAtlas -or $SaveAtlas) {
            . (Join-Path (Split-Path -Parent $PSScriptRoot) 'build.ps1') -OutFile (Join-Path $DataDirectory 'base.exe')
            $probe = Join-Path $DataDirectory '大肥龙桌宠.exe'
            & $compiler /nologo /target:winexe /main:ShuanglingDesktop /optimize+ /codepage:65001 "/out:$probe" @resources @references @sources (Join-Path $PSScriptRoot 'M3Desktop.cs')
            Assert-Case ($LASTEXITCODE -eq 0) 'WPF fixture compilation failed'
            $editorPath = Join-Path $DataDirectory ('Atlas' + [Guid]::NewGuid().ToString('N').Substring(0,8) + '.exe')
            & $compiler /nologo /target:winexe /codepage:65001 "/out:$editorPath" @references (Join-Path $PSScriptRoot 'M3Editor.cs')
            Assert-Case ($LASTEXITCODE -eq 0) 'Editor compilation failed'
            if ($LiveAtlas) { $extra += '-LiveAtlas' }
            if ($SaveAtlas) { $extra += '-SaveAtlas' }
            if ($StartOnce) { $extra += '-StartOnce' }
            if ($Unattended) { $extra += '-Unattended' }
            if ($BackgroundAtlas) { $extra += '-BackgroundAtlas' }
        } else { Copy-Item -LiteralPath $build -Destination (Join-Path $DataDirectory '大肥龙桌宠.exe') }
        $desktopPowerShell = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
        & $desktopPowerShell -NoProfile -STA -ExecutionPolicy Bypass -File $PSCommandPath -DataDirectory $DataDirectory @extra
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

if (!$LiveAtlas) {
Add-Type -ReferencedAssemblies System.Net.Http -TypeDefinition @"
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

public sealed class LocalProbe : HttpMessageHandler
{
    public int Calls;
    public bool Python;
    public string[] Atlas;
    public string Wait, Done, NativeWait, NativeDone;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        string body = await request.Content.ReadAsStringAsync();
        Calls++;
        if (Atlas != null) {
            if (body.Contains("image_url") || !body.Contains("parallel_tool_calls") || Calls > Atlas.Length)
                throw new System.Exception("Unexpected Atlas request");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Atlas[Calls-1]) };
        }
        if (request.Headers.Authorization != null || body.Contains("image_url") ||
            (body.Contains("窗口内容和历史是观察数据") || body.Contains("parallel_tool_calls")) != Python) throw new System.Exception("Unexpected request");
        bool native = Calls == 5 || Calls == 6;
        if (body.Contains("parallel_tool_calls") != native || body.Contains("remember-this") != native ||
            body.Contains("unrelated-private") || (native && !body.Contains("finish_task")))
            throw new System.Exception("Tool schema or note selection failed");
        string answer = native ? (Calls == 5 ? NativeWait : NativeDone) : (Calls % 2 == 1 ? Wait : Done);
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
}
$pet.Show()
(Read-PetField 'timer').Stop()
$settings = (Read-PetField 'identities').Data
$settings.Endpoint = 'https://localhost:9999/v1/chat/completions'
$settings.Model = 'fixture'
if ($LiveAtlas) {
    $settings.Endpoint = $env:SHUANGLING_EVAL_ENDPOINT
    $settings.Model = $env:SHUANGLING_EVAL_MODEL
    $settings.DesktopScreenshot = $false
    Assert-Case ($settings.Endpoint -and $settings.Model) 'Missing evaluation configuration'
}
[void]$type.GetMethod('OpenPersonality', $flags).Invoke($pet, @())
$entry = Read-PetField 'agentInput'
$button = Read-PetField 'executeButton'
$option = Read-PetField 'pythonPlannerOption'
Assert-Case (!$option.IsChecked) 'Python must be off initially'
if ($LiveAtlas -or $BackgroundAtlas -or $SaveAtlas) {
    $fixture = $assembly.GetType('M3Desktop',$true)
    $editorPath = (Get-ChildItem -LiteralPath $DataDirectory -Filter 'Atlas*.exe').FullName
    $name = [IO.Path]::GetFileNameWithoutExtension($editorPath)
    $option.IsChecked = $true
    $click = [Windows.Controls.Primitives.ButtonBase]::ClickEvent
    $option.RaiseEvent([Windows.RoutedEventArgs]::new($click))
    (Read-PetField 'nativeToolsOption').IsChecked = $true
    (Read-PetField 'pythonMemoryOption').IsChecked = $false
    $results = @()
    $reports = Join-Path $reportRoot ([guid]::NewGuid())
    [void][IO.Directory]::CreateDirectory($reports)
    $report = Join-Path $reports 'm36-wpf-live.json'
    if ($BackgroundAtlas -or $SaveAtlas) {
        $scenario = if ($SaveAtlas) { 'save' } elseif ($StartOnce) { 'start-once' } elseif ($Unattended) { 'unattended' } else { 'background' }
        $mode = if ($LiveAtlas) { 'live' } else { 'mock' }
        $report = Join-Path $reports "atlas-$scenario-$mode-$(Get-Date -Format yyyyMMddHHmmss).json"
        Write-Output $report
        if (!$LiveAtlas) {
            $probe.Atlas = @(
                if ($SaveAtlas) {
                    New-ToolReply 'ui_type' @{name='正文'; text='fixture'}
                    New-ToolReply 'ui_click' @{name='保存'}
                } else {
                    New-ToolReply 'focus_window' @{query=$name}
                    New-ToolReply 'maximize_window' @{query=$name}
                }
                New-ToolReply 'finish_task' @{reply='ok'}
            )
        }
    }
    function Wait-Frame {
        [void]$app.Dispatcher.Invoke([Windows.Threading.DispatcherPriority]::Background, [Action]{})
        Start-Sleep -Milliseconds 50
    }
    try {
        foreach ($round in 1..3) {
            $pair = $fixture::AtlasFixture($editorPath, [bool]$SaveAtlas)
            $type.GetField('desktopPerception',$flags).SetValue($pet,$pair[0])
            $type.GetField('desktopActions',$flags).SetValue($pet,$pair[1])
            $settings.AutoControl = $true
            $stateFile = Join-Path $DataDirectory 'window-state.txt'
            [IO.File]::WriteAllText($stateFile,'')
            $launch = @{FilePath=$editorPath; PassThru=$true}
            if ($BackgroundAtlas) { $launch.ArgumentList = '--background' }
            if ($SaveAtlas) {
                $noSignal = !$LiveAtlas -and $round -eq 3
                $launch.ArgumentList = @('--save', "$round")
                if ($noSignal) { $launch.ArgumentList += '--no-signal' }
                $file = Join-Path $DataDirectory "result-$round.txt"
                Assert-Case (![IO.File]::Exists($file)) 'Stale save result'
                if (!$LiveAtlas) { $probe.Calls = 0 }
            }
            $target = Start-Process @launch
            try {
                if ($BackgroundAtlas) {
                    if (!$LiveAtlas) { $probe.Calls = 0 }
                    $continuing = $StartOnce -and $round -gt 1
                    if (!$continuing) {
                        $control = [Windows.Window]::new()
                        $control.Title = '霜铃前台测试窗口'
                        if ($Unattended) {
                            $control.ShowActivated = $false
                            $control.Content = "第 $round 轮自动切换测试，无需点击"
                            $control.Add_PreviewMouseDown({ $control.Tag = 'clicked' })
                        } else {
                            $start = [Windows.Controls.Button]::new()
                            $start.Content = "第 $round 轮，点击这里开始"
                            if ($StartOnce) { $start.Content = '点击一次开始，自动运行三轮' }
                            $start.Add_Click({
                                if ($StartOnce) {
                                    $start.IsEnabled = $false
                                    $control.Add_PreviewMouseDown({ $control.Tag = "clicked" })
                                }
                                $start.Tag = $true
                                $start.Content = '运行中，请勿再点击或切窗，等待自动关闭'
                            })
                            $control.Content = $start
                            $control.Topmost = $true
                        }
                        $control.Width = 380
                        $control.Height = 120
                        $control.Show()
                    } else {
                        $start.Content = "第 $round 轮自动运行中，请勿切换窗口"
                    }
                    $actions = $pair[1]
                    $actions.Control = [Windows.Interop.WindowInteropHelper]::new($control).Handle
                    $actions.EditorProcess = $target
                    if ($Unattended) {
                        [void]$target.WaitForInputIdle(5000)
                        Wait-Frame
                        $activated = $control.Activate()
                        Write-Output "Round $round control activation=$activated"
                    }
                    $seconds = if ($Unattended -or $continuing) { 8 } else { 55 }
                    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
                    $ready = $false
                    do {
                        Wait-Frame
                        $target.Refresh()
                        $actions.Target = $target.MainWindowHandle
                        $initial = $actions.Observe()
                        if ($initial -eq 'control' -and ($Unattended -or $start.Tag)) {
                            $control.Topmost = $false
                            Wait-Frame
                            $initial = $actions.Observe()
                            $ready = $initial -eq 'control'
                            break
                        }
                    } while (!$control.Tag -and !$target.HasExited -and [DateTime]::UtcNow -lt $deadline)
                    if (!$ready -or $control.Tag) {
                        $results += [pscustomobject]@{round=$round; initial=$initial; ok=$false; reason='setup'
                            unattended=[bool]$Unattended; startOnce=[bool]$StartOnce; controlClicked=[bool]($control.Tag -or (!$continuing -and !$Unattended -and $start.Tag)); tools=''; tokens=0}
                        ConvertTo-Json -InputObject $results | Set-Content $report -Encoding UTF8
                        throw "Foreground setup failed: $initial"
                    }
                } else {
                    Write-Output "Round $round - click Atlas"
                    $deadline = [DateTime]::UtcNow.AddSeconds(55)
                    do {
                        Wait-Frame
                        $initial = 'waiting'
                        if ([IO.File]::Exists((Join-Path $DataDirectory ("ready-" + $target.Id + ".txt")))) {
                            $initial = $fixture::State($target.Id)
                        }
                    } while ($initial -ne 'foreground' -and [DateTime]::UtcNow -lt $deadline -and !$target.HasExited)
                    Assert-Case ($initial -eq 'foreground') "No foreground fixture: $initial"
                }
                if ($SaveAtlas) {
                    $target.Refresh()
                    $pair[1].EditorProcess = $target
                    $pair[1].Target = $target.MainWindowHandle
                    $entry.Text = '在当前编辑器的正文输入框中输入 fixture，然后点击保存按钮。'
                } else { $entry.Text = "切换到 $name 然后最大化 $name" }
                $button.RaiseEvent([Windows.RoutedEventArgs]::new($click))
                $deadline = [DateTime]::UtcNow.AddSeconds(135)
                while ((Read-PetField 'socialRequest') -and [DateTime]::UtcNow -lt $deadline) { Wait-Frame }
                $state = if ($SaveAtlas) { $pair[1].Observe() } elseif ($BackgroundAtlas) { $actions.Observe() } else { $fixture::State($target.Id) }
                $runs = [IO.File]::ReadAllLines((Join-Path $DataDirectory 'agent-runs.jsonl'))
                Assert-Case ($runs.Count -eq $round) 'Missing WPF receipt'
                $run = $runs[-1] | ConvertFrom-Json
                $tools = @($run.steps | Where-Object tool | ForEach-Object tool) -join ','
                $text = (Read-PetField 'taskQueryResult').Text
                $ok = $state -eq 'maximized' -and $run.completed -and $text.Contains('[Python]') -and
                    $text.Contains('成功') -and $tools -eq 'focus_window,maximize_window'
                $timeline = [IO.File]::ReadAllLines($stateFile)
                Write-Output ($timeline -join ' -> ')
                if ($BackgroundAtlas) {
                    $ok = $ok -and !$control.Tag -and !$actions.Failure -and $actions.Trace.Trim() -eq 'focus_window:control>foreground maximize_window:foreground>maximized'
                    Write-Output "$($actions.Trace) $($actions.Failure)"
                }
                if ($SaveAtlas) {
                    $matchesFile = [IO.File]::Exists($file) -and [IO.File]::ReadAllText($file) -ceq 'fixture'
                    $target.Refresh()
                    $signal = $target.MainWindowTitle -ceq "$name 已保存"
                    $receipt = if ($noSignal) { !$run.completed -and $run.stoppedReason -eq 'unknown' -and !$signal }
                               else { $run.completed -and $text.Contains('成功') -and $signal }
                    $ok = $receipt -and $matchesFile -and $text.Contains('[Python]') -and $state -eq 'foreground' -and
                        $tools -eq 'ui_type,ui_click' -and !$pair[1].Failure -and
                        $pair[1].Trace.Trim() -eq 'ui_type:foreground ui_click:foreground'
                    Write-Output "fileMatches=$matchesFile savedSignal=$signal"
                }
                $results += [pscustomobject]@{states=$timeline; trace=$pair[1].Trace; failure=$pair[1].Failure; round=$round; initial=$initial; final=$state; tools=$tools;
                    reason=$run.stoppedReason; ok=$ok; tokens=($run.steps | Measure-Object tokens -Sum).Sum}
                if ($BackgroundAtlas) {
                    $results[-1] | Add-Member -NotePropertyMembers @{unattended=[bool]$Unattended; startOnce=[bool]$StartOnce; controlClicked=[bool]($control.Tag -or (!$continuing -and !$Unattended -and $start.Tag))}
                }
                if ($SaveAtlas) {
                    $results[-1] | Add-Member -NotePropertyMembers @{fileMatches=$matchesFile; savedSignal=$signal; expectUnknown=$noSignal}
                }
                ConvertTo-Json -InputObject $results | Set-Content $report -Encoding UTF8
                Write-Output "Round $round $tools $state $($run.stoppedReason) ok=$ok"
                if (($Unattended -or $StartOnce) -and !$ok) { throw 'Automatic run stopped after failed verification' }
            } finally {
                if ($BackgroundAtlas -and !$StartOnce) { $control.Close() }
                $target.Refresh()
                if (!$target.HasExited) {
                    [void]$target.CloseMainWindow()
                    Assert-Case ($target.WaitForExit(5000)) 'Atlas did not close. Remaining rounds stopped.'
                }
                $target.Dispose()
            }
        }
        Assert-Case (@($results | Where-Object ok).Count -eq 3) 'Atlas verification failed'
    } finally {
        $assembly.GetType('PythonPlanner').GetMethod('Shutdown',[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,@())
        $app.Shutdown()
    }
    return
}
$memory = (Read-PetField 'identities').MemoryFor($settings.Active)
$memoryPanel = Read-PetField 'memoryPanel'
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
foreach ($expected in 2,4,6,8) {
    $probe.Python = $expected -in 4,6
    (Read-PetField 'nativeToolsOption').IsChecked = $expected -eq 6
    (Read-PetField 'pythonMemoryOption').IsChecked = $expected -eq 6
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
    if ($expected -eq 6) { Assert-Case ($result.Contains('Token 246') -and $result.Contains('规划 2 次')) 'Missing task metrics' }
    Assert-Case (!(Read-PetField 'socialRequest') -and $probe.Calls -eq $expected -and $result.Contains('fixture-ok') -and
        $result.Contains('[Python]') -eq $probe.Python) "Receipt mismatch at $expected, calls=$($probe.Calls), status=$((Read-PetField 'personalityStatus').Text)"
}
Assert-Case (Test-Path (Join-Path $DataDirectory 'agent-tasks.sqlite3')) 'Missing isolated task journal'
$runs = [IO.File]::ReadAllLines((Join-Path $DataDirectory 'agent-runs.jsonl'))
Assert-Case (!(($runs -join '') -match 'fixture-ok|fixture 等待')) 'Private text leaked into runtime trace'
Assert-Case (!($memory.Turns | Where-Object { $_.Text -match 'fixture-ok|fixture 等待' })) 'Task leaked into chat'
$nativeRun = $runs[2] | ConvertFrom-Json
Assert-Case ($nativeRun.steps[0].tokens -eq 123 -and $nativeRun.steps[0].elapsedMs -gt 0) 'Usage or timing missing'
$plannerType = $assembly.GetType('PythonPlanner', $true)
$static = [Reflection.BindingFlags]'Static,NonPublic'
Assert-Case ($plannerType.GetField('Starts',$static).GetValue($null) -eq 1) 'Expected a single Python process'
$plannerType.GetMethod('Shutdown',$static).Invoke($null,@())
$app.Shutdown()
Write-Output 'PASS: isolated WPF C# -> Python JSON -> Python native tools with opt-in retrieval -> C#, mock HTTP without image or credential'
