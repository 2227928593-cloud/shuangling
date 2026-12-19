param([switch]$SkipWinOcr)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$dir = Join-Path $root ('dist\pin-ocr-tests-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($dir)
try {
    $output = Join-Path $dir 'PinOcrTests.exe'
    $refs = @('System.Xaml.dll','System.Drawing.dll','System.Windows.Forms.dll','System.Web.Extensions.dll','System.Runtime.dll',
        'System.Runtime.WindowsRuntime.dll','System.Runtime.InteropServices.WindowsRuntime.dll',
        'WPF\PresentationCore.dll','WPF\PresentationFramework.dll','WPF\WindowsBase.dll') |
        ForEach-Object { "/reference:$(Join-Path $framework $_)" }
    $winmdDir = Join-Path $env:WINDIR 'System32\WinMetadata'
    foreach ($winmd in @('Windows.Foundation.winmd','Windows.Globalization.winmd','Windows.Graphics.winmd','Windows.Media.winmd','Windows.Storage.winmd')) {
        $file = Join-Path $winmdDir $winmd
        if (Test-Path -LiteralPath $file -PathType Leaf) { $refs += "/reference:$file" }
    }
    $sources = @(
        (Join-Path $root 'src\LocalImageOcr.cs'),
        (Join-Path $root 'src\ScreenCapture.cs'),
        (Join-Path $PSScriptRoot 'PinOcrTests.cs')
    )
    & "$framework\csc.exe" /nologo /target:exe /codepage:65001 "/out:$output" @refs @sources
    if ($LASTEXITCODE -ne 0) { throw 'PinOcrTests compilation failed.' }
    if ($SkipWinOcr) { & $output --skip-win-ocr } else { & $output }
    if ($LASTEXITCODE -ne 0) { throw 'PinOcrTests failed.' }
} finally {
    if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
}
