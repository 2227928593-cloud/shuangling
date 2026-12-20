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
    $oldEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $runOut = if ($SkipWinOcr) { & $output --skip-win-ocr 2>&1 } else { & $output 2>&1 }
        $exitCode = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $oldEap
    }
    foreach ($line in @($runOut)) { Write-Output "$line" }
    if ($exitCode -ne 0) {
        $detail = (@($runOut) | ForEach-Object { "$_".Trim() } | Where-Object { $_.Length -gt 0 } | Select-Object -First 3) -join ' | '
        throw "PinOcrTests failed ($exitCode): $detail"
    }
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
