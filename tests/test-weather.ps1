param([switch]$Live, [guid]$RunId = [guid]::NewGuid())
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. "$PSScriptRoot\ArtifactPaths.ps1"
. "$PSScriptRoot\TestBuild.ps1"
$outputDir = Join-Path $testRoot $RunId
[void][IO.Directory]::CreateDirectory($outputDir)
$output = Join-Path $outputDir 'WeatherTests.exe'
$modules = @(Get-TestSources Weather)
$index = Join-Path $root 'assets\ChinaCities.tsv'
& $compiler @testOptions "/out:$output" @modelRefs "/resource:$index,ChinaCities.tsv" @modules "$PSScriptRoot\WeatherTests.cs" "$PSScriptRoot\OutboundPolicyTests.cs"
if ($LASTEXITCODE -ne 0) { throw 'Weather test compilation failed.' }
if ($Live) { & $output --live } else { & $output }
if ($LASTEXITCODE -ne 0) { throw 'Weather tests failed.' }
