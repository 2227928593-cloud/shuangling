param([guid]$RunId = [guid]::NewGuid())
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\ArtifactPaths.ps1"
. "$PSScriptRoot\TestBuild.ps1"
$outputDir = Join-Path $testRoot $RunId
[void][IO.Directory]::CreateDirectory($outputDir)
$output = Join-Path $outputDir 'DesktopPerceptionTests.exe'
$modules = @(Get-TestSources Desktop)
$test = Join-Path $PSScriptRoot 'DesktopPerceptionTests.cs'
& $compiler @testOptions "/out:$output" @agentRefs @modules $test
if ($LASTEXITCODE -ne 0) { throw 'Desktop perception test compilation failed.' }
& $output
if ($LASTEXITCODE -ne 0) { throw 'Desktop perception tests failed.' }
