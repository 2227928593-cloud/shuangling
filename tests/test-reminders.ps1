$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$directory = Join-Path $root ('dist\reminder-tests-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($directory)
try {
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $framework = Split-Path -Parent $csc
    $binary = Join-Path $directory 'reminder-tests.exe'
    $files = @('tests\ReminderTests.cs', 'src\ReminderLedger.cs', 'src\ReminderTime.cs',
               'src\LocalVolume.cs', 'src\LocalFileHandles.cs') | ForEach-Object { Join-Path $root $_ }
    & $csc /nologo /target:exe /codepage:65001 "/out:$binary" "/reference:$framework\System.Web.Extensions.dll" @files
    if ($LASTEXITCODE -ne 0) { throw 'Could not compile the reminder tests.' }
    & $binary $directory
    if ($LASTEXITCODE -ne 0) { throw 'Reminder storage or timing assertions failed.' }
} finally {
    # All fixture directories were created directly below this unique test directory.
    foreach ($fixture in Get-ChildItem -LiteralPath $directory -Directory) {
        Get-ChildItem -LiteralPath $fixture.FullName -File | ForEach-Object { Remove-Item -LiteralPath $_.FullName }
        Remove-Item -LiteralPath $fixture.FullName
    }
    Get-ChildItem -LiteralPath $directory -File | ForEach-Object { Remove-Item -LiteralPath $_.FullName }
    Remove-Item -LiteralPath $directory
}
