param([switch]$Live)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$batch = [Guid]::NewGuid().ToString('N')
$prefix = 'M3_' + $batch
. "$PSScriptRoot\ArtifactPaths.ps1"
$dir = Join-Path $testRoot "$prefix"
[void][IO.Directory]::CreateDirectory($dir)
$exe = Join-Path $dir 'M3StationHost.exe'
$ready = [Threading.EventWaitHandle]::new($false, 'ManualReset', $prefix + '_ready')
$stop = [Threading.EventWaitHandle]::new($false, 'ManualReset', $prefix + '_stop')
$oldBatch = $env:M3_STATION_BATCH
$helper = $null
try {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $compiler /nologo /target:winexe /codepage:65001 "/out:$exe" (Join-Path $PSScriptRoot 'M3StationHost.cs')
    if ($LASTEXITCODE) { throw 'Station helper compilation failed' }
    $key = $env:SHUANGLING_API_KEY
    try {
        $env:SHUANGLING_API_KEY = $null
        $helper = Start-Process -FilePath $exe -ArgumentList $batch -WindowStyle Hidden -Verb RunAs -PassThru
    } finally { $env:SHUANGLING_API_KEY = $key }
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    while (!$ready.WaitOne(250)) {
        if ($helper.HasExited) { throw "Station helper exited $($helper.ExitCode)" }
        if ([DateTime]::UtcNow -gt $deadline) { throw 'Station startup timeout' }
    }
    $env:M3_STATION_BATCH = $batch
    $suite = Join-Path $PSScriptRoot 'test-agent-loop.ps1'
    $raw = $null
    & $suite -Evaluate -Desktop -Rounds 3 -IsolatedClipboard -DesktopReport ([ref]$raw)
    $code = $LASTEXITCODE
    if ($Live) {
        if ($code -ne 2 -or !$raw) { throw 'Invalid mock run' }
        $mock = Get-Content -LiteralPath $raw -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($mock.mode -ne 'mock' -or !$mock.isolated -or $mock.rows.Count -ne 18 -or
            @($mock.rows | Where-Object { !$_.completed -or !$_.reached }).Count -gt 0) {
            throw 'Mock verification incomplete. Live run not started.'
        }
        & $suite -Evaluate -Desktop -Rounds 3 -IsolatedClipboard -Live
        $code = $LASTEXITCODE
    }
} finally {
    [void]$stop.Set()
    $env:M3_STATION_BATCH = $oldBatch
    $ready.Dispose()
    $stop.Dispose()
    if ($helper) {
        if (!$helper.WaitForExit(10000)) { throw 'Station helper did not exit' }
        Write-Output "Station helper exit $($helper.ExitCode)"
        $helper.Dispose()
    }
    if (Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe }
    Remove-Item -LiteralPath $dir
}
exit $code
