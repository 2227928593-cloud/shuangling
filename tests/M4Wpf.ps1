# Synthetic data only. Run through test-read-tools-wpf.ps1 -M4.
$command = '查看专注状态，如果空闲就列出今天未完成的学习任务'
$marker = 'M4-private-开始专注'
$env:SHUANGLING_API_KEY = 'synthetic'
Add-Type -ReferencedAssemblies System.Net.Http -TypeDefinition @'
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
public sealed class M4Probe : HttpMessageHandler
{
    public int Calls;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Interlocked.Increment(ref Calls);
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden));
    }
}
'@
$probe = [M4Probe]::new()
$model = $assembly.GetType('PersonaModel').GetConstructor(@([Net.Http.HttpClient])).Invoke(@([Net.Http.HttpClient]::new($probe)))
$type.GetField('personaModel', $flags).SetValue($pet, $model)
$settings = (Read-PetField 'identities').Data
$tools = Read-PetField 'agentTools'
$audit = $tools.GetType().GetField('audit', $flags).GetValue($tools)
function Check-Audit($expected) {
    $audit.GetType().GetMethod('DrainAsync',$flags).Invoke($audit,@()).GetAwaiter().GetResult() | Out-Null
    $events = @(Read-Audit)
    $actual = @($events | ForEach-Object {
        if ($_.decision -eq 'denied') { 'D' }
        elseif ($_.decision -ne 'approved_local_intent' -or $_.result -ne 'success') { 'X' }
        elseif ($_.tool -eq 'get_focus_status') { 'F' }
        elseif ($_.tool -eq 'get_today_tasks') { 'T' }
        else { 'X' }
    }) -join ''
    Assert-Case ($actual -ceq $expected) "expected $expected got $actual"
    Assert-Case (@($events.requestId | Sort-Object -Unique).Count -eq $events.Count) 'duplicate request'
    Assert-Case ($probe.Calls -eq 0) 'model contacted'
}
function Wait-Step {
    $end = [DateTime]::UtcNow.AddSeconds(4)
    do {
        Start-Sleep -Milliseconds 10
        $app.Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::ApplicationIdle)
        Assert-Case ([DateTime]::UtcNow -lt $end) 'second step missing'
    } until ((Read-Result) -like '*第 2 步*')
}
if ($M4Restart) {
    Start-Sleep -Milliseconds 1100
    $app.Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::ApplicationIdle)
    Assert-Case (!(Read-PetField 'socialRequest') -and !(Read-Result)) 'restored stale run'
    Check-Audit 'FTFTFTFTFFDFDDFFFTFFFFTFT'
    Write-Output 'PASS M4 fresh process, no resume'
    return
}
$data = Read-PetField 'companion'
$data.Day = [DateTime]::Today.ToString('yyyy-MM-dd')
$data.Tasks = [Activator]::CreateInstance($data.GetType().GetProperty('Tasks').PropertyType)
foreach ($done in $false,$true) {
    $row = [Activator]::CreateInstance($assembly.GetType('DayTask'))
    $row.Text = if ($done) { 'M4-hidden' } else { $marker }
    $row.Done = $done
    $data.Tasks.Add($row)
}
function Wait-Query {
    $end = [DateTime]::UtcNow.AddSeconds(4)
    do {
        Start-Sleep -Milliseconds 10
        $app.Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::ApplicationIdle)
        Assert-Case ([DateTime]::UtcNow -lt $end) 'query timed out'
    } while (Read-PetField 'socialRequest')
}
Send-Question $command
Wait-Query
Assert-Case ((Read-Result) -like "*空闲*$marker*" -and (Read-Result) -notlike '*M4-hidden*') 'A01 missing local two-step result'

Check-Audit 'FT'
$settings.Endpoint = 'https://localhost:9999/v1/chat/completions'
$settings.Model = 'fixture'
$data.Tasks[0].Done = $true
Send-Question " $command。 "
Send-Question $command
Wait-Query
Assert-Case ((Read-Result) -like '*已全部完成*') 'all done'
Check-Audit 'FTFT'
$settings.AutoControl = $true
$data.Tasks[0].Done = $false
$data.Day = [DateTime]::Today.AddDays(-1).ToString('yyyy-MM-dd')
Send-Question $command
Wait-Query
Assert-Case ((Read-Result) -like '*没有学习任务数据*' -and !(Read-Result).Contains($marker)) 'stale data'
$data.Day = [DateTime]::Today.ToString('yyyy-MM-dd')
$data.Tasks.Clear()
Send-Question $command
Wait-Query
Assert-Case ((Read-Result) -like '*没有学习任务数据*') 'empty'
Check-Audit 'FTFTFTFT'
$type.GetField('pausedSeconds',$flags).SetValue($pet, 37)
Send-Question $command
Wait-Query
Assert-Case ((Read-Result) -like '*专注已暂停*37*未查询*') 'busy'
$type.GetField('pausedSeconds',$flags).SetValue($pet, 0)
Send-Question $command
Wait-Step
$stop = Read-PetField 'stopAgentButton'
Assert-Case ($stop.IsEnabled) 'stop disabled'
Click-Button $stop
Wait-Query
Assert-Case ((Read-Result) -like '*空闲*取消*未查询*' -and !$stop.IsEnabled) 'stop between'
Check-Audit 'FTFTFTFTFFD'
Send-Question $command
Wait-Step
[void]$tools.SetEnabled('get_today_tasks',$false)
[void]$tools.SetEnabled('get_today_tasks',$true)
Wait-Query
Assert-Case ((Read-Result) -like '*空闲*权限*未查询*') 'toggle'
Send-Question $command
Click-Button $stop
Wait-Query
Assert-Case ((Read-Result) -like '*已取消*未查询*') 'early stop'
Check-Audit 'FTFTFTFTFFDFDD'
Send-Question $command
Wait-Step
[void]$type.GetMethod('ChangePersonality',$flags).Invoke($pet,@())
Assert-Case (!(Read-Result)) 'stale persona result'
Send-Question $command
Wait-Step
(Read-PetField 'personalityWindow').Close()
Open-Chat
Send-Question $command
Wait-Query
Assert-Case ((Read-Result) -like '*空闲*没有学习任务数据*') 'new owner'
Check-Audit 'FTFTFTFTFFDFDDFFFT'
# Run the same marked list with both model and auto-control enabled.
$data.Tasks.Add($row)
$row.Done = $false
$row.Text = $marker
$expected = 'FTFTFTFTFFDFDDFFFT'
foreach ($phase in '专注中','休息中','休息已暂停') {
    $type.GetField('breakTime',$flags).SetValue($pet, ($phase -ne '专注中'))
    $type.GetField('focusUntil',$flags).SetValue($pet, [DateTime]::UtcNow.AddSeconds(-1))
    $remaining = if ($phase -eq '休息已暂停') { 17 } else { 0 }
    $type.GetField('pausedSeconds',$flags).SetValue($pet, $remaining)
    Send-Question $command
    Wait-Query
    Assert-Case ((Read-Result) -like "*$phase*剩余 $remaining 秒*未查询*" -and !(Read-Result).Contains($marker)) $phase
    $expected += 'F'
    Check-Audit $expected
}
$type.GetField('focusUntil',$flags).SetValue($pet, [DateTime]::MinValue)
$type.GetField('pausedSeconds',$flags).SetValue($pet, 0)
$type.GetField('breakTime',$flags).SetValue($pet, $false)
Assert-Case ($settings.AutoControl -and $settings.Model -eq 'fixture') 'configured model with auto control'
Send-Question $command
Wait-Query
Assert-Case ((Read-Result) -like "*空闲*$marker*") 'missing marker under auto control'
Check-Audit ($expected + 'FT')
$data.Tasks.Clear()
Write-Output 'PASS M4 all busy phases, zero seconds, marked task with mock model and auto control'
Assert-Case (!(Read-PetField 'socialHistory').Text.Contains($marker) -and (Read-PetField 'focusUntil') -eq [DateTime]::MinValue) 'history or write'
foreach ($file in Get-ChildItem $DataDirectory -File | Where-Object Extension -ne '.exe') {
    Assert-Case (![IO.File]::ReadAllText($file.FullName).Contains($marker)) 'private data persisted'
}
foreach ($memory in $settings.Memory.Values) {
    Assert-Case (!(($memory.Turns.Text + $memory.Notes -join ' ').Contains($marker))) 'marker in memory'
}
$settings.Endpoint = $settings.Model = ''
Send-Question '查看专注状态'
Wait-Query
Assert-Case ((Read-Result) -like '*空闲*' -and (Read-Result) -notlike '*学习任务*') 'focus only'
Send-Question '今天还有哪些学习任务没完成'
Wait-Query
Assert-Case ((Read-Result) -like '*没有学习任务数据*' -and (Read-Result) -notlike '*空闲*') 'tasks only'
foreach ($other in "不要$command","「$command」","$command，开始专注") {
    Send-Question $other
    Wait-Query
    Assert-Case (!(Focus-Preview) -and (Read-PetField 'focusUntil') -eq [DateTime]::MinValue) 'unexpected write'
}
Check-Audit 'FTFTFTFTFFDFDDFFFTFFFFTFT'
Write-Output 'PASS M4 Send, stop, persona, close, audit, HTTP=0, auto control, local-only result, intent boundaries'
Send-Question $command

