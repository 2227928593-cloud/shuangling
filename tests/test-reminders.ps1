$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\ArtifactPaths.ps1"
. "$PSScriptRoot\TestBuild.ps1"
$directory = Join-Path $testRoot ('reminder-tests-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($directory)
try {
    $binary = Join-Path $directory 'reminder-tests.exe'
    $files = @(Get-TestSources Reminders)
    & $compiler @testOptions "/out:$binary" @webRefs @files "$PSScriptRoot\ReminderTests.cs"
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
