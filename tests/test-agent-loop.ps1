param([switch]$PythonPlanner, [switch]$Evaluate, [switch]$Live)
if ($Live -and !$Evaluate) { throw 'Use -Evaluate -Live together.' }
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$outputDir = Join-Path $root 'dist'
[void][IO.Directory]::CreateDirectory($outputDir)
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
