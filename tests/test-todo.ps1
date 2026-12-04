$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$outputDir = Join-Path $root 'dist'
[void][IO.Directory]::CreateDirectory($outputDir)
$output = Join-Path $outputDir 'TodoTests.exe'
$modules = @('AgentTools.cs','AgentAudit.cs','ToolApproval.cs','TodoStore.cs','LaunchPresets.cs','LocalVolume.cs','LocalFileHandles.cs','FileRoots.cs','FileTools.cs') | ForEach-Object { Join-Path $root "src\$_" }
$test = Join-Path $PSScriptRoot 'TodoTests.cs'
& "$framework\csc.exe" /nologo /target:exe /codepage:65001 "/out:$output" "/reference:$framework\System.Web.Extensions.dll" @modules $test
if ($LASTEXITCODE -ne 0) { throw 'Todo test compilation failed.' }
& $output
if ($LASTEXITCODE -ne 0) { throw 'Todo tests failed.' }
