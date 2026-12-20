param([switch]$Live,[string]$Freeze,[ValidateSet('b','b2','b3')][string]$Dataset='b',[guid]$RunId=[guid]::NewGuid())
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
Set-Location $root
$Dataset=$Dataset.ToLowerInvariant()
if ($Live) {throw 'Live evaluation is closed.'}
. "$PSScriptRoot\ArtifactPaths.ps1"
. "$PSScriptRoot\TestBuild.ps1"
$dir=Join-Path $reportRoot "$RunId/holdout-$Dataset"
Write-Output "Holdout reports: $dir"
[void][IO.Directory]::CreateDirectory($dir)
$fixture=Join-Path $testRoot ('multi-test-'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($fixture)
$cases=Join-Path $root "evaluations/holdout-$Dataset.json"
$test=Join-Path $PSScriptRoot 'LiveHoldout.cs'
$mode=if($Live){'live'}else{'offline'}
$ledger=Join-Path $dir "$mode.jsonl"
if ($Live -and ((Test-Path $ledger) -or !$env:SHUANGLING_API_KEY)) {throw 'Live ledger exists or missing process credential'}
try {
    $modules = @(Get-TestSources Agent)
    $inputs=@($modules)+@($cases,$test,$PSCommandPath,'tests/TestBuild.ps1','src/BuildInputs.ps1','python/planner.py','python/task_state.py','python/requirements.txt','tests/score_holdout.py')
    $manifest=foreach ($file in $inputs) {
        (Get-FileHash -LiteralPath $file).Hash+'  '+(Resolve-Path -Relative $file)
    }
    $path=Join-Path $fixture 'manifest.txt'
    $manifest | Set-Content -LiteralPath $path -Encoding utf8
    $hash=(Get-FileHash $path).Hash
    if ($Live -and ($hash -cne $Freeze -or $hash -cne (Get-Content "$dir/offline.ok"))) {throw 'Freeze mismatch'}
    Copy-Item $path "$dir/$mode.manifest"
    $exe=Join-Path $fixture 'Holdout.exe'
    & $compiler @testOptions "/out:$exe" /define:HOLDOUT_TEST @agentRefs @modules $test
    if ($LASTEXITCODE) {throw 'compile failed'}
    & $exe $mode $ledger $cases $hash
    $status=$LASTEXITCODE
    & ./.venv/Scripts/python.exe -X utf8 tests/score_holdout.py $ledger --dataset $Dataset --check
    if ($LASTEXITCODE -or $status) {throw 'Stopped. Check ledger.'}
    if (!$Live) {Set-Content "$dir/offline.ok" $hash}
    Write-Output $hash
} finally {
    if ((Split-Path $fixture -Parent) -eq $testRoot -and (Split-Path $fixture -Leaf) -match '^multi-test-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $fixture -Recurse -Force
    }
}
