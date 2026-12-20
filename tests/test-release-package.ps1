param([string]$ExePath)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. "$PSScriptRoot\ArtifactPaths.ps1"
$script = Join-Path $root 'tools\prepare-release.ps1'

function Assert-Throws([scriptblock]$action, [string]$label) {
    $threw = $false
    try { & $action } catch { $threw = $true }
    if (-not $threw) { throw "Expected failure: $label" }
}

$tempBase = Join-Path $testRoot ('release-pkg-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($tempBase)
try {
    $exe = $ExePath
    if (-not $exe) {
        $exe = Join-Path $tempBase 'sample\大肥龙桌宠.exe'
        & (Join-Path $root 'build.ps1') -OutFile $exe | Out-Null
    }
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
        throw "Executable not found: $exe"
    }

    # 1. Normal package + VerifyOnly
    $pkgDir = Join-Path $tempBase 'pkg'
    & $script -ExePath $exe -OutDir $pkgDir -Version 'test-ver' | Out-Null
    $metaPath = Join-Path $pkgDir 'BUILD_METADATA.json'
    $sumsPath = Join-Path $pkgDir 'SHA256SUMS.txt'
    if (-not (Test-Path -LiteralPath $metaPath -PathType Leaf)) { throw 'Missing BUILD_METADATA.json' }
    if (-not (Test-Path -LiteralPath $sumsPath -PathType Leaf)) { throw 'Missing SHA256SUMS.txt' }
    $meta = Get-Content -LiteralPath $metaPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($meta.schemaVersion -ne 1 -or $meta.version -ne 'test-ver') { throw 'Invalid metadata version/schema' }
    if ($meta.executable.sha256 -ne (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash) { throw 'Metadata exe hash mismatch' }
    if ($meta.pythonLock.directCount -lt 1 -or $meta.pythonLock.lockedCount -lt $meta.pythonLock.directCount) { throw 'Invalid pythonLock counts' }
    & $script -OutDir $pkgDir -VerifyOnly | Out-Null

    # 2. Daily dist guard
    Assert-Throws { & $script -ExePath $exe -OutDir (Join-Path $root 'dist') } 'daily dist root'
    Assert-Throws { & $script -ExePath $exe -OutDir (Join-Path $root 'dist\sub') } 'daily dist child'
    Assert-Throws { & $script -ExePath $exe -OutDir (Join-Path $root 'dist\..\dist') } 'daily dist traversal'

    # 3. Forbidden files guard
    foreach ($badRel in @('dist\companion.json', 'agent-audit.log', 'agent-tasks.sqlite3', '.env')) {
        $badDir = Join-Path $tempBase ('bad-' + [guid]::NewGuid().ToString('N'))
        Copy-Item -LiteralPath $pkgDir -Destination $badDir -Recurse
        $badFile = Join-Path $badDir $badRel
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $badFile))
        [IO.File]::WriteAllText($badFile, 'forbidden')
        Assert-Throws { & $script -OutDir $badDir -VerifyOnly } "forbidden file $badRel"
    }

    # 4. Tamper detection
    $tamperDir = Join-Path $tempBase 'tamper'
    Copy-Item -LiteralPath $pkgDir -Destination $tamperDir -Recurse
    [IO.File]::AppendAllText((Join-Path $tamperDir 'README.md'), ' ')
    Assert-Throws { & $script -OutDir $tamperDir -VerifyOnly } 'tampered README.md'

    Write-Output 'PASS release package whitelist, forbidden-file guard, dist guard and SHA-256 verification'
} finally {
    if (Test-Path -LiteralPath $tempBase) {
        $resolved = (Resolve-Path -LiteralPath $tempBase).ProviderPath
        $rootFull = (Resolve-Path -LiteralPath $testRoot).ProviderPath
        if ($resolved.StartsWith($rootFull + '\', [StringComparison]::OrdinalIgnoreCase)) {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
