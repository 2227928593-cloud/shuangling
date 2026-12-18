param([switch]$Window, [switch]$Soak)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dir = Join-Path $root 'dist\codex-watch-tests'
[void][IO.Directory]::CreateDirectory($dir)
$exe = Join-Path $dir 'CodexWatchTests.exe'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 "/out:$exe" "$root\src\CodexWatch.cs" "$PSScriptRoot\CodexWatchTests.cs"
if ($LASTEXITCODE) { throw 'compile failed' }
& $exe
if ($LASTEXITCODE) { throw 'state tests failed' }
if ($Window -or $Soak) {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $exe = Join-Path $dir 'CodexWatchWindowTests.exe'
    $refs = @('System.Xaml','System.Windows.Forms','System.Drawing','System.Net.Http','System.Web.Extensions',
        'System.Runtime','System.Runtime.WindowsRuntime','System.Runtime.InteropServices.WindowsRuntime',
        'WPF\PresentationCore','WPF\PresentationFramework','WPF\WindowsBase','WPF\UIAutomationClient','WPF\UIAutomationTypes') |
        ForEach-Object { "/reference:$framework\$_.dll" }
    $winmdDir = Join-Path $env:WINDIR 'System32\WinMetadata'
    foreach ($winmd in @('Windows.Foundation.winmd','Windows.Globalization.winmd','Windows.Graphics.winmd','Windows.Media.winmd','Windows.Storage.winmd')) {
        $file = Join-Path $winmdDir $winmd
        if (Test-Path -LiteralPath $file -PathType Leaf) { $refs += "/reference:$file" }
    }
    $files = Get-ChildItem "$root\src" -File -Filter '*.cs' | ForEach-Object FullName
    $assets = Get-ChildItem "$root\assets" -File | Where-Object { $_.Extension -in '.png','.tsv' } |
        ForEach-Object { "/resource:$($_.FullName),$($_.Name)" }
    & "$framework\csc.exe" /nologo /codepage:65001 /main:CodexWatchWindowTests "/out:$exe" @refs @assets @files "$PSScriptRoot\CodexWatchWindowTests.cs"
    if ($LASTEXITCODE) { throw 'window test compile failed' }
    if ($Soak) { & $exe --soak } else { & $exe }
    if ($LASTEXITCODE) { throw 'window test failed' }
}
