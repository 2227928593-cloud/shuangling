$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$outputDir = Join-Path $root 'dist'
[void][IO.Directory]::CreateDirectory($outputDir)
$output = Join-Path $outputDir 'PersonalityTests.exe'
$modules = @('PersonalityStore.cs','PersonaMemory.cs','ProactivePolicy.cs','SystemEvent.cs','PetEmotion.cs','OutboundPolicy.cs','PersonaModel.cs','AgentTools.cs','AgentAudit.cs','ToolApproval.cs','TodoStore.cs','LaunchPresets.cs','LocalVolume.cs','LocalFileHandles.cs','FileRoots.cs','FileTools.cs') | ForEach-Object { Join-Path $root "src\$_" }
$modules += Join-Path $root 'src\FocusTaskRun.cs'
$modules += Join-Path $PSScriptRoot 'M4Tests.cs'
$test = Join-Path $PSScriptRoot 'PersonalityTests.cs'
& "$framework\csc.exe" /nologo /target:exe /codepage:65001 "/out:$output" "/reference:$framework\System.Net.Http.dll" "/reference:$framework\System.Web.Extensions.dll" @modules $test (Join-Path $PSScriptRoot 'LaunchPresetTests.cs') (Join-Path $PSScriptRoot 'FileToolTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Personality test compilation failed.' }
& $output
if ($LASTEXITCODE -ne 0) { throw 'Personality tests failed.' }
