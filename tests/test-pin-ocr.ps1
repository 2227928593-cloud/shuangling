param([switch]$SkipWinOcr)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\ArtifactPaths.ps1"
. "$PSScriptRoot\TestBuild.ps1"
$dir = Join-Path $testRoot ('pin-ocr-tests-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($dir)
try {
    $output = Join-Path $dir 'PinOcrTests.exe'
    $refs = @(Get-DesktopReferences)
    $sources = @(Get-ModuleSources Infrastructure) + @(Get-ModuleSources Capture)
    & $compiler @testOptions "/out:$output" @refs @sources "$PSScriptRoot\PinOcrTests.cs"
    if ($LASTEXITCODE -ne 0) { throw 'PinOcrTests compilation failed.' }
    if ($SkipWinOcr) { & $output --skip-win-ocr } else { & $output }
    if ($LASTEXITCODE -ne 0) { throw 'PinOcrTests failed.' }
    if (!$SkipWinOcr) {
        $isolated = Join-Path $dir 'dist'
        [void][IO.Directory]::CreateDirectory($isolated)
        Copy-Item -LiteralPath $output -Destination $isolated
        & (Join-Path $isolated 'PinOcrTests.exe') --without-python
        if ($LASTEXITCODE) { throw 'Windows OCR fallback without Python failed.' }
    }
} finally {
    if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
}
