param([switch]$Wpf, [switch]$SkipWinOcr, [string]$OutFile)
$ErrorActionPreference = 'Stop'
$tempDir = $null
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    if ($OutFile) {
        $isoExe = $OutFile
    } else {
        $tempDir = Join-Path $env:TEMP ('shuangling-v2-verify-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
        [void][IO.Directory]::CreateDirectory($tempDir)
        $isoExe = Join-Path $tempDir '大肥龙桌宠.exe'
    }
    ./build.ps1 -OutFile $isoExe
    ./.venv/Scripts/python.exe -m pip check
    if ($LASTEXITCODE) { throw 'Python dependencies' }
    ./.venv/Scripts/python.exe -m unittest discover -s python
    if ($LASTEXITCODE) { throw 'Python runtime' }
    ./.venv/Scripts/python.exe -I -B tests/test_codex_turn_probe.py
    if ($LASTEXITCODE) { throw 'Codex turn probe' }
    ./tests/test-codex-watch.ps1 -Window
    if ($SkipWinOcr) { ./tests/test-pin-ocr.ps1 -SkipWinOcr } else { ./tests/test-pin-ocr.ps1 }
    ./tests/test-personality.ps1
    ./tests/test-todo.ps1
    ./tests/test-reminders.ps1
    ./tests/test-agent-loop.ps1 -PythonPlanner
    ./dist/AgentLoopTests.exe --v2
    if ($LASTEXITCODE) { throw 'Runtime admission and verification' }
    ./tests/test-agent-loop.ps1 -Evaluate -MultiStep
    ./tests/test-agent-loop.ps1 -M3
    ./tests/test-agent-loop.ps1 -Benchmark
    if ($Wpf) {
        ./tests/test-read-tools-wpf.ps1 -Exe $isoExe -M4
        ./tests/test-read-tools-wpf.ps1 -Exe $isoExe
        ./tests/test-python-wpf.ps1 -Exe $isoExe
        ./tests/test-reminders-wpf.ps1 -SkipMutexFixture
        ./tests/test-m5-memory-wpf.ps1 -Exe $isoExe
        ./tests/test-safety-gaps-wpf.ps1 -Exe $isoExe
        $wpfPs = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
        & $wpfPs -NoProfile -STA -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'test-codex-turn-wpf.ps1') -Exe $isoExe
        if ($LASTEXITCODE) { throw 'Codex turn WPF failed' }
        foreach ($state in 'completed','failed','interrupted') {
            & $wpfPs -NoProfile -STA -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'test-codex-turn-wpf.ps1') -Exe $isoExe -DuringQuiet $state
            if ($LASTEXITCODE) { throw "Codex turn WPF ($state) failed" }
        }
        ./tests/test-ui-navigation.ps1 -Exe $isoExe
        ./tests/test-pin-ocr-wpf.ps1 -Exe $isoExe
    }
} finally {
    Pop-Location
    if ($tempDir -and (Test-Path -LiteralPath $tempDir)) {
        Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
