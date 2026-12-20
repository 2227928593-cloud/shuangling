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
$oldEap = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
try {
    $runOut = & $output 2>&1
    $exitCode = $LASTEXITCODE
} finally {
    $ErrorActionPreference = $oldEap
}
foreach ($line in @($runOut)) { Write-Output "$line" }
if ($exitCode -ne 0) {
    $detail = (@($runOut) | ForEach-Object { "$_".Trim() } | Where-Object { $_.Length -gt 0 } | Select-Object -Last 6) -join ' | '
    throw "Personality tests failed ($exitCode): $detail"
}
