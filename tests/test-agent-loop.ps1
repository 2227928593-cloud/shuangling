param([switch]$Benchmark, [switch]$PythonPlanner, [switch]$Evaluate, [switch]$Live, [switch]$MultiStep, [switch]$M3, [switch]$Desktop, [int]$Rounds = 3,
    [switch]$AllowClipboardTest, [switch]$IsolatedClipboard, [string]$ScoreReport, [ref]$DesktopReport, [guid]$RunId = [guid]::NewGuid())
if ($IsolatedClipboard -and (!$Desktop -or $AllowClipboardTest)) { throw 'Use -IsolatedClipboard with -Desktop and without -AllowClipboardTest' }
if ($AllowClipboardTest -and !$Desktop) { throw 'Use -AllowClipboardTest only with -Evaluate -Desktop' }
if ($ScoreReport -and $PSBoundParameters.Count -ne 1) { throw 'Use -ScoreReport alone' }
if ($Benchmark) {
    if ($PSBoundParameters.Keys | Where-Object { $_ -notin 'Benchmark','RunId' }) { throw 'Use -Benchmark alone' }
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
. "$PSScriptRoot\ArtifactPaths.ps1"
. "$PSScriptRoot\TestBuild.ps1"
$binDir = Join-Path $testRoot $RunId
$outputDir = Join-Path $reportRoot $RunId
[void][IO.Directory]::CreateDirectory($binDir)
Write-Output "Agent reports: $outputDir"
[void][IO.Directory]::CreateDirectory($outputDir)
function Invoke-DesktopScore([string]$path) {
    & (Join-Path $root '.venv/Scripts/python.exe') (Join-Path $PSScriptRoot 'm3_score.py') $path $outputDir
}
if ($ScoreReport) {
    Invoke-DesktopScore (Resolve-Path -LiteralPath $ScoreReport).Path
    exit $LASTEXITCODE
}
$output = Join-Path $binDir 'AgentLoopTests.exe'
$modules = @(Get-TestSources Agent)
$test = Join-Path $PSScriptRoot 'AgentLoopTests.cs'
& $compiler @testOptions "/out:$output" @agentRefs @modules $test
if ($LASTEXITCODE -ne 0) { throw 'AgentLoop test compilation failed.' }
if ($MultiStep -or $Desktop) {
    $fixture = Join-Path $testRoot ('multi-test-' + [Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($fixture)
    try {
        $probe = Join-Path $fixture 'MultiStep.exe'
        $suite = @((Join-Path $PSScriptRoot 'MultiStepTests.cs'), (Join-Path $PSScriptRoot 'Benchmark.cs'))
        if ($Desktop) {
            $suite = Join-Path $PSScriptRoot 'M3Desktop.cs'
            $editor = Join-Path $fixture ('Atlas' + [Guid]::NewGuid().ToString('N').Substring(0,8) + '.exe')
            & $compiler /nologo /target:winexe /codepage:65001 "/out:$editor" @agentRefs "/reference:System.Xaml.dll" "/reference:$framework\WPF\PresentationFramework.dll" "/reference:$framework\WPF\PresentationCore.dll" (Join-Path $PSScriptRoot 'M3Editor.cs')
            if ($LASTEXITCODE) { throw 'Editor compilation failed.' }
        }
        & $compiler @testOptions "/out:$probe" @agentRefs @modules $suite
        if ($LASTEXITCODE) { throw 'Multi-step test compilation failed.' }
        if ($Benchmark -or $M3) {
            Copy-Item -LiteralPath $output -Destination $fixture
            & (Join-Path $fixture 'AgentLoopTests.exe') --mock-eval $outputDir
            if ($LASTEXITCODE) { throw 'Tool protocol regression' }
        }
        if ($Benchmark) {
            & $probe --benchmark $root $outputDir
            if ($LASTEXITCODE) { throw 'Benchmark runner failed' }
            & (Join-Path $root '.venv/Scripts/python.exe') -X utf8 (Join-Path $root 'evaluations/score.py') $outputDir
        } elseif ($M3) {
            & (Join-Path $root '.venv/Scripts/python.exe') (Join-Path $PSScriptRoot 'test_m3_score.py') | Out-Null
            if ($LASTEXITCODE) { throw 'Desktop scoring regression' }
            & $probe --m3 (Join-Path $PSScriptRoot 'm3-holdout.txt') $outputDir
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
        } elseif ($Live) { & $probe --live $outputDir } else { & $probe --mock $outputDir }
        if ($LASTEXITCODE) { throw "One or more scenarios did not pass. Check $outputDir." }
    } finally {
        Get-ChildItem -LiteralPath $fixture -File | ForEach-Object { Remove-Item -LiteralPath $_.FullName }
        Remove-Item -LiteralPath $fixture
    }
    return
}
if ($Evaluate -or $PythonPlanner) {
    $fixture = Join-Path $testRoot ('runtime-test-' + [Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($fixture)
    try {
        Copy-Item -LiteralPath $output -Destination $fixture
        $runner = Join-Path $fixture 'AgentLoopTests.exe'
        if (!$Evaluate) { & $runner --python }
        elseif ($Live) { & $runner --live-eval $outputDir }
        else { & $runner --mock-eval $outputDir }
    } finally {
        Get-ChildItem -LiteralPath $fixture -File | ForEach-Object { Remove-Item -LiteralPath $_.FullName }
        Remove-Item -LiteralPath $fixture
    }
} else { & $output }
if ($LASTEXITCODE -ne 0) { throw 'AgentLoop tests failed.' }
