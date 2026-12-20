param([guid]$RunId = [guid]::NewGuid())
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\ArtifactPaths.ps1"
. "$PSScriptRoot\TestBuild.ps1"
$outputDir = Join-Path $testRoot "$RunId"
[void][IO.Directory]::CreateDirectory($outputDir)
$output = Join-Path $outputDir 'PersonalityTests.exe'
$modules = @(Get-TestSources Personality)
$modules += Join-Path $PSScriptRoot 'M4Tests.cs'
$test = Join-Path $PSScriptRoot 'PersonalityTests.cs'
& $compiler @testOptions "/out:$output" @modelRefs @modules $test (Join-Path $PSScriptRoot 'LaunchPresetTests.cs') (Join-Path $PSScriptRoot 'FileToolTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Personality test compilation failed.' }
& $output
if ($LASTEXITCODE -ne 0) { throw 'Personality tests failed.' }
