# Shared by the desktop build and isolated test compilers.
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'

function Get-DesktopSources {
    Get-ChildItem -LiteralPath $PSScriptRoot -File -Filter '*.cs' | ForEach-Object FullName
    Get-ChildItem -LiteralPath "$PSScriptRoot\Modules" -Recurse -File -Filter '*.cs' | ForEach-Object FullName
}

function Get-DesktopReferences {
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
    $references
}
