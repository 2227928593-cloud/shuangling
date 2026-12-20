param(
    [string]$Exe = "$PSScriptRoot\..\artifacts\大肥龙桌宠.exe",
    [ValidateSet('completed','failed','interrupted')][string]$DuringQuiet,
    [guid]$FixtureId = [guid]::NewGuid()
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$fixture = Join-Path $root "artifacts\turn-test-$FixtureId"
[void][IO.Directory]::CreateDirectory("$fixture\dist")
[void][IO.Directory]::CreateDirectory("$fixture\tools")
Copy-Item -LiteralPath $Exe -Destination "$fixture\dist\大肥龙桌宠.exe"
& "$root\.venv\Scripts\python.exe" -m venv --without-pip "$fixture\.venv"
if ($LASTEXITCODE) { throw 'Cannot create isolated Python' }
# This worker uses only the temporary SQLite pair from the unit tests.
@'
import sys
import tempfile
from pathlib import Path
tempfile.tempdir = str(Path(__file__).resolve().parents[1])
sys.path.insert(0, str(Path(__file__).resolve().parents[3] / 'tests'))
from test_codex_turn_probe import TurnTests, watch

case = TurnTests()
case.setUp()
original = watch.Probe.bind
def bind(self, folder, target):
    token = original(self, folder, target)
    if (folder.parent / "quiet-test").exists():
        (folder.parent / "selected").write_text(target.turn)
        return token
    with case.db:
        case.db.execute("UPDATE thread_turns SET status=CASE WHEN turn_id=? THEN 'completed' ELSE 'failed' END, completed_at=50", (target.turn,))
    return token
watch.Probe.bind = bind
watch.desktop(case.folder)
'@ | Set-Content "$fixture\tools\codex_turn_probe.py" -Encoding ascii

if ($DuringQuiet) {
    Set-Content "$fixture\quiet-test" $DuringQuiet
    @'
import sqlite3, sys
from pathlib import Path
root = Path(__file__).parent
with sqlite3.connect(next(root.glob("*/thread_history_1.sqlite"))) as db:
    selected = (root / "selected").read_text()
    assert db.execute("UPDATE thread_turns SET status=?,completed_at=50 WHERE turn_id=? AND status='inProgress'",
                      (sys.argv[1], selected)).rowcount == 1
'@ | Set-Content "$fixture\finish.py" -Encoding ascii
}
Add-Type -AssemblyName PresentationFramework,System.Windows.Forms
$type = [Reflection.Assembly]::LoadFrom("$fixture\dist\大肥龙桌宠.exe").GetType('ShuanglingDesktop',$true)
$flags = [Reflection.BindingFlags]'Instance,NonPublic'
$app = New-Object Windows.Application
$app.ShutdownMode = 'OnExplicitShutdown'
$pet = [Activator]::CreateInstance($type,$true)
function Field($name) { $type.GetField($name,$flags).GetValue($pet) }
function Invoke-Pet($name,[object[]]$values) { $type.GetMethod($name,$flags).Invoke($pet,$values) }
(Field 'timer').Stop()
$pet.ShowActivated = $false
$pet.Show()
$frame = New-Object Windows.Threading.DispatcherFrame
$progress = New-Object Windows.Threading.DispatcherTimer
$progress.Interval = [TimeSpan]::FromMilliseconds(50)
$script:stage = 0
$script:failure = $null
$limit = [DateTime]::UtcNow.AddSeconds(15)
$progress.Add_Tick({
    try {
        if ([DateTime]::UtcNow -gt $limit) { throw "Timeout at $script:stage $(Field 'watchMessage')" }
        switch ($script:stage) {
            0 {
                $script:stage = 1
                Invoke-Pet StartTurnWatch @('D:\project')
            }
            1 {
                $picker = $app.Windows | Where-Object Title -eq '选择正在执行的 Codex 轮次'
                if (!$picker) { return }
                $list = $picker.Content.Children[1]
                $button = $picker.Content.Children[2]
                if ($list.Items.Count -ne 2 -or $list.SelectedIndex -ne -1 -or $button.IsEnabled) { throw 'Unsafe initial selection' }
                $list.SelectedIndex = 1
                $script:stage = 2
                $button.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
            }
            2 {
                if (!(Field 'turnBound')) { return }
                Invoke-Pet StartWatch @()
                if (Field 'watch') { throw 'Concurrent UIA watch' }
                Invoke-Pet WatchTick @([long]100000)
                $script:stage = 3
            }
            3 {
                if (Field 'turnReading') { return }
                if (!(Field 'turnBound')) { throw 'First terminal sample was accepted' }
                $pauseMethod = if ($DuringQuiet) { 'SetQuiet' } else { 'SetEmergencyStop' }
                Invoke-Pet $pauseMethod @($true)
                Invoke-Pet WatchTick @([long]102000)
                if (!(Field 'watchPaused')) { throw 'Missing pause' }
                if ($DuringQuiet) {
                    & "$fixture\.venv\Scripts\python.exe" -I -B "$fixture\finish.py" $DuringQuiet
                    if ($LASTEXITCODE) { throw 'Failed to finish synthetic turn' }
                    Invoke-Pet WatchTick @([long]106000)
                    if ((Field 'turnReading') -or !(Field 'watchPaused') -or !(Field 'turnBound')) { throw 'Watch active or lost during quiet mode' }
                }
                Invoke-Pet $pauseMethod @($false)
                Invoke-Pet WatchTick @([long]110000)
                $script:stage = 4
            }
            4 {
                if (Field 'turnReading') { return }
                if (!(Field 'turnBound')) { throw 'Stale terminal after resume' }
                Invoke-Pet WatchTick @([long]112000)
                $script:stage = 5
            }
            5 {
                if (Field 'turnReading') { return }
                $expected = switch ($DuringQuiet) {
                    'failed' { 'Codex 本轮失败，请查看。' }
                    'interrupted' { 'Codex 本轮已中断。' }
                    default { 'Codex 本轮已结束，请核对结果。' }
                }
                if ((Field 'turnWorker') -or (Field 'watchMessage') -ne $expected -or
                    !(Field 'speechWindow').IsVisible -or (Field 'speechText').Text -ne $expected) { throw "Unexpected terminal message or bubble: $(Field 'watchMessage')" }
                $frame.Continue = $false
            }
        }
    } catch {
        $script:failure = $_
        $progress.Stop()
        @($app.Windows) | Where-Object Title -eq '选择正在执行的 Codex 轮次' | ForEach-Object { $_.Close() }
        $frame.Continue = $false
    }
})
$progress.Start()
try { [Windows.Threading.Dispatcher]::PushFrame($frame) }
finally {
    $progress.Stop()
    Invoke-Pet EndWatch @('未监测',$false,$false)
    $app.Shutdown()
}
if ($script:failure) { throw $script:failure }
Write-Output 'PASS WPF explicit choice, Python worker, SQLite, pause, recheck, terminal and teardown'
