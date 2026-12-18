param([string]$OutFile)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw 'The 64-bit .NET Framework 4.x C# compiler is required.'
}

$source = Join-Path $root 'src'
$assets = Join-Path $root 'assets'
if ($OutFile) {
    $output = $OutFile
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $output))
} else {
    $dist = Join-Path $root 'dist'
    [void][IO.Directory]::CreateDirectory($dist)
    $output = Join-Path $dist '大肥龙桌宠.exe'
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
$references = @(
    foreach ($dll in @('System.Xaml.dll','System.Windows.Forms.dll','System.Drawing.dll','System.Net.Http.dll',
                      'System.Web.Extensions.dll','System.Runtime.dll','System.Runtime.WindowsRuntime.dll',
                      'System.Runtime.InteropServices.WindowsRuntime.dll',
                      'WPF\PresentationCore.dll','WPF\PresentationFramework.dll','WPF\WindowsBase.dll',
                      'WPF\UIAutomationClient.dll','WPF\UIAutomationTypes.dll')) {
        $file = Join-Path $framework $dll
        "/reference:$file"
    }
)
$winmdDir = Join-Path $env:WINDIR 'System32\WinMetadata'
foreach ($winmd in @('Windows.Foundation.winmd','Windows.Globalization.winmd','Windows.Graphics.winmd','Windows.Media.winmd','Windows.Storage.winmd')) {
    $file = Join-Path $winmdDir $winmd
    if (Test-Path -LiteralPath $file -PathType Leaf) { $references += "/reference:$file" }
}
$sources = @(Get-ChildItem -LiteralPath $source -File -Filter '*.cs' | ForEach-Object FullName)
& $compiler /nologo /target:winexe /optimize+ /codepage:65001 "/out:$output" "/win32icon:$icon" @resources @references @sources
if ($LASTEXITCODE -ne 0) { throw "C# compilation failed ($LASTEXITCODE)." }
Write-Output $output
