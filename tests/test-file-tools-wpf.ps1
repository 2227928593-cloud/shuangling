param([string]$DataDirectory)
$ErrorActionPreference = 'Stop'
function Assert-Case($condition, $message) { if (!$condition) { throw $message } }

if (!$DataDirectory) {
    $dist = Join-Path (Split-Path -Parent $PSScriptRoot) 'dist'
    $DataDirectory = Join-Path $dist ('file-tools-wpf-' + [Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($DataDirectory)
    try {
        Copy-Item -LiteralPath (Join-Path $dist '大肥龙桌宠.exe') -Destination $DataDirectory
        foreach ($name in @('small', 'large', 'short', 'outside')) {
            [void][IO.Directory]::CreateDirectory((Join-Path $DataDirectory $name))
        }
        for ($i = 0; $i -lt 1600; $i++) {
            [IO.File]::WriteAllText((Join-Path $DataDirectory ('large\many_{0:D4}.txt' -f $i)), 'fixture')
        }
        [IO.File]::WriteAllText((Join-Path $DataDirectory 'outside\secret.txt'), 'OUTSIDE_FILE_MARKER')
        [IO.File]::WriteAllText((Join-Path $DataDirectory 'small\late.txt'), 'LATE_HARDLINK_MARKER')
        [IO.File]::WriteAllText((Join-Path $DataDirectory 'small\visible.txt'), 'VALID_LOCAL_PREVIEW')
        [void][IO.Directory]::CreateDirectory((Join-Path $DataDirectory 'small\level1\level2'))
        [IO.File]::WriteAllText((Join-Path $DataDirectory 'small\level1\level2\nested.txt'), 'fixture')
        [IO.File]::WriteAllText((Join-Path $DataDirectory 'short\deleted.txt'), 'DELETED_ROOT_MARKER')
        [void](New-Item -ItemType Junction -Path (Join-Path $DataDirectory 'small\external') -Target (Join-Path $DataDirectory 'outside'))
        [void](New-Item -ItemType HardLink -Path (Join-Path $DataDirectory 'small\hard.txt') -Target (Join-Path $DataDirectory 'outside\secret.txt'))
        try {
            [void](New-Item -ItemType SymbolicLink -Path (Join-Path $DataDirectory 'small\symbolic.txt') -Target (Join-Path $DataDirectory 'outside\secret.txt'))
        } catch [UnauthorizedAccessException], [ComponentModel.Win32Exception] {
            [Console]::WriteLine('UNVERIFIED: Windows did not permit creating a file symbolic link.')
        }
        $settings = @{ roots = @(
            @{ id = 'small'; name = '小目录'; path = (Join-Path $DataDirectory 'small') },
            @{ id = 'large'; name = '超大目录'; path = (Join-Path $DataDirectory 'large') },
            @{ id = 'short'; name = '可删除目录'; path = (Join-Path $DataDirectory 'short') },
            @{ id = 'outside-link'; name = '非法根'; path = (Join-Path $DataDirectory 'small\external') }
        ) }
        [IO.File]::WriteAllText((Join-Path $DataDirectory 'file-roots.json'), (ConvertTo-Json -Depth 4 -InputObject $settings))
        $hostExe = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
        & $hostExe -NoProfile -STA -ExecutionPolicy Bypass -File $PSCommandPath -DataDirectory $DataDirectory
        Assert-Case ($LASTEXITCODE -eq 0) 'Isolated WPF file regression failed.'
    } finally {
        $root = [IO.Path]::GetFullPath($DataDirectory)
        $distRoot = [IO.Path]::GetFullPath($dist) + '\'
        Assert-Case ($root.StartsWith($distRoot, [StringComparison]::OrdinalIgnoreCase)) 'Test path escaped dist.'
        foreach ($name in @('small\external', 'large')) {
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

public sealed class FileOperationProbe
{
    public readonly ManualResetEventSlim Reached = new ManualResetEventSlim(false);
    public readonly ManualResetEventSlim Release = new ManualResetEventSlim(false);
    public int Bytes;
    public int MaxVisit;
    public int Continued;
    private int pause;
    private int blockedThread;
    public void Arm() { Reached.Reset(); Release.Reset(); Continued = 0; blockedThread = 0; Interlocked.Exchange(ref pause, 1); }
    public void Visit(int count)
    {
        if (count > MaxVisit) MaxVisit = count;
        int thread = Thread.CurrentThread.ManagedThreadId;
        if (count > 10 && thread == blockedThread) Interlocked.Increment(ref Continued);
        if (count == 10 && Interlocked.Exchange(ref pause, 0) == 1)
        {
            blockedThread = thread;
            Reached.Set();
            if (!Release.Wait(6000)) throw new TimeoutException("Fixture enumeration was not released.");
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
$tabs = $owner.Content.Children[1]
$tabs.SelectedIndex = 1
$owner.UpdateLayout()
$chat = $tabs.Items[1].Content.Children[1].Content
$files = Field 'fileTools'
$probe = [FileOperationProbe]::new()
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
        $records[-1].result -eq 'success') 'Operation must complete successfully while its WPF callback is held.'
}
function Bind-Browser {
    $script:browser = Field 'fileBrowser'
    $script:controls = $browser.Content.Children[0]
    $script:picker = $controls.Children[1]
    $script:buttons = $controls.Children[3].Children
    $script:status = $controls.Children[4]
    $script:entries = $browser.Content.Children[1].Children[0]
    $script:content = $browser.Content.Children[1].Children[1]
    $property = [ComponentModel.DependencyPropertyDescriptor]::FromProperty(
        [Windows.Controls.TextBox]::TextProperty, [Windows.Controls.TextBox])
    $property.AddValueChanged($content, [EventHandler]{
        param($sender, $args)
        if ($sender.Text -match 'OUTSIDE_FILE_MARKER|LATE_HARDLINK_MARKER|DELETED_ROOT_MARKER') { $script:leakedText = $true }
    })
}
function Select-Entry($name) {
    $entry = @($entries.Items | Where-Object { $_.Name -ceq $name })[0]
    Assert-Case ($null -ne $entry) "Test entry is missing: $name"
    $entries.SelectedItem = $entry
}

$script:step = 0
$script:exitCode = 1
$script:leakedText = $false
$script:leakedList = $false
$deadline = [DateTime]::UtcNow.AddSeconds(40)
$timer = [Windows.Threading.DispatcherTimer]::new()
$timer.Interval = [TimeSpan]::FromMilliseconds(25)
$timer.add_Tick({
    try {
        Assert-Case ([DateTime]::UtcNow -lt $deadline) "File regression timed out at step $script:step."
        switch ($script:step) {
            0 {
                Send-Question '读取文件 C:\outside.txt'
                Assert-Case (!(Field 'fileBrowser') -and (Field 'taskQueryResult').Text.Contains('本地选择')) 'An appended path opened file tools.'
                Send-Question '读取文件'
                $script:step = 1
            }
            1 {
                if (!(Field 'fileBrowser')) { return }
                Bind-Browser
                Assert-Case ($picker.Items.Count -eq 3 -and $status.Text.Contains('重解析点') -and $picker.SelectedIndex -eq -1) 'Configured junction root must be excluded.'
                $picker.SelectedIndex = 0
                $script:step = 2
            }
            2 {
                if ($entries.Items.Count -eq 0) { return }
                Select-Entry 'external'
                Assert-Case (!$buttons[2].IsEnabled -and !$buttons[3].IsEnabled) 'Junction is navigable or readable.'
                if (Test-Path -LiteralPath (Join-Path $DataDirectory 'small\symbolic.txt')) {
                    Select-Entry 'symbolic.txt'
                    Assert-Case (!$buttons[3].IsEnabled) 'Outside symlink is readable.'
                    [Console]::WriteLine('PASS: real outside symlink is excluded.')
                }
                Select-Entry 'hard.txt'
                Click $buttons[3]
                $script:step = 3
            }
            3 {
                if ($status.Text -eq '正在读取…') { return }
                Assert-Case ($status.Text.Contains('链接数') -and $probe.Bytes -eq 0 -and !$script:leakedText -and $content.Text -eq '') 'Outside hard link leaked bytes or UI content.'
                Click $buttons[1]
                $script:step = 4
            }
            4 {
                if ($entries.Items.Count -eq 0) { return }
                Select-Entry 'late.txt'
                $count = Count-Audit 'read_text_file'
                Click $buttons[3]
                Hold-UntilAudit 'read_text_file' $count
                [void](New-Item -ItemType HardLink -Path (Join-Path $DataDirectory 'outside\late-link.txt') -Target (Join-Path $DataDirectory 'small\late.txt'))
                $script:step = 5
            }
            5 {
                if ($status.Text -eq '正在读取…') { return }
                Assert-Case ($probe.Bytes -gt 0 -and !$script:leakedText -and $content.Text -eq '' -and $status.Text.Contains('重新浏览')) 'Late-added hard link displayed an old result.'
                $probe.Arm()
                $picker.SelectedIndex = 1
                $script:step = 6
            }
            6 {
                if (!$probe.Reached.IsSet) { return }
                $time = [Diagnostics.Stopwatch]::StartNew()
                $picker.SelectedIndex = 0
                Assert-Case ($time.ElapsedMilliseconds -lt 1000 -and $status.Text.Contains('正在列出')) 'WPF could not switch roots while worker was blocked.'
                $probe.Release.Set()
                $script:step = 7
            }
            7 {
                if ($entries.Items.Count -eq 0) { return }
                Assert-Case ($probe.Continued -eq 0 -and $entries.Items.Count -lt 10) 'Cancelled root enumeration continued or replaced the new listing.'
                $picker.SelectedIndex = 1
                $script:step = 8
            }
            8 {
                if ($entries.Items.Count -eq 0) { return }
                Assert-Case ($entries.Items.Count -eq 500 -and $probe.MaxVisit -eq 500 -and $status.Text.Contains('部分条目')) 'Large directory did not stop at 500 with visible notice.'
                $probe.Arm()
                $script:closeCount = Count-Audit 'list_dir'
                Click $buttons[1]
                $script:step = 9
            }
            9 {
                if (!$probe.Reached.IsSet) { return }
                $browser.Close()
                Assert-Case (!(Field 'fileBrowser')) 'WPF could not close during worker enumeration.'
                $probe.Release.Set()
                Send-Question '读取文件'
                $script:step = 10
            }
            10 {
                if (!(Field 'fileBrowser') -or (Count-Audit 'list_dir') -le $script:closeCount) { return }
                Assert-Case ($probe.Continued -eq 0) 'Closing allowed the old worker to enumerate another entry.'
                Bind-Browser
                $property = [ComponentModel.DependencyPropertyDescriptor]::FromProperty(
                    [Windows.Controls.ItemsControl]::ItemsSourceProperty, [Windows.Controls.ListBox])
                $property.AddValueChanged($entries, [EventHandler]{
                    param($sender, $args)
                    if (@($sender.ItemsSource | Where-Object { $_.Name -like 'many_*' }).Count -ne 0) { $script:leakedList = $true }
                })
                $count = Count-Audit 'list_dir'
                $picker.SelectedIndex = 1
                Hold-UntilAudit 'list_dir' $count
                [IO.Directory]::Move((Join-Path $DataDirectory 'large'), (Join-Path $DataDirectory 'large-old'))
                [void](New-Item -ItemType Junction -Path (Join-Path $DataDirectory 'large') -Target (Join-Path $DataDirectory 'outside'))
                $script:step = 11
            }
            11 {
                if ($status.Text -eq '正在列出目录…') { return }
                Assert-Case (!$script:leakedList -and $entries.Items.Count -eq 0 -and $status.Text.Contains('重新浏览')) 'A replaced root displayed old directory names.'
                $picker.SelectedIndex = 2
                $script:step = 12
            }
            12 {
                if ($entries.Items.Count -eq 0) { return }
                Select-Entry 'deleted.txt'
                $script:readCount = Count-Audit 'read_text_file'
                Click $buttons[3]
                Hold-UntilAudit 'read_text_file' $script:readCount
                [IO.File]::Move((Join-Path $DataDirectory 'short\deleted.txt'), (Join-Path $DataDirectory 'retired.txt'))
                [IO.Directory]::Delete((Join-Path $DataDirectory 'short'))
                $script:step = 13
            }
            13 {
                if ($status.Text -eq '正在读取…') { return }
                Assert-Case (!$script:leakedText -and $content.Text -eq '' -and $status.Text.Contains('重新浏览')) 'A removed root displayed stale text.'
                $audit = @(Read-Audit)
                Assert-Case ((Count-Audit 'read_text_file') -eq ($script:readCount + 1) -and
                    @($audit | Where-Object { @($_.PSObject.Properties).Count -ne 6 }).Count -eq 0 -and
                    [IO.File]::ReadAllText($auditPath) -notmatch 'OUTSIDE_FILE_MARKER|DELETED_ROOT_MARKER|secret\.txt|hard\.txt|many_') 'Audit leaked data or added a second execution entry.'
                Send-Question '查看文件夹'
                $script:step = 14
            }
            14 {
                $script:browser = Field 'fileBrowser'
                if (!$browser -or $browser.Title -ne '查看文件夹') { return }
                $script:controls = $browser.Content.Children[0]
                $script:buttons = $controls.Children[3].Children
                $script:entries = $browser.Content.Children[1]
                Assert-Case ($buttons.Count -eq 3) 'List-only entry must not expose a read action.'
                $controls.Children[1].SelectedIndex = 0
                $script:step = 15
            }
            15 {
                if ($entries.Items.Count -eq 0) { return }
                Select-Entry 'level1'
                Click $buttons[2]
                $script:step = 16
            }
            16 {
                if ($entries.Items.Count -eq 0) { return }
                Select-Entry 'level2'
                Click $buttons[2]
                $script:step = 17
            }
            17 {
                if ($entries.Items.Count -eq 0) { return }
                Assert-Case ($entries.Items.Count -eq 1 -and $entries.Items[0].Name -ceq 'nested.txt') 'Listing descended beyond the current level.'
                Click $buttons[0]
                $script:step = 18
            }
            18 {
                if ($entries.Items.Count -eq 0) { return }
                Assert-Case ($entries.Items[0].Name -ceq 'level2') 'Back did not return one level.'
                Click $buttons[0]
                $script:step = 19
            }
            19 {
                if ($entries.Items.Count -eq 0) { return }
                Assert-Case (!$buttons[0].IsEnabled -and @($entries.Items | Where-Object { $_.Name -eq 'level1' }).Count -eq 1) 'Back can leave the approved root.'
                Send-Question '读取文件'
                $script:step = 20
            }
            20 {
                $readerWindow = Field 'fileBrowser'
                if (!$readerWindow -or $readerWindow.Title -ne '读取文件') { return }
                Bind-Browser
                $picker.SelectedIndex = 0
                $script:step = 21
            }
            21 {
                if ($entries.Items.Count -eq 0) { return }
                Select-Entry 'visible.txt'
                Click $buttons[3]
                $script:step = 22
            }
            22 {
                if ($status.Text -eq '正在读取…') { return }
                Assert-Case ($content.Text -ceq 'VALID_LOCAL_PREVIEW') 'A valid selected file must display locally.'
                $count = Count-Audit 'read_text_file'
                Click $buttons[3]
                Hold-UntilAudit 'read_text_file' $count
                $registry = Field 'agentTools'
                [void]$registry.SetEnabled('read_text_file', $false)
                [void]$registry.SetEnabled('read_text_file', $true)
                $script:step = 23
            }
            23 {
                if ($status.Text -eq '正在读取…') { return }
                Assert-Case ($content.Text -eq '' -and $status.Text.Contains('重新浏览')) 'Changed tool version displayed an old response.'
                [Console]::WriteLine('PASS: two-level navigation, local text display, independent list-only mode and display-time tool authorization.')
                [Console]::WriteLine('PASS: real outside hard link, zero bytes and zero visible text; late hard link and expired roots suppress completed results.')
                [Console]::WriteLine('PASS: real junction, 1600-entry WPF directory cap and cancellation when switching roots or closing.')
                $script:exitCode = 0
                $timer.Stop()
                $browser.Close()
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
