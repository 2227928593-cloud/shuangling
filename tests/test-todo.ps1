param([guid]$RunId = [guid]::NewGuid())
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\ArtifactPaths.ps1"
. "$PSScriptRoot\TestBuild.ps1"
$outputDir = Join-Path $testRoot "$RunId"
[void][IO.Directory]::CreateDirectory($outputDir)
$output = Join-Path $outputDir 'TodoTests.exe'
$modules = @(Get-TestSources Todo)
$test = Join-Path $PSScriptRoot 'TodoTests.cs'
& $compiler @testOptions "/out:$output" @webRefs @modules $test
if ($LASTEXITCODE -ne 0) { throw 'Todo test compilation failed.' }
& $output
if ($LASTEXITCODE -ne 0) { throw 'Todo tests failed.' }
