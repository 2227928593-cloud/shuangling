param([switch]$Wpf, [switch]$SkipWinOcr, [string]$OutFile, [switch]$MSBuild, [guid]$RunId = [guid]::NewGuid())
$ErrorActionPreference = 'Stop'
$runId = $RunId
Write-Output "Run ID: $runId"
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    . "$PSScriptRoot\ArtifactPaths.ps1"
    $testDir = Join-Path $testRoot $runId
    $isoExe = if ($OutFile) { $OutFile } else { Join-Path $testDir '大肥龙桌宠.exe' }
    $isoExe = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($isoExe)
    if ($isoExe.StartsWith((Join-Path $PWD 'dist\'), [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Test output cannot target the daily dist directory.'
    }
    ./build.ps1 -OutFile $isoExe -MSBuild:$MSBuild
    Write-Output "SHA256: $((Get-FileHash -LiteralPath $isoExe).Hash)"
    ./tests/test-logic.ps1 -RunId $runId
    if (!(Test-Path -LiteralPath ./.venv/Scripts/python.exe -PathType Leaf)) { throw 'Missing .venv/Scripts/python.exe. See docs/V2_RUNTIME.md.' }
    ./.venv/Scripts/python.exe -I -B python/check_environment.py
    if ($LASTEXITCODE) { throw 'Python environment' }
    ./.venv/Scripts/python.exe -m pip check
    if ($LASTEXITCODE) { throw 'Python dependencies' }
    ./.venv/Scripts/python.exe -m unittest discover -s python
    if ($LASTEXITCODE) { throw 'Python runtime' }
    ./.venv/Scripts/python.exe -I -B tests/test_codex_turn_probe.py
    if ($LASTEXITCODE) { throw 'Codex turn probe' }
    ./tests/test-codex-watch.ps1 -WindowOnly -RunId $runId
    if ($SkipWinOcr) { ./tests/test-pin-ocr.ps1 -SkipWinOcr } else { ./tests/test-pin-ocr.ps1 }
    ./tests/test-personality.ps1 -RunId $runId
    ./tests/test-agent-loop.ps1 -RunId $runId -PythonPlanner
    & (Join-Path $testDir 'AgentLoopTests.exe') --v2
    if ($LASTEXITCODE) { throw 'Runtime admission and verification' }
    ./tests/test-agent-loop.ps1 -RunId $runId -Evaluate -MultiStep
    ./tests/test-agent-loop.ps1 -RunId $runId -M3
    ./tests/test-agent-loop.ps1 -RunId $runId -Benchmark
    if ($Wpf) {
        ./tests/test-read-tools-wpf.ps1 -Exe $isoExe -M4
        ./tests/test-read-tools-wpf.ps1 -Exe $isoExe
        ./tests/test-python-wpf.ps1 -Exe $isoExe
        ./tests/test-reminders-wpf.ps1 -SkipMutexFixture
        ./tests/test-m5-memory-wpf.ps1 -Exe $isoExe
        ./tests/test-safety-gaps-wpf.ps1 -Exe $isoExe
        $wpfPs = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
        foreach ($state in '','completed','failed','interrupted') {
            $fixtureId = [guid]::NewGuid()
            $fixture = Join-Path $PWD "artifacts\turn-test-$fixtureId"
            $extra = @()
            if ($state) { $extra = '-DuringQuiet', $state }
            try {
                & $wpfPs -NoProfile -STA -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'test-codex-turn-wpf.ps1') -Exe $isoExe -FixtureId $fixtureId @extra
                if ($LASTEXITCODE) { throw "Codex turn WPF ($state) failed" }
            } finally {
                if (Test-Path -LiteralPath $fixture) {
                    $resolved = (Resolve-Path -LiteralPath $fixture).ProviderPath
                    if ($resolved -ne $fixture) { throw "Unexpected fixture path: $resolved" }
                    Remove-Item -LiteralPath $resolved -Recurse -Force
                }
            }
        }
        ./tests/test-ui-navigation.ps1 -Exe $isoExe
        ./tests/test-file-tools-wpf.ps1 -Exe $isoExe
        ./tests/test-file-search-wpf.ps1 -Exe $isoExe
        ./tests/test-pin-ocr-wpf.ps1 -Exe $isoExe
    }
} finally {
    Pop-Location
}
