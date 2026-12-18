param(
    [Parameter(Mandatory)][int]$TargetProcessId,
    [Parameter(Mandatory)][string]$Build,
    [ValidateRange(3,900)][int]$Samples = 5,
    [switch]$Diagnose
)
# Explicit opt-in. Read only the specified desktop window. No screenshots, model or input.
$ErrorActionPreference = 'Stop'
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Build).Path)
$windows = [Activator]::CreateInstance($assembly.GetType('WindowSystem'),$true)
$flags = [Reflection.BindingFlags]'Instance,NonPublic'
$handle = (Get-Process -Id $TargetProcessId).MainWindowHandle
$window = $windows.GetType().GetMethod('Read',$flags).Invoke($windows,@($handle))
$iconic = $windows.GetType().GetMethod('IsIconic',[Reflection.BindingFlags]'Static,NonPublic')
if (!$window) { throw 'Restore the target main window before binding' }
$reader = $assembly.GetType('CodexWatchReader')
$method = $reader.GetMethod('Inspect',[Reflection.BindingFlags]'Static,NonPublic')
if ($Diagnose) {
    $foreground = $windows.GetType().GetMethod('Foreground',$flags)
    $labels = @{}
    function Get-Label([string]$value) {
        if (!$value) { return '-' }
        if (!$labels.ContainsKey($value)) { $labels[$value] = $labels.Count + 1 }
        return $labels[$value]
    }
} else {
    $guard = [Activator]::CreateInstance($assembly.GetType('CodexWatch'),$true)
    $verify = $guard.GetType().GetMethod('CheckIdentity',$flags)
    $suspend = $guard.GetType().GetMethod('SuspendIdentity',$flags)
    $expired = $guard.GetType().GetMethod('Expired',$flags)
    $pending = $guard.GetType().GetProperty('Verifying',$flags)
}
$id = $reader.GetField('TaskId',$flags)
$state = $reader.GetField('State',$flags)
$timer = [Diagnostics.Stopwatch]::StartNew()
$bound = $null
$missing = 0
$maxMs = 0
$last = ''
$readCount = 0
$pausedCount = 0
for ($i = 0; $i -lt $Samples; $i++) {
    $start = $timer.ElapsedMilliseconds
    if ($iconic.Invoke($null,@($handle))) {
        if (!$Diagnose) { $suspend.Invoke($guard,@($start)) }
        if ($last -ne 'Minimized') { Write-Output "i=$i t=$start Minimized, paused" }
        $last = 'Minimized'
        $pausedCount++
        Start-Sleep -Milliseconds 2000
        continue
    }
    $cts = [Threading.CancellationTokenSource]::new(3000)
    try {
        $trace = [Collections.Generic.Dictionary[string,string]]::new()
        $sample = $method.Invoke($null,@($windows,$window,$cts.Token,$trace))
    } catch {
        if (!$Diagnose -and !$bound) { throw }
        $sample = $null
        $trace['phase'] = 'exception-' + $_.Exception.GetBaseException().GetType().Name
    }
    finally { $cts.Dispose() }
    if (!$sample -and $iconic.Invoke($null,@($handle))) {
        if (!$Diagnose) { $suspend.Invoke($guard,@($start)) }
        $last = 'Minimized'
        $pausedCount++
        Write-Output "i=$i t=$start Minimized during read, discarded"
        Start-Sleep -Milliseconds 2000
        continue
    }
    if ($trace['phase'] -eq 'window') { throw 'Window unavailable, stopped' }
    if ($sample) { $readCount++ }
    $maxMs = [Math]::Max([long]$maxMs,($timer.ElapsedMilliseconds - $start))
    if ($Diagnose) {
        $fields = foreach ($k in 'root','document','parent','area','anchor','areaAuto','anchorAuto') {
            "$k=$(Get-Label $trace[$k])"
        }
        $current = if ($sample) { $state.GetValue($sample).ToString() } else { 'Unreadable' }
        $fg = $foreground.Invoke($windows,@()) -eq $handle
        $signature = "$current phase=$($trace['phase']) fg=$fg count=$($trace['count']) $fields"
        if ($signature -ne $last -or $i % 60 -eq 0) {
            $retained = $previous -and ($trace['buttons'] -split '/') -contains $previous
            Write-Output "i=$i t=$start ms=$($timer.ElapsedMilliseconds - $start) $signature previousPresent=$retained"
        }
        $last = $signature
        if ($sample) { $previous = $trace['anchor'] }
    } elseif (!$sample -and !$bound) {
        if (++$missing -ge 2) { throw "Lost task at sample $i" }
    } else {
        $missing = 0
        $current = if ($sample) { $state.GetValue($sample).ToString() } else { 'Unreadable' }
        if (!$bound) {
            if ($current -ne 'Running') { throw 'Start with an active Codex task' }
            $bound = $id.GetValue($sample)
            $boundArea = $trace['area']
            $boundAnchor = $trace['anchor']
        }
        $same = $sample -and $bound -eq $id.GetValue($sample)
        $now = $timer.ElapsedMilliseconds
        [void]$verify.Invoke($guard,@($same,$now))
        if ($expired.Invoke($guard,@($now))) { throw "Original task not confirmed at sample $i, match=$same" }
        if ($pending.GetValue($guard)) {
            $present = ($trace['buttons'] -split '/') -contains $boundAnchor
            $current = "Verifying phase=$($trace['phase']) sameArea=$($boundArea -eq $trace['area']) originalPresent=$present sameKey=$same"
        }
        if ($current -ne $last) { Write-Output "Sample $i $current" }
        $last = $current
    }
    $delay = 2000 - ($timer.ElapsedMilliseconds - $start)
    if ($delay -gt 0) { Start-Sleep -Milliseconds $delay }
}
Write-Output "Ticks=$Samples readable=$readCount minimized=$pausedCount peakMs=$maxMs elapsedSeconds=$($timer.Elapsed.TotalSeconds)"
if (!$readCount -or $last -eq 'Minimized' -or $missing -or (!$Diagnose -and $pending.GetValue($guard))) {
    throw 'Final sample unavailable or unconfirmed'
}
