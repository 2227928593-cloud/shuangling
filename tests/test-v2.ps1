param([switch]$Wpf)
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    ./build.ps1
    ./.venv/Scripts/python.exe -m pip check
    if ($LASTEXITCODE) { throw 'Python dependencies' }
    ./.venv/Scripts/python.exe -m unittest discover -s python
    if ($LASTEXITCODE) { throw 'Python runtime' }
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
        ./tests/test-read-tools-wpf.ps1 -M4
        ./tests/test-read-tools-wpf.ps1
        ./tests/test-python-wpf.ps1
        ./tests/test-reminders-wpf.ps1 -SkipMutexFixture
    }
} finally { Pop-Location }
