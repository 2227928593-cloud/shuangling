param([switch]$Live)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$outputDir = Join-Path $root 'dist'
[void][IO.Directory]::CreateDirectory($outputDir)
$output = Join-Path $outputDir 'WeatherTests.exe'
$index = Join-Path $root 'assets\ChinaCities.tsv'
& "$framework\csc.exe" /nologo /target:exe /codepage:65001 "/out:$output" "/reference:$framework\System.Net.Http.dll" "/reference:$framework\System.Web.Extensions.dll" "/resource:$index,ChinaCities.tsv" "$root\src\OutboundPolicy.cs" "$root\src\WeatherDirectory.cs" "$PSScriptRoot\WeatherTests.cs" "$PSScriptRoot\OutboundPolicyTests.cs"
if ($LASTEXITCODE -ne 0) { throw 'Weather test compilation failed.' }
if ($Live) { & $output --live } else { & $output }
if ($LASTEXITCODE -ne 0) { throw 'Weather tests failed.' }
