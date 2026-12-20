$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\ArtifactPaths.ps1"
. "$PSScriptRoot\TestBuild.ps1"
$dir = Join-Path $testRoot ('paths-' + [guid]::NewGuid())
[void][IO.Directory]::CreateDirectory($dir)
try {
    $exe = Join-Path $dir 'RuntimePathsTests.exe'
    & $compiler @testOptions "/out:$exe" (Get-ModuleSources Infrastructure) "$PSScriptRoot\RuntimePathsTests.cs"
    if ($LASTEXITCODE) { throw 'Runtime paths compilation failed' }
    & $exe
    if ($LASTEXITCODE) { throw 'Runtime paths regression failed' }
} finally {
    $resolved = (Resolve-Path -LiteralPath $dir).ProviderPath
    if ($resolved -ne $dir) { throw "Unexpected path: $resolved" }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
