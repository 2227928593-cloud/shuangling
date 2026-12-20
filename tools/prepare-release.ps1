param(
    [string]$OutDir,
    [string]$ExePath,
    [switch]$MSBuild,
    [string]$Version,
    [switch]$VerifyOnly
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$utf8NoBom = New-Object Text.UTF8Encoding($false)

$whitelist = @(
    'dist/大肥龙桌宠.exe',
    'python/planner.py',
    'python/task_state.py',
    'python/semantic.py',
    'python/clock_server.py',
    'python/local_ocr.py',
    'python/check_environment.py',
    'python/requirements.in',
    'python/requirements.txt',
    'tools/codex_turn_probe.py',
    'assets/ChinaCities-LICENSE.md',
    'README.md',
    'docs/V2_RUNTIME.md',
    'docs/DEVELOPMENT.md',
    'docs/M6-B3.md'
)

$forbiddenNamePatterns = @(
    'companion.json*',
    'personality.json*',
    'todos.json*',
    'file-roots.json*',
    'launch-presets.json*',
    'agent-schedules.json*',
    'agent-workflows.json*',
    'desktop-pet.*',
    '*.log',
    '*.log.*',
    '*.sqlite3*',
    '*.jsonl',
    '*.pending',
    '*.rollback',
    '.env*',
    '*secret*',
    '*credential*',
    '*.key',
    '*.pem'
)

$forbiddenSegmentNames = @('.venv', '.git', '__pycache__')

function Get-NormalizedFullPath([string]$path) {
    $resolved = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($path)
    return $resolved.TrimEnd('\', '/')
}

function Assert-NotDailyDist([string]$path) {
    $full = Get-NormalizedFullPath $path
    $dailyDist = Get-NormalizedFullPath (Join-Path $root 'dist')
    if ($full.Equals($dailyDist, [StringComparison]::OrdinalIgnoreCase) -or
        $full.StartsWith($dailyDist + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to write release package into daily dist directory: $full"
    }
}

function Get-RelativeSlashPath([string]$baseDir, [string]$filePath) {
    $base = (Get-NormalizedFullPath $baseDir) + '\'
    $full = Get-NormalizedFullPath $filePath
    if (-not $full.StartsWith($base, [StringComparison]::OrdinalIgnoreCase)) {
        throw "File is outside target directory: $full"
    }
    return $full.Substring($base.Length).Replace('\', '/')
}

function Get-PinCount([string]$path) {
    return @(Get-Content -LiteralPath $path -Encoding UTF8 | Where-Object {
        $t = $_.Trim()
        $t.Length -gt 0 -and -not $t.StartsWith('#')
    }).Count
}

function Get-GitMetadata([string]$repoRoot) {
    $gitMarker = Join-Path $repoRoot '.git'
    if (-not (Test-Path -LiteralPath $gitMarker)) {
        return [ordered]@{
            source = 'archive'
            branch = $null
            commit = $null
            shortCommit = $null
            dirty = $null
            statusCount = $null
        }
    }
    $branch = $null
    $commit = $null
    $statusLines = @()
    $oldEap = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $b = & git -C $repoRoot rev-parse --abbrev-ref HEAD 2>$null
        if ($LASTEXITCODE -eq 0 -and $b) { $branch = ($b | Select-Object -First 1).Trim() }
        $c = & git -C $repoRoot rev-parse HEAD 2>$null
        if ($LASTEXITCODE -eq 0 -and $c) { $commit = ($c | Select-Object -First 1).Trim() }
        $s = & git -C $repoRoot status --short 2>$null
        if ($LASTEXITCODE -eq 0 -and $s) { $statusLines = @($s | Where-Object { $_ -and $_.Trim().Length -gt 0 }) }
    } finally {
        $ErrorActionPreference = $oldEap
    }
    if (-not $commit) {
        return [ordered]@{
            source = 'archive'
            branch = $null
            commit = $null
            shortCommit = $null
            dirty = $null
            statusCount = $null
        }
    }
    return [ordered]@{
        source = 'git'
        branch = $branch
        commit = $commit
        shortCommit = $commit.Substring(0, [Math]::Min(7, $commit.Length))
        dirty = ($statusLines.Count -gt 0)
        statusCount = $statusLines.Count
    }
}

function Invoke-ReleaseAudit([string]$packageDir) {
    $fullDir = Get-NormalizedFullPath $packageDir
    if (-not (Test-Path -LiteralPath $fullDir -PathType Container)) {
        throw "Release package directory does not exist: $fullDir"
    }
    $files = @(Get-ChildItem -LiteralPath $fullDir -Recurse -File -Force)
    $relPaths = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)

    foreach ($file in $files) {
        $rel = Get-RelativeSlashPath $fullDir $file.FullName
        $segments = $rel.Split('/')
        foreach ($seg in $segments) {
            if ($forbiddenSegmentNames -contains $seg) {
                throw "Forbidden directory segment in release package: $rel"
            }
        }
        $leaf = $segments[$segments.Length - 1]
        foreach ($pattern in $forbiddenNamePatterns) {
            if ($leaf -like $pattern) {
                throw "Forbidden file in release package: $rel (matched $pattern)"
            }
        }
        [void]$relPaths.Add($rel)
    }

    $expected = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($item in $whitelist) { [void]$expected.Add($item) }
    [void]$expected.Add('BUILD_METADATA.json')
    [void]$expected.Add('SHA256SUMS.txt')

    foreach ($exp in $expected) {
        if (-not $relPaths.Contains($exp)) {
            throw "Missing required release file: $exp"
        }
    }
    foreach ($actual in $relPaths) {
        if (-not $expected.Contains($actual)) {
            throw "Unexpected file outside release whitelist: $actual"
        }
    }

    $sumsPath = Join-Path $fullDir 'SHA256SUMS.txt'
    $sumLines = @(Get-Content -LiteralPath $sumsPath -Encoding UTF8 | Where-Object { $_.Trim().Length -gt 0 })
    $expectedSumCount = $expected.Count - 1
    if ($sumLines.Count -ne $expectedSumCount) {
        throw "SHA256SUMS.txt entry count mismatch: expected $expectedSumCount, got $($sumLines.Count)"
    }
    $seenSums = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $exeHash = $null
    foreach ($line in $sumLines) {
        if ($line -notmatch '^([0-9A-F]{64})  (.+)$') {
            throw "Malformed SHA256SUMS.txt line: $line"
        }
        $recordedHash = $Matches[1]
        $relItem = $Matches[2]
        if ($relItem -eq 'SHA256SUMS.txt') { throw 'SHA256SUMS.txt must not hash itself.' }
        if (-not $seenSums.Add($relItem)) { throw "Duplicate entry in SHA256SUMS.txt: $relItem" }
        if (-not $relPaths.Contains($relItem)) { throw "Listed file missing from release package: $relItem" }
        $diskPath = Join-Path $fullDir ($relItem.Replace('/', '\'))
        $actualHash = (Get-FileHash -LiteralPath $diskPath -Algorithm SHA256).Hash
        if ($actualHash -cne $recordedHash) {
            throw "SHA-256 mismatch for ${relItem}: recorded $recordedHash, actual $actualHash"
        }
        if ($relItem -eq 'dist/大肥龙桌宠.exe') { $exeHash = $actualHash }
    }
    if (-not $exeHash) { throw 'Missing executable hash in SHA256SUMS.txt' }
    Write-Output "PASS release package whitelist and SHA256SUMS ($($expected.Count) files, exe $($exeHash.Substring(0,8)))"
}

if (-not $OutDir) {
    $OutDir = Join-Path $root ('artifacts\release\' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}
Assert-NotDailyDist $OutDir
$targetDir = Get-NormalizedFullPath $OutDir

if ($VerifyOnly) {
    Invoke-ReleaseAudit $targetDir
    return
}

if (Test-Path -LiteralPath $targetDir) {
    if ((Get-ChildItem -LiteralPath $targetDir -Force | Measure-Object).Count -gt 0) {
        throw "Target release directory is not empty: $targetDir"
    }
}
[void][IO.Directory]::CreateDirectory($targetDir)

$destExe = Join-Path $targetDir 'dist\大肥龙桌宠.exe'
[void][IO.Directory]::CreateDirectory((Split-Path -Parent $destExe))
if ($ExePath) {
    if (-not (Test-Path -LiteralPath $ExePath -PathType Leaf)) {
        throw "Provided executable does not exist: $ExePath"
    }
    Copy-Item -LiteralPath $ExePath -Destination $destExe -Force
} else {
    $buildArgs = @{ OutFile = $destExe }
    if ($MSBuild) { $buildArgs.MSBuild = $true }
    & (Join-Path $root 'build.ps1') @buildArgs | Out-Null
}

foreach ($rel in $whitelist) {
    if ($rel -eq 'dist/大肥龙桌宠.exe') { continue }
    $src = Join-Path $root ($rel.Replace('/', '\'))
    if (-not (Test-Path -LiteralPath $src -PathType Leaf)) {
        throw "Missing whitelist source file: $rel"
    }
    $dst = Join-Path $targetDir ($rel.Replace('/', '\'))
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $dst))
    Copy-Item -LiteralPath $src -Destination $dst -Force
}

$exeItem = Get-Item -LiteralPath $destExe
$exeSha = (Get-FileHash -LiteralPath $destExe -Algorithm SHA256).Hash
$gitInfo = Get-GitMetadata $root
$shortRef = if ($gitInfo.shortCommit) { $gitInfo.shortCommit } else { 'archive' }
$resolvedVersion = if ($Version) { $Version } else { "v2-$shortRef-$($exeSha.Substring(0,8))" }

$reqIn = Join-Path $root 'python\requirements.in'
$reqTxt = Join-Path $root 'python\requirements.txt'
$metadata = [ordered]@{
    schemaVersion = 1
    builtAtUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    buildMode = $(if ($MSBuild) { 'msbuild' } else { 'csc' })
    version = $resolvedVersion
    git = $gitInfo
    executable = [ordered]@{
        relativePath = 'dist/大肥龙桌宠.exe'
        sha256 = $exeSha
        sizeBytes = $exeItem.Length
    }
    pythonLock = [ordered]@{
        directCount = (Get-PinCount $reqIn)
        lockedCount = (Get-PinCount $reqTxt)
        requirementsInSha256 = (Get-FileHash -LiteralPath $reqIn -Algorithm SHA256).Hash
        requirementsTxtSha256 = (Get-FileHash -LiteralPath $reqTxt -Algorithm SHA256).Hash
    }
    whitelistCount = $whitelist.Count
    excludedCategories = @('personal_data', 'credentials', 'local_logs', 'sqlite_state', 'venv', 'legacy_portable_exe')
}

$metadataJson = $metadata | ConvertTo-Json -Depth 5
[IO.File]::WriteAllText((Join-Path $targetDir 'BUILD_METADATA.json'), $metadataJson + "`n", $utf8NoBom)

$sumEntries = New-Object 'System.Collections.Generic.List[string]'
$orderedRel = @($whitelist + @('BUILD_METADATA.json')) | Sort-Object
foreach ($rel in $orderedRel) {
    $file = Join-Path $targetDir ($rel.Replace('/', '\'))
    $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
    [void]$sumEntries.Add("$hash  $rel")
}
[IO.File]::WriteAllText((Join-Path $targetDir 'SHA256SUMS.txt'), ($sumEntries -join "`n") + "`n", $utf8NoBom)

Invoke-ReleaseAudit $targetDir
