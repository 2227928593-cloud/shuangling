param([switch]$Benchmark, [switch]$PythonPlanner, [switch]$Evaluate, [switch]$Live, [switch]$MultiStep, [switch]$M3, [switch]$Desktop, [int]$Rounds = 3,
    [switch]$AllowClipboardTest, [switch]$IsolatedClipboard, [string]$ScoreReport, [ref]$DesktopReport)
if ($IsolatedClipboard -and (!$Desktop -or $AllowClipboardTest)) { throw 'Use -IsolatedClipboard with -Desktop and without -AllowClipboardTest' }
if ($AllowClipboardTest -and !$Desktop) { throw 'Use -AllowClipboardTest only with -Evaluate -Desktop' }
if ($ScoreReport -and $PSBoundParameters.Count -ne 1) { throw 'Use -ScoreReport alone' }
if ($Benchmark) {
    if ($PSBoundParameters.Count -ne 1) { throw 'Use -Benchmark alone' }
    $MultiStep = $Evaluate = $true
}
if ($M3) {
    if ($Live -or $Desktop) { throw "M3 is an offline suite" }
    $MultiStep = $Evaluate = $true
}
if ($Desktop -and (!$Evaluate -or $MultiStep -or $Rounds -lt 1 -or $Rounds -gt 3)) { throw "Use -Evaluate -Desktop -Rounds 1..3" }
if ($MultiStep -and !$Evaluate) { throw 'Use -Evaluate -MultiStep together.' }
if ($Live -and !$Evaluate) { throw 'Use -Evaluate -Live together.' }
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$outputDir = Join-Path $root 'dist'
[void][IO.Directory]::CreateDirectory($outputDir)
function Invoke-DesktopScore([string]$path) {
    & (Join-Path $root '.venv/Scripts/python.exe') (Join-Path $PSScriptRoot 'm3_score.py') $path $outputDir
}
if ($ScoreReport) {
    Invoke-DesktopScore (Resolve-Path -LiteralPath $ScoreReport).Path
    exit $LASTEXITCODE
}
$output = Join-Path $outputDir 'AgentLoopTests.exe'
$modules = @(
    'AppWindowSwitch.cs',
    'AppWindowMaximize.cs',
    'DesktopPerception.cs',
    'DesktopActions.cs',
    'DesktopExtendedActions.cs',
    'DesktopFileActions.cs',
    'DesktopMediaActions.cs',
    'DesktopProcessActions.cs',
    'DesktopWebActions.cs',
    'AgentScheduler.cs',
    'AgentWorkflows.cs',
    'AgentLoop.cs',
    'TaskVerification.cs',
    'AgentRuntime.cs',
    'PythonPlanner.cs',
    'AutonomousWatcher.cs',
    'PersonalityStore.cs',
    'PersonaMemory.cs',
    'PetEmotion.cs',
    'OutboundPolicy.cs',
    'PersonaModel.cs',
    'AgentTools.cs',
    'AgentAudit.cs',
    'ToolApproval.cs',
    'TodoStore.cs',
    'LaunchPresets.cs',
    'LocalVolume.cs',
    'LocalFileHandles.cs',
    'FileRoots.cs',
    'FileTools.cs'
) | ForEach-Object { Join-Path $root "src\$_" }
$test = Join-Path $PSScriptRoot 'AgentLoopTests.cs'
$refs = @(
    "$framework\System.Drawing.dll",
    "$framework\System.Windows.Forms.dll",
    "$framework\System.Net.Http.dll",
    "$framework\System.Web.Extensions.dll",
    "$framework\WPF\WindowsBase.dll",
    "$framework\WPF\UIAutomationClient.dll",
    "$framework\WPF\UIAutomationTypes.dll"
) | ForEach-Object { "/reference:$_" }
& "$framework\csc.exe" /nologo /target:exe /codepage:65001 "/out:$output" @refs @modules $test
if ($LASTEXITCODE -ne 0) { throw 'AgentLoop test compilation failed.' }
if ($MultiStep -or $Desktop) {
    $fixture = Join-Path $root ('multi-test-' + [Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($fixture)
    try {
        $probe = Join-Path $fixture 'MultiStep.exe'
        $suite = @((Join-Path $PSScriptRoot 'MultiStepTests.cs'), (Join-Path $PSScriptRoot 'Benchmark.cs'))
        if ($Desktop) {
            $suite = Join-Path $PSScriptRoot 'M3Desktop.cs'
            $editor = Join-Path $fixture ('Atlas' + [Guid]::NewGuid().ToString('N').Substring(0,8) + '.exe')
            & "$framework\csc.exe" /nologo /target:winexe /codepage:65001 "/out:$editor" @refs "/reference:System.Xaml.dll" "/reference:$framework\WPF\PresentationFramework.dll" "/reference:$framework\WPF\PresentationCore.dll" (Join-Path $PSScriptRoot 'M3Editor.cs')
            if ($LASTEXITCODE) { throw 'Editor compilation failed.' }
        }
        & "$framework\csc.exe" /nologo /target:exe /codepage:65001 "/out:$probe" @refs @modules $suite
        if ($LASTEXITCODE) { throw 'Multi-step test compilation failed.' }
        if ($Benchmark) {
            & $output --mock-eval
            if ($LASTEXITCODE) { throw 'Tool protocol regression' }
            & $probe --benchmark $root
            if ($LASTEXITCODE) { throw 'Benchmark runner failed' }
            & (Join-Path $root '.venv/Scripts/python.exe') -X utf8 (Join-Path $root 'evaluations/score.py')
        } elseif ($M3) {
            & (Join-Path $root '.venv/Scripts/python.exe') (Join-Path $PSScriptRoot 'test_m3_score.py') | Out-Null
            if ($LASTEXITCODE) { throw 'Desktop scoring regression' }
            & $output --mock-eval
            if ($LASTEXITCODE) { throw 'Planner protocol regression' }
            & $probe --m3 (Join-Path $PSScriptRoot 'm3-holdout.txt')
            $code = $LASTEXITCODE
            $single = (Get-Content (Join-Path $outputDir 'mock-eval.json') -Raw -Encoding UTF8 | ConvertFrom-Json).report | Select-Object -First 15 goal,ok,@{Name='category';Expression={'single'}}
            $mockItems = @(Get-Content (Join-Path $outputDir 'm3-mock.json') -Raw -Encoding UTF8 | ConvertFrom-Json)
            if ($mockItems.Count -eq 1 -and $mockItems[0] -is [System.Array]) { $mockItems = $mockItems[0] }
            $all = @($single) + @($mockItems)
            $all | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $outputDir 'm3-60.json') -Encoding UTF8
            $all | Group-Object category,ok | Select-Object Name,Count
            if ($code -or $all.Count -ne 60 -or ($all | Where-Object { !$_.ok })) { throw 'M3 evaluation failed' }
        } elseif ($Desktop) {
            $raw = Join-Path $outputDir ("m3-raw-" + [DateTime]::UtcNow.ToString("yyyyMMddTHHmmssfffffffZ") + ".json")
            $version = (Get-FileHash -LiteralPath $probe -Algorithm SHA256).Hash
            $extra = @()
            if ($IsolatedClipboard) { $extra += '--isolated-clipboard' }
            if ($AllowClipboardTest) { $extra += '--allow-clipboard' }
            & $probe $editor $Rounds $Live.IsPresent $raw $version @extra
            $runCode = $LASTEXITCODE
            if ($DesktopReport) { $DesktopReport.Value = $raw }
            Invoke-DesktopScore $raw
            if ($runCode) { exit 1 }
            exit $LASTEXITCODE
        } elseif ($Live) { & $probe --live } else { & $probe }
        if ($LASTEXITCODE) { throw 'One or more scenarios did not pass. Check the report in dist.' }
    } finally {
        Get-ChildItem -LiteralPath $fixture -File | ForEach-Object { Remove-Item -LiteralPath $_.FullName }
        Remove-Item -LiteralPath $fixture
    }
    return
}
if ($Evaluate) {
    if ($Live) { & $output --live-eval } else { & $output --mock-eval }
} elseif ($PythonPlanner) {
    $fixture = Join-Path $root ('runtime-test-' + [Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($fixture)
    try {
        Copy-Item -LiteralPath $output -Destination $fixture
        & (Join-Path $fixture 'AgentLoopTests.exe') --python
    } finally {
        Get-ChildItem -LiteralPath $fixture -File | ForEach-Object { Remove-Item -LiteralPath $_.FullName }
        Remove-Item -LiteralPath $fixture
    }
} else { & $output }
if ($LASTEXITCODE -ne 0) { throw 'AgentLoop tests failed.' }
