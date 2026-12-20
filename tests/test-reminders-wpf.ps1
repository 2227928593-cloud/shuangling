param([string]$Fixture, [string]$Case, [switch]$SkipMutexFixture)

$ErrorActionPreference = 'Stop'
if ($Fixture) {
    Add-Type -AssemblyName PresentationFramework
    $build = Join-Path $Fixture '大肥龙桌宠.exe'
    $type = [Reflection.Assembly]::LoadFrom($build).GetType('ShuanglingDesktop', $true)
    try { [void]$type.GetMethod('RunReminderWpf').Invoke($null, @($Case)) }
    catch { [Console]::Error.WriteLine($_.Exception.ToString()); exit 1 }
    exit 0
}

$root = Split-Path -Parent $PSScriptRoot
. "$PSScriptRoot\ArtifactPaths.ps1"
$id = 'reminder-wpf-' + [Guid]::NewGuid().ToString('N')
$directory = Join-Path $testRoot $id
$sourceDirectory = Join-Path $directory 'src'
$assetDirectory = Join-Path $directory 'assets'
[void][IO.Directory]::CreateDirectory($sourceDirectory)
[void][IO.Directory]::CreateDirectory($assetDirectory)
$winPS = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
$utf8 = [Text.UTF8Encoding]::new($false)

function Add-FixtureProbe($file, $pattern, $replacement, $expected) {
    $path = Join-Path $sourceDirectory $file
    $text = [IO.File]::ReadAllText($path)
    $probe = [regex]::new($pattern)
    if ($probe.Matches($text).Count -ne $expected) { throw "Unexpected instrumented fixture input: $file" }
    [IO.File]::WriteAllText($path, $probe.Replace($text, $replacement), $utf8)
}

function Wait-Checkpoint($proc, $location) {
    $ready = Join-Path $location 'crash-fixture-ready.txt'
    $errorPath = Join-Path $location 'crash-fixture-error.txt'
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($watch.Elapsed.TotalSeconds -lt 12) {
        if (Test-Path -LiteralPath $errorPath) { throw [IO.File]::ReadAllText($errorPath) }
        if (Test-Path -LiteralPath $ready) {
            $value = [IO.File]::ReadAllText($ready)
            if ($value.Length -ne 0) { return $value }
        }
        if ($proc.HasExited) { throw 'Isolated crash fixture exited before its checkpoint.' }
        Start-Sleep -Milliseconds 30
    }
    throw 'Isolated crash fixture did not reach its checkpoint.'
}

try {
    Get-ChildItem -LiteralPath (Join-Path $root 'src') -File -Filter '*.cs' |
        Copy-Item -Destination $sourceDirectory
    Copy-Item -LiteralPath "$root\src\BuildInputs.ps1" -Destination $sourceDirectory
    Copy-Item -LiteralPath "$root\src\Modules" -Destination $sourceDirectory -Recurse
    Get-ChildItem -LiteralPath (Join-Path $root 'assets') -File |
        Copy-Item -Destination $assetDirectory
    Copy-Item -LiteralPath (Join-Path $root 'build.ps1') -Destination $directory
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'ReminderWpfTests.cs') -Destination $sourceDirectory

    # Only the isolated source copies acquire counters and controlled test probes.
    Add-FixtureProbe 'PersonaModel.cs' '\{\s*return OutboundPolicy\.(ReplyAsync|PreviewAsync|GenerateAsync|ProposeToolAsync)\(' '{ Interlocked.Increment(ref ReminderWpfProbe.Model); return OutboundPolicy.$1(' 4
    Add-FixtureProbe 'AgentTools.cs' '(internal async Task<ToolResult> ExecuteAsync\(Request request, AgentToolCall call, ToolApproval\.Grant grant,\s*Action appLaunchStarted, Func<bool> allowRead = null\)\s*\{)' '$1 System.Threading.Interlocked.Increment(ref ReminderWpfProbe.Tool);' 1
    Add-FixtureProbe 'CompanionFeatures.cs' '(private void Say\([^\r\n]+\)\s*\{)' '$1 if (reminderEligible != null) { ReminderWpfProbe.Presentations++; if (ReminderWpfProbe.ThrowOnPresentation) throw new InvalidOperationException("display fixture"); }' 1
    Add-FixtureProbe 'PersonalityRuntime.cs' '(private InteractionContext SocialContext\(\)\s*\{)' '$1 if (ReminderWpfProbe.ControlActivity) return new InteractionContext { Available = true, Quiet = CompanionQuiet };' 1
    Add-FixtureProbe 'ShellRecycle.cs' '(var pet = new ShuanglingDesktop\(\);)' '$1 pet.PrepareReminderCrashTest();' 1

    & $winPS -NoProfile -ExecutionPolicy Bypass -File (Join-Path $directory 'build.ps1')
    if ($LASTEXITCODE -ne 0) { throw 'M2 WPF fixture did not compile.' }
    $instrumented = Join-Path $directory 'artifacts\大肥龙桌宠.exe'
    foreach ($test in 'basic','cancel','storage','power','policy','local') {
        $location = Join-Path $directory $test
        [void][IO.Directory]::CreateDirectory($location)
        Copy-Item -LiteralPath $instrumented -Destination $location
        & $winPS -NoProfile -STA -ExecutionPolicy Bypass -File $PSCommandPath -Fixture $location -Case $test
        if ($LASTEXITCODE -ne 0) { throw "Isolated WPF fixture failed: $test" }
        if ($test -eq 'policy') {
            $expectedCooldown = [long][IO.File]::ReadAllText((Join-Path $location 'expected-cooldown.txt'))
            $saved = Get-Content -LiteralPath (Join-Path $location 'personality.json') -Raw -Encoding UTF8 | ConvertFrom-Json
            if (!$expectedCooldown -or $saved.LastProactive -ne $expectedCooldown) { throw 'Cooldown was not persisted after normal WPF exit.' }
            Write-Output 'PASS RB-006 WPF exit preserved the cooldown triggered by the completion bubble.'
        }
    }

    if ($SkipMutexFixture) { return }
    $existing = $null
    try { $existing = [Threading.Mutex]::OpenExisting('Local\ShuanglingDesktopPet') }
    catch [Threading.WaitHandleCannotBeOpenedException] {}
    if ($existing) {
        $existing.Dispose()
        Write-Output 'UNVERIFIED RB-089: existing pet Mutex is held. The running pet was left in place.'
        return
    }

    $originalStage = $env:SHUANGLING_REMINDER_CRASH_FIXTURE
    try {
        foreach ($checkpoint in 'before-commit','after-commit','after-display') {
            $location = Join-Path $directory $checkpoint
            [void][IO.Directory]::CreateDirectory($location)
            Copy-Item -LiteralPath $instrumented -Destination $location
            $program = Join-Path $location '大肥龙桌宠.exe'
            $env:SHUANGLING_REMINDER_CRASH_FIXTURE = $checkpoint
            $first = $overlap = $restart = $null
            try {
                $first = Start-Process -FilePath $program -PassThru -WindowStyle Hidden
                if ((Wait-Checkpoint $first $location) -ne $checkpoint) { throw 'Wrong crash checkpoint.' }
                if ($checkpoint -eq 'after-commit') {
                    $overlap = Start-Process -FilePath $program -PassThru -WindowStyle Hidden
                    if (!$overlap.WaitForExit(5000) -or $overlap.ExitCode -ne 0 -or $first.HasExited) {
                        throw 'An overlapping launch did not exit quietly while the first held the Mutex.'
                    }
                }
                Stop-Process -InputObject $first
                if (!$first.WaitForExit(5000)) { throw 'The first fixture process did not exit.' }
                Remove-Item -LiteralPath (Join-Path $location 'crash-fixture-ready.txt')
                $env:SHUANGLING_REMINDER_CRASH_FIXTURE = "restart-$checkpoint"
                $restart = Start-Process -FilePath $program -PassThru -WindowStyle Hidden
                if ((Wait-Checkpoint $restart $location) -ne 'verified' -or !$restart.WaitForExit(5000) -or $restart.ExitCode -ne 0) {
                    throw "Restart at $checkpoint failed."
                }
                Write-Output "PASS RB-089 ${checkpoint}: isolated restart stayed idle, preserved correct marks and accepted a new key."
            } finally {
                foreach ($proc in @($first,$overlap,$restart)) {
                    if ($proc -and !$proc.HasExited) { Stop-Process -InputObject $proc; [void]$proc.WaitForExit(5000) }
                }
            }
        }
        Write-Output 'PASS RB-089 existing single-instance Mutex overlap exited quietly.'
    } finally { $env:SHUANGLING_REMINDER_CRASH_FIXTURE = $originalStage }
} finally {
    $resolved = (Resolve-Path -LiteralPath $directory).ProviderPath
    $expected = Join-Path (Resolve-Path -LiteralPath $testRoot).ProviderPath $id
    if ($resolved -ne $expected) { throw "Unexpected fixture cleanup target: $resolved" }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
