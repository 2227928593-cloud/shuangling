param([string]$OutFile, [switch]$MSBuild)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if ($MSBuild) {
    $projectArgs = @()
    $output = Join-Path $root 'artifacts-msbuild-Release\大肥龙桌宠.exe'
    if ($OutFile) {
        $output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutFile)
        if ([IO.Path]::GetExtension($output) -ne '.exe') { throw 'MSBuild requires an .exe output.' }
        $dir = Split-Path -Parent $output
        $name = [IO.Path]::GetFileNameWithoutExtension($output)
        $projectArgs = @("/p:OutputPath=$dir/", "/p:IntermediateOutputPath=$dir/obj/", "/p:AssemblyName=$name")
    }
    $oldTemp, $oldTmp = $env:TEMP, $env:TMP
    try {
        # Framework MSBuild uses the temp path in a format string for cache files.
        if ($env:TEMP -match '[{}]' -or $env:TMP -match '[{}]') {
            $env:TEMP = $env:TMP = [IO.Directory]::CreateDirectory((Join-Path $root 'artifacts\msbuild-temp')).FullName
        }
        & "$framework\MSBuild.exe" (Join-Path $root 'Shuangling.sln') /nologo /v:minimal /p:Configuration=Release @projectArgs | Out-Host
        if ($LASTEXITCODE -or !(Test-Path -LiteralPath $output -PathType Leaf)) { throw "MSBuild failed ($LASTEXITCODE)." }
    } finally {
        $env:TEMP, $env:TMP = $oldTemp, $oldTmp
    }
    Write-Output $output
    return
}
. "$root\src\BuildInputs.ps1"
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw 'The 64-bit .NET Framework 4.x C# compiler is required.'
}

$assets = Join-Path $root 'assets'
if ($OutFile) {
    $output = $OutFile
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $output))
} else {
    $buildDir = Join-Path $root 'artifacts'
    [void][IO.Directory]::CreateDirectory($buildDir)
    $output = Join-Path $buildDir '大肥龙桌宠.exe'
}
$icon = Join-Path $assets '大肥龙.ico'
$names = @('Shuangling', 'wall-right', 'wall-left', 'wall-above', 'wall-below', 'flap', 'seated', 'eat', 'life')
$resources = @(
    foreach ($name in $names) {
        $file = Join-Path $assets "$name.png"
        "/resource:$file,$name.png"
    }
)
$cityIndex = Join-Path $assets 'ChinaCities.tsv'
$resources += "/resource:$cityIndex,ChinaCities.tsv"
$references = @(Get-DesktopReferences)
$sources = @(Get-DesktopSources)
& $compiler /nologo /target:winexe /optimize+ /codepage:65001 "/out:$output" "/win32icon:$icon" @resources @references @sources
if ($LASTEXITCODE -ne 0) { throw "C# compilation failed ($LASTEXITCODE)." }
Write-Output $output
