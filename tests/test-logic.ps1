param([guid]$RunId = [guid]::NewGuid())
$ErrorActionPreference = 'Stop'
Write-Output "Logic run: $RunId"
& "$PSScriptRoot\test-runtime-paths.ps1"
& "$PSScriptRoot\test-codex-watch.ps1" -RunId $RunId
& "$PSScriptRoot\test-todo.ps1" -RunId $RunId
& "$PSScriptRoot\test-reminders.ps1"
