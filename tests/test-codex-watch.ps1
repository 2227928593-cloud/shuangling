param([switch]$Window, [switch]$Soak, [guid]$RunId = [guid]::NewGuid(), [switch]$WindowOnly)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. "$PSScriptRoot\ArtifactPaths.ps1"
. "$PSScriptRoot\TestBuild.ps1"
$dir = Join-Path $testRoot "$RunId\codex-watch-tests"
[void][IO.Directory]::CreateDirectory($dir)
if (!$WindowOnly) {
    $exe = Join-Path $dir 'CodexWatchTests.exe'
    & $compiler @testOptions "/out:$exe" (Get-ModuleSources CodexWatch) "$PSScriptRoot\CodexWatchTests.cs"
    if ($LASTEXITCODE) { throw 'compile failed' }
    & $exe
    if ($LASTEXITCODE) { throw 'state tests failed' }
}
if ($Window -or $Soak -or $WindowOnly) {
    $exe = Join-Path $dir 'CodexWatchWindowTests.exe'
    $refs = @(Get-DesktopReferences)
    $files = @(Get-DesktopSources)
    $assets = Get-ChildItem "$root\assets" -File | Where-Object { $_.Extension -in '.png','.tsv' } |
        ForEach-Object { "/resource:$($_.FullName),$($_.Name)" }
    & $compiler @testOptions /main:CodexWatchWindowTests "/out:$exe" @refs @assets @files "$PSScriptRoot\CodexWatchWindowTests.cs"
    if ($LASTEXITCODE) { throw 'window test compile failed' }
    if ($Soak) { & $exe --soak } else { & $exe }
    if ($LASTEXITCODE) { throw 'window test failed' }
}
