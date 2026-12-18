param([switch]$Live,[string]$Freeze,[ValidateSet('b','b2','b3')][string]$Dataset='b')
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
Set-Location $root
$framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$Dataset=$Dataset.ToLowerInvariant()
if ($Live) {throw 'Live evaluation is closed.'}
$dir=Join-Path $root "dist/holdout-$Dataset"
[void][IO.Directory]::CreateDirectory($dir)
$fixture=Join-Path $root ('multi-test-'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($fixture)
$cases=Join-Path $root "evaluations/holdout-$Dataset.json"
$test=Join-Path $PSScriptRoot 'LiveHoldout.cs'
$mode=if($Live){'live'}else{'offline'}
$ledger=Join-Path $dir "$mode.jsonl"
if ($Live -and ((Test-Path $ledger) -or !$env:SHUANGLING_API_KEY)) {throw 'Live ledger exists or missing process credential'}
try {
    $modules = @(
    'AppWindowSwitch.cs',
    'AppWindowMaximize.cs',
    'DesktopPerception.cs',
    'DesktopActions.cs',
    'DesktopExtendedActions.cs',
    'DesktopFileActions.cs',
    'DesktopMediaActions.cs',
    'DesktopProcessActions.cs',
    'DesktopWebActions.cs',
    'AgentScheduler.cs',
    'AgentWorkflows.cs',
    'AgentLoop.cs',
    'TaskVerification.cs',
    'AgentRuntime.cs',
    'PythonPlanner.cs',
    'AutonomousWatcher.cs',
    'PersonalityStore.cs',
    'PersonaMemory.cs',
    'PetEmotion.cs',
    'OutboundPolicy.cs',
    'PersonaModel.cs',
    'AgentTools.cs',
    'AgentAudit.cs',
    'ToolApproval.cs',
    'TodoStore.cs',
    'LaunchPresets.cs',
    'LocalVolume.cs',
    'LocalFileHandles.cs',
    'FileRoots.cs',
    'FileTools.cs'
) | ForEach-Object { Join-Path $root "src\$_" }
$refs = @(
    "$framework\System.Drawing.dll",
    "$framework\System.Windows.Forms.dll",
    "$framework\System.Net.Http.dll",
    "$framework\System.Web.Extensions.dll",
    "$framework\WPF\WindowsBase.dll",
    "$framework\WPF\UIAutomationClient.dll",
    "$framework\WPF\UIAutomationTypes.dll"
) | ForEach-Object { "/reference:$_" }

    $inputs=@($modules)+@($cases,$test,$PSCommandPath,'python/planner.py','python/task_state.py','python/requirements.txt','tests/score_holdout.py')
    $manifest=foreach ($file in $inputs) {
        (Get-FileHash -LiteralPath $file).Hash+'  '+(Resolve-Path -Relative $file)
    }
    $path=Join-Path $fixture 'manifest.txt'
    $manifest | Set-Content -LiteralPath $path -Encoding utf8
    $hash=(Get-FileHash $path).Hash
    if ($Live -and ($hash -cne $Freeze -or $hash -cne (Get-Content "$dir/offline.ok"))) {throw 'Freeze mismatch'}
    Copy-Item $path "$dir/$mode.manifest"
    # Instrument only a disposable copy. Keep production HTTP policy and authentication.
    $model=Join-Path $root 'src/PersonaModel.cs'
    $src=[IO.File]::ReadAllText($model)
    $before='var raw = await OutboundPolicy.Send(client, use, version, target, payload,'
    $after='if (usage != null)'
    foreach($marker in @($before,$after)) {
        if ([regex]::Matches($src,[regex]::Escape($marker)).Count -ne 1) {throw 'Meter location changed'}
    }
    $src=$src.Replace($before,'payload = LiveHoldout.Reserve(use,target,payload); '+$before).Replace($after,'LiveHoldout.Meter(raw); '+$after)
    $copy=Join-Path $fixture 'PersonaModel.cs'
    [IO.File]::WriteAllText($copy,$src)
    $modules=@($modules | Where-Object { [IO.Path]::GetFileName($_) -ne 'PersonaModel.cs' })+@($copy)
    $exe=Join-Path $fixture 'Holdout.exe'
    & "$framework\csc.exe" /nologo /target:exe /codepage:65001 "/out:$exe" @refs @modules $test
    if ($LASTEXITCODE) {throw 'compile failed'}
    & $exe $mode $ledger $cases $hash
    $status=$LASTEXITCODE
    & ./.venv/Scripts/python.exe -X utf8 tests/score_holdout.py $ledger --dataset $Dataset --check
    if ($LASTEXITCODE -or $status) {throw 'Stopped. Check ledger.'}
    if (!$Live) {Set-Content "$dir/offline.ok" $hash}
    Write-Output $hash
} finally {
    if ((Split-Path $fixture -Parent) -eq $root -and (Split-Path $fixture -Leaf) -match '^multi-test-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $fixture -Recurse -Force
    }
}
