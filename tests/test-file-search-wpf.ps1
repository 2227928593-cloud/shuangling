param([string]$DataDirectory, [string]$Exe = "$PSScriptRoot\..\artifacts\大肥龙桌宠.exe")
$ErrorActionPreference = 'Stop'
function Assert-Case($condition, $message) { if (!$condition) { throw $message } }

if (!$DataDirectory) {
    . "$PSScriptRoot\ArtifactPaths.ps1"
    $DataDirectory = Join-Path $testRoot ('file-search-wpf-' + [Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($DataDirectory)
    try {
        Copy-Item -LiteralPath $Exe -Destination (Join-Path $DataDirectory '大肥龙桌宠.exe')
        foreach ($name in @('small', 'large', 'swap', 'outside')) {
            [void][IO.Directory]::CreateDirectory((Join-Path $DataDirectory $name))
        }
        [IO.File]::WriteAllText((Join-Path $DataDirectory 'outside\secret.txt'), 'SEARCH_HIT_TOKEN OUTSIDE_SEARCH_MARKER')
        [IO.File]::WriteAllText((Join-Path $DataDirectory 'small\notes.md'), "第一行\n第二行命中 SEARCH_HIT_TOKEN 内容\n", [Text.UTF8Encoding]::new($true))
        [void][IO.Directory]::CreateDirectory((Join-Path $DataDirectory 'small\sub'))
        [IO.File]::WriteAllText((Join-Path $DataDirectory 'small\sub\deep.txt'), "DEEP_PREVIEW_BODY SEARCH_HIT_TOKEN\n", [Text.UTF8Encoding]::new($false))
        [IO.File]::WriteAllText((Join-Path $DataDirectory 'small\oversize.txt'), ('SEARCH_HIT_TOKEN ' + ('x' * 1048600)), [Text.UTF8Encoding]::new($false))
        [IO.File]::WriteAllBytes((Join-Path $DataDirectory 'small\binary.txt'), [byte[]]@(0x25,0x50,0x44,0x46,0x2d,0x31,0x2e,0x37,0x0a,0x53,0x45,0x41,0x52,0x43,0x48))
        [IO.File]::WriteAllText((Join-Path $DataDirectory 'swap\target.txt'), 'SWAP_ROOT_MARKER SEARCH_HIT_TOKEN', [Text.UTF8Encoding]::new($false))
        for ($i = 0; $i -lt 500; $i++) {
            [IO.File]::WriteAllText((Join-Path $DataDirectory ('large\doc_{0:D4}.txt' -f $i)), "filler $i")
        }
        [void](New-Item -ItemType Junction -Path (Join-Path $DataDirectory 'small\external') -Target (Join-Path $DataDirectory 'outside'))
        [void](New-Item -ItemType HardLink -Path (Join-Path $DataDirectory 'small\hard.txt') -Target (Join-Path $DataDirectory 'outside\secret.txt'))
        try {
            [void](New-Item -ItemType SymbolicLink -Path (Join-Path $DataDirectory 'small\symbolic.txt') -Target (Join-Path $DataDirectory 'outside\secret.txt'))
        } catch [UnauthorizedAccessException], [ComponentModel.Win32Exception] {
            [Console]::WriteLine('UNVERIFIED: Windows did not permit creating a file symbolic link.')
        }
        $settings = @{ roots = @(
            @{ id = 'small'; name = '小搜索目录'; path = (Join-Path $DataDirectory 'small') },
            @{ id = 'large'; name = '大搜索目录'; path = (Join-Path $DataDirectory 'large') },
            @{ id = 'swap'; name = '可替换目录'; path = (Join-Path $DataDirectory 'swap') },
            @{ id = 'outside-link'; name = '非法根'; path = (Join-Path $DataDirectory 'small\external') }
        ) }
        [IO.File]::WriteAllText((Join-Path $DataDirectory 'file-roots.json'), (ConvertTo-Json -Depth 4 -InputObject $settings), [Text.UTF8Encoding]::new($false))
        $hostExe = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
        & $hostExe -NoProfile -STA -ExecutionPolicy Bypass -File $PSCommandPath -DataDirectory $DataDirectory
        Assert-Case ($LASTEXITCODE -eq 0) 'Isolated WPF file search regression failed.'
    } finally {
        $root = [IO.Path]::GetFullPath($DataDirectory)
        $testRootFull = [IO.Path]::GetFullPath($testRoot) + '\'
        Assert-Case ($root.StartsWith($testRootFull, [StringComparison]::OrdinalIgnoreCase)) 'Test path escaped artifacts/tests.'
        foreach ($name in @('small\external', 'swap')) {
            $link = Join-Path $root $name
            if ((Test-Path -LiteralPath $link) -and ([IO.File]::GetAttributes($link) -band [IO.FileAttributes]::ReparsePoint)) {
                [IO.Directory]::Delete($link)
            }
        }
        $fileLink = Join-Path $root 'small\symbolic.txt'
        if (Test-Path -LiteralPath $fileLink) { [IO.File]::Delete($fileLink) }
        Remove-Item -LiteralPath $root -Recurse -Force
    }
    return
}

Add-Type -AssemblyName PresentationFramework
Add-Type -TypeDefinition @'
using System;
using System.Threading;

public sealed class FileSearchProbe
{
    public readonly ManualResetEventSlim Reached = new ManualResetEventSlim(false);
    public readonly ManualResetEventSlim Release = new ManualResetEventSlim(false);
    public int Bytes;
    public int Continued;
    private int pause;
    private int blockedThread;
    public void Arm() { Reached.Reset(); Release.Reset(); Continued = 0; blockedThread = 0; Interlocked.Exchange(ref pause, 1); }
    public void Visit(int count)
    {
        int thread = Thread.CurrentThread.ManagedThreadId;
        if (count > 10 && thread == blockedThread) Interlocked.Increment(ref Continued);
        if (count == 10 && Interlocked.Exchange(ref pause, 0) == 1)
        {
            blockedThread = thread;
            Reached.Set();
            if (!Release.Wait(6000)) throw new TimeoutException("Fixture search enumeration was not released.");
        }
    }
    public void Read(int size) { Interlocked.Add(ref Bytes, size); }
}
'@
$assembly = [Reflection.Assembly]::LoadFrom((Join-Path $DataDirectory '大肥龙桌宠.exe'))
$type = $assembly.GetType('ShuanglingDesktop', $true)
$flags = [Reflection.BindingFlags]'Instance,NonPublic'
$app = New-Object Windows.Application
$app.ShutdownMode = [Windows.ShutdownMode]::OnExplicitShutdown
$pet = [Activator]::CreateInstance($type, $true)
function Field($name) { $type.GetField($name, $flags).GetValue($pet) }
function Click($button) { $button.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent)) }
function Send-Question($text) {
    $entry = $chat.Children | Where-Object { [Windows.Automation.AutomationProperties]::GetName($_) -eq '输入消息或指令' }
    $entry.Text = $text
    Click ($chat.Children.Children | Where-Object { $_.Content -eq '发送' })
}

$pet.Show()
(Field 'timer').Stop()
[void]$type.GetMethod('OpenPersonality', $flags).Invoke($pet, @())
$owner = Field 'personalityWindow'
$owner.UpdateLayout()
$chat = Field 'chatPanel'
$files = Field 'fileTools'
$probe = [FileSearchProbe]::new()
foreach ($pair in @(@('visited', 'Visit'), @('readBytes', 'Read'))) {
    $files.GetType().GetField($pair[0], $flags).SetValue($files,
        [Delegate]::CreateDelegate([Action[int]], $probe, [string]$pair[1]))
}
$auditPath = Join-Path $DataDirectory 'agent-audit.log'
function Read-Audit {
    if (![IO.File]::Exists($auditPath)) { return }
    try { $stream = [IO.File]::Open($auditPath, 'Open', 'Read', 'ReadWrite') }
    catch [IO.IOException] { return }
    $reader = [IO.StreamReader]::new($stream)
    try { $lines = $reader.ReadToEnd().Split("`n") }
    finally { $reader.Dispose() }
    for ($i = 0; $i -lt $lines.Count - 1; $i++) { ConvertFrom-Json -InputObject $lines[$i] }
}
function Count-Audit($tool) { @(Read-Audit | Where-Object { $_.tool -eq $tool }).Count }
function Hold-UntilAudit($tool, $before) {
    $until = [DateTime]::UtcNow.AddSeconds(5)
    do {
        $records = @(Read-Audit | Where-Object { $_.tool -eq $tool })
        if ($records.Count -gt $before) { break }
        Start-Sleep -Milliseconds 15
    } while ([DateTime]::UtcNow -lt $until)
    Assert-Case ($records.Count -eq ($before + 1) -and $records[-1].decision -eq 'approved_local_intent' -and
        $records[-1].result -eq 'success') "Operation $tool must complete successfully while its WPF callback is held."
}
function Bind-Search {
    $script:searchWin = Field 'fileSearchWindow'
    $script:controls = $searchWin.Content.Children[0]
    $script:picker = $controls.Children[1]
    $script:queryRow = $controls.Children[3]
    $script:caseBox = $queryRow.Children[0]
    $script:queryBox = $queryRow.Children[1]
    $script:buttons = $controls.Children[4].Children
    $script:status = $controls.Children[5]
    $script:matches = $searchWin.Content.Children[1].Children[0]
    $script:preview = $searchWin.Content.Children[1].Children[1]
    $previewProp = [ComponentModel.DependencyPropertyDescriptor]::FromProperty(
        [Windows.Controls.TextBox]::TextProperty, [Windows.Controls.TextBox])
    $previewProp.AddValueChanged($preview, [EventHandler]{
        param($sender, $args)
        if ($sender.Text -match 'OUTSIDE_SEARCH_MARKER|SWAP_ROOT_MARKER') { $script:leakedText = $true }
    })
    $itemsProp = [ComponentModel.DependencyPropertyDescriptor]::FromProperty(
        [Windows.Controls.ItemsControl]::ItemsSourceProperty, [Windows.Controls.ListBox])
    $itemsProp.AddValueChanged($matches, [EventHandler]{
        param($sender, $args)
        if ($null -ne $sender.ItemsSource) {
            foreach ($item in $sender.ItemsSource) {
                if ($item.Label -match 'OUTSIDE_SEARCH_MARKER|SWAP_ROOT_MARKER|secret\.txt|hard\.txt|symbolic\.txt') {
                    $script:leakedMatch = $true
                }
            }
        }
    })
}

$script:step = 0
$script:exitCode = 1
$script:leakedText = $false
$script:leakedMatch = $false
$deadline = [DateTime]::UtcNow.AddSeconds(45)
$timer = [Windows.Threading.DispatcherTimer]::new()
$timer.Interval = [TimeSpan]::FromMilliseconds(25)
$timer.add_Tick({
    try {
        Assert-Case ([DateTime]::UtcNow -lt $deadline) "File search regression timed out at step $script:step."
        switch ($script:step) {
            0 {
                # FS-09: appended query/path must be blocked locally without opening window
                Send-Question '搜索文件 OUTSIDE_SEARCH_MARKER'
                Assert-Case (!(Field 'fileSearchWindow') -and (Field 'taskQueryResult').Text.Contains('本地选择')) 'An appended query opened file search.'
                Send-Question '搜索文件'
                $script:step = 1
            }
            1 {
                if (!(Field 'fileSearchWindow')) { return }
                Bind-Search
                Assert-Case ($picker.Items.Count -eq 3 -and $status.Text.Contains('重解析点') -and $picker.SelectedIndex -eq -1) 'Configured junction root must be excluded.'
                $picker.SelectedIndex = 0
                $queryBox.Text = 'SEARCH_HIT_TOKEN'
                Click $buttons[0]
                $script:step = 2
            }
            2 {
                if ($status.Text -eq '正在搜索…') { return }
                # FS-10: junction, hard link, symlink, oversize, binary excluded; only notes.md and sub\deep.txt hit
                Assert-Case ($matches.Items.Count -eq 2 -and !$script:leakedMatch -and !$script:leakedText) "Expected 2 safe matches, got $($matches.Items.Count) (status=$($status.Text))"
                $paths = @($matches.Items | ForEach-Object { $_.RelativePath })
                Assert-Case (($paths -contains 'notes.md') -and ($paths -contains 'sub\deep.txt')) "Unexpected match paths: $($paths -join ', ')"
                $deepItem = @($matches.Items | Where-Object { $_.RelativePath -eq 'sub\deep.txt' })[0]
                $matches.SelectedItem = $deepItem
                Click $buttons[2]
                $script:step = 3
            }
            3 {
                if ($status.Text -eq '正在读取预览…') { return }
                # FS-11: preview works through read_text_file
                Assert-Case ($preview.Text.Contains('DEEP_PREVIEW_BODY') -and !$script:leakedText) 'Selected match preview failed.'
                $registry = Field 'agentTools'
                [void]$registry.SetEnabled('read_text_file', $false)
                Click $buttons[2]
                $script:step = 4
            }
            4 {
                if ($status.Text -eq '正在读取预览…') { return }
                # FS-11: disabling read_text_file blocks preview while search remains functional
                Assert-Case ($preview.Text -eq '' -and $status.Text -ne '') 'Disabled read_text_file still displayed preview.'
                $registry = Field 'agentTools'
                [void]$registry.SetEnabled('read_text_file', $true)
                # FS-12: cancel during blocked search
                $probe.Arm()
                $picker.SelectedIndex = 1
                $queryBox.Text = 'filler'
                Click $buttons[0]
                $script:step = 5
            }
            5 {
                if (!$probe.Reached.IsSet) { return }
                $sw = [Diagnostics.Stopwatch]::StartNew()
                Click $buttons[1]
                Assert-Case ($sw.ElapsedMilliseconds -lt 1000 -and $status.Text.Contains('已取消')) 'Cancel button blocked or did not update status.'
                $probe.Release.Set()
                $script:step = 6
            }
            6 {
                # FS-12: switch root and close window while worker is blocked
                $probe.Arm()
                $script:closeCount = Count-Audit 'search_text_files'
                Click $buttons[0]
                $script:step = 7
            }
            7 {
                if (!$probe.Reached.IsSet) { return }
                Assert-Case ($probe.Continued -eq 0) 'Cancelled search continued enumerating.'
                $searchWin.Close()
                Assert-Case (!(Field 'fileSearchWindow')) 'Search window could not close during worker execution.'
                $probe.Release.Set()
                Send-Question '搜索文件'
                $script:step = 8
            }
            8 {
                if (!(Field 'fileSearchWindow') -or (Count-Audit 'search_text_files') -le $script:closeCount) { return }
                Assert-Case ($probe.Continued -eq 0) 'Closing allowed old search worker to continue.'
                Bind-Search
                # FS-13: root replaced by junction after search completes before WPF callback publishes
                $picker.SelectedIndex = 2
                $queryBox.Text = 'SEARCH_HIT_TOKEN'
                $count = Count-Audit 'search_text_files'
                Click $buttons[0]
                Hold-UntilAudit 'search_text_files' $count
                [IO.Directory]::Move((Join-Path $DataDirectory 'swap'), (Join-Path $DataDirectory 'swap-old'))
                [void](New-Item -ItemType Junction -Path (Join-Path $DataDirectory 'swap') -Target (Join-Path $DataDirectory 'outside'))
                $script:step = 9
            }
            9 {
                if ($status.Text -eq '正在搜索…') { return }
                Assert-Case (!$script:leakedMatch -and $matches.Items.Count -eq 0 -and $status.Text.Contains('重新搜索')) 'Replaced root displayed stale search results.'
                # FS-13: toggling search_text_files enable version before display suppresses result
                $picker.SelectedIndex = 0
                $queryBox.Text = 'SEARCH_HIT_TOKEN'
                $count = Count-Audit 'search_text_files'
                Click $buttons[0]
                Hold-UntilAudit 'search_text_files' $count
                $registry = Field 'agentTools'
                [void]$registry.SetEnabled('search_text_files', $false)
                [void]$registry.SetEnabled('search_text_files', $true)
                $script:step = 10
            }
            10 {
                if ($status.Text -eq '正在搜索…') { return }
                Assert-Case ($matches.Items.Count -eq 0 -and $status.Text.Contains('重新搜索')) 'Changed tool version displayed stale search results.'
                # FS-14: strict 6-field anonymous audit log
                $audit = @(Read-Audit)
                Assert-Case ((Count-Audit 'search_text_files') -ge 4 -and (Count-Audit 'read_text_file') -ge 1 -and
                    @($audit | Where-Object { @($_.PSObject.Properties).Count -ne 6 }).Count -eq 0 -and
                    [IO.File]::ReadAllText($auditPath) -notmatch 'SEARCH_HIT_TOKEN|OUTSIDE_SEARCH_MARKER|DEEP_PREVIEW_BODY|SWAP_ROOT_MARKER|secret\.txt|hard\.txt|notes\.md') 'Audit leaked search data or broke 6-field contract.'
                [Console]::WriteLine('PASS: file search intent guard, junction/hardlink exclusion, preview read_text_file gate, cancel/close safety, publish suppression and 6-field audit.')
                $script:exitCode = 0
                $timer.Stop()
                $searchWin.Close()
                $owner.Close()
                $pet.Close()
                $app.Shutdown()
            }
        }
    } catch {
        $probe.Release.Set()
        [Console]::Error.WriteLine($_.ToString())
        $timer.Stop()
        $app.Shutdown()
    }
})
$timer.Start()
[void]$app.Run()
exit $script:exitCode
