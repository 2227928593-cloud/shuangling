param([Parameter(Mandatory)][int]$PetId, [ValidateRange(10,2400)][int]$Seconds = 2400)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$pet = Get-Process -Id $PetId
if ($pet.ProcessName -ne '大肥龙桌宠') { throw 'Expected candidate pet' }
$owner = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty,$PetId)
$messages = @{
    bound = '已绑定本地 Codex 轮次，结束时会提醒你。'
    running = '正在监测选中的 Codex 轮次。'
    paused = '监测已暂停'
    completed = 'Codex 本轮已结束，请核对结果。'
    failed = 'Codex 本轮失败，请查看。'
    interrupted = 'Codex 本轮已中断。'
    unavailable = '无法确认原轮次，已停止监测。'
    stopped = '已停止监测。'
    disconnected = '本地监测中断，请重新绑定。'
}
$exact = @{}
foreach ($key in $messages.Keys) {
    $exact[$key] = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$messages[$key])
}
$previous = ''
$timer = [Diagnostics.Stopwatch]::StartNew()
$next = 0
while (!$pet.HasExited -and $timer.Elapsed.TotalSeconds -lt $Seconds) {
    $state = 'none'
    try {
        $windows = [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$owner)
        foreach ($window in $windows) {
            if ($window.Current.IsOffscreen) { continue }
            foreach ($key in $exact.Keys) {
                $match = $window.FindFirst([Windows.Automation.TreeScope]::Descendants,$exact[$key])
                if ($match -and !$match.Current.IsOffscreen) { $state = $key; break }
            }
            if ($state -ne 'none') { break }
        }
    } catch [Windows.Automation.ElementNotAvailableException] { $state = 'unreadable' }
    $now = [DateTimeOffset]::Now.ToUnixTimeMilliseconds()
    if ($state -ne $previous -or $timer.Elapsed.TotalSeconds -ge $next) {
        Write-Output "$now $state"
        $next = $timer.Elapsed.TotalSeconds + 30
    }
    $previous = $state
    Start-Sleep -Milliseconds 400
}
