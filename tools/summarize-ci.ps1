param(
    [Parameter(Mandatory)][guid]$RunId,
    [string]$LegacyExe,
    [string]$ProjectExe,
    [string]$EnvCheckFile,
    [string]$PipCheckFile,
    [string]$ReleaseDir,
    [string]$EnvironmentLabel = 'local'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. "$PSScriptRoot\..\tests\ArtifactPaths.ps1"
$utf8NoBom = New-Object Text.UTF8Encoding($false)

$dir = Join-Path $reportRoot $RunId
[void][IO.Directory]::CreateDirectory($dir)

function Get-ExeHashShort([string]$path) {
    if (-not $path -or -not (Test-Path -LiteralPath $path -PathType Leaf)) { return 'N/A' }
    return (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
}

function Get-FirstNonEmptyLine([string]$path) {
    if (-not $path -or -not (Test-Path -LiteralPath $path -PathType Leaf)) { return 'N/A' }
    $line = Get-Content -LiteralPath $path -Encoding UTF8 | Where-Object { $_.Trim().Length -gt 0 } | Select-Object -First 1
    if ($line) { return $line.Trim() }
    return 'N/A'
}

$benchPath = Join-Path $dir 'benchmark.json'
$benchTotal = 'N/A'; $benchDev = 'N/A'; $benchFrozen = 'N/A'
$benchCs = 'N/A'; $benchJson = 'N/A'; $benchNative = 'N/A'; $benchDataset = 'N/A'
if (Test-Path -LiteralPath $benchPath -PathType Leaf) {
    $bench = Get-Content -LiteralPath $benchPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $scores = @($bench.scores)
    $okAll = @($scores | Where-Object { $_.ok }).Count
    $benchTotal = "$okAll/$($scores.Count)"
    $devAll = @($scores | Where-Object { $_.split -eq 'dev' })
    $frozenAll = @($scores | Where-Object { $_.split -eq 'frozen' })
    $benchDev = "$(@($devAll | Where-Object { $_.ok }).Count)/$($devAll.Count)"
    $benchFrozen = "$(@($frozenAll | Where-Object { $_.ok }).Count)/$($frozenAll.Count)"
    $csAll = @($scores | Where-Object { $null -ne $_.results.cs })
    $jsonAll = @($scores | Where-Object { $null -ne $_.results.json })
    $nativeAll = @($scores | Where-Object { $null -ne $_.results.native })
    $benchCs = "$(@($csAll | Where-Object { $_.results.cs }).Count)/$($csAll.Count)"
    $benchJson = "$(@($jsonAll | Where-Object { $_.results.json }).Count)/$($jsonAll.Count)"
    $benchNative = "$(@($nativeAll | Where-Object { $_.results.native }).Count)/$($nativeAll.Count)"
    $benchDataset = [string]$bench.dataset
}

$holdoutRows = foreach ($ds in @('b', 'b2', 'b3')) {
    $okFile = Join-Path $dir "holdout-$ds\offline.ok"
    $freeze = if (Test-Path -LiteralPath $okFile -PathType Leaf) { (Get-Content -LiteralPath $okFile -Raw -Encoding UTF8).Trim() } else { 'missing' }
    "| holdout-$ds | ``$freeze`` |"
}

$releaseLine = 'Not generated'
$metaCommit = 'N/A'
$metaDirty = 'N/A'
$metaVersion = 'N/A'
$metaFiles = 'N/A'
if ($ReleaseDir) {
    $metaPath = Join-Path $ReleaseDir 'BUILD_METADATA.json'
    $sumsPath = Join-Path $ReleaseDir 'SHA256SUMS.txt'
    if (Test-Path -LiteralPath $metaPath -PathType Leaf) {
        $meta = Get-Content -LiteralPath $metaPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $metaVersion = [string]$meta.version
        $metaCommit = if ($meta.git.shortCommit) { [string]$meta.git.shortCommit } else { [string]$meta.git.source }
        $metaDirty = if ($null -eq $meta.git.dirty) { 'N/A' } else { [string]$meta.git.dirty }
        $metaFiles = [string]$meta.whitelistCount
        $sumsState = if (Test-Path -LiteralPath $sumsPath -PathType Leaf) { 'present' } else { 'missing' }
        $releaseLine = "version=``$metaVersion``, commit=``$metaCommit``, dirty=``$metaDirty``, whitelist=``$metaFiles``, SHA256SUMS=``$sumsState``"
    }
}

$legacyHash = Get-ExeHashShort $LegacyExe
$projectHash = Get-ExeHashShort $ProjectExe
$envLine = Get-FirstNonEmptyLine $EnvCheckFile
$pipLine = Get-FirstNonEmptyLine $PipCheckFile

$lines = @(
    "# Shuangling V2 Offline CI Summary",
    "",
    "- **Environment**: ``$EnvironmentLabel``",
    "- **Run ID**: ``$RunId``",
    "- **Generated (UTC)**: ``$((Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ'))``",
    "",
    "## Builds & Contract Parity",
    "",
    "| Build | SHA-256 |",
    "|---|---|",
    "| Legacy csc | ``$legacyHash`` |",
    "| MSBuild Release | ``$projectHash`` |",
    "",
    "## Python Environment Integrity",
    "",
    "- **check_environment.py**: $envLine",
    "- **pip check**: $pipLine",
    "",
    "## Offline Evaluation Summary",
    "",
    "| Metric | Value |",
    "|---|---|",
    "| Benchmark total | $benchTotal |",
    "| dev / frozen | $benchDev / $benchFrozen |",
    "| cs / json / native | $benchCs / $benchJson / $benchNative |",
    "| Dataset SHA-256 | ``$benchDataset`` |",
    "",
    "| Holdout dataset | Offline freeze hash |",
    "|---|---|"
) + $holdoutRows + @(
    "",
    "## Release Package Metadata & Whitelist",
    "",
    "- $releaseLine",
    "",
    "## Coverage Boundary",
    "",
    "- **Covered in hosted/headless CI**: dual build (csc + MSBuild) & binary contract parity, Python lock integrity, unit & probe tests, Codex UIA synthetic checks, RapidOCR accuracy (Windows OCR skipped with ``-SkipWinOcr``), AgentLoop / M3 / Benchmark 100, simulated Holdout B/B2/B3, release package whitelist & SHA-256 audit, clean ``dist/`` guard.",
    "- **Requires interactive Windows desktop**: ``test-v2.ps1 -Wpf`` full isolated WPF suite (M4, M5, security gaps, Codex turn 4-set, UI navigation, pin-OCR bridge), Windows built-in OCR language pack, multi-monitor DPI/hotkey/tray manual checks, real login startup, and natural Codex turn samples."
)

$summaryPath = Join-Path $dir 'ci-summary.md'
$content = ($lines -join "`n") + "`n"
[IO.File]::WriteAllText($summaryPath, $content, $utf8NoBom)

if ($env:GITHUB_STEP_SUMMARY) {
    [IO.File]::AppendAllText($env:GITHUB_STEP_SUMMARY, $content, $utf8NoBom)
}
Write-Output "CI summary written: $summaryPath"
