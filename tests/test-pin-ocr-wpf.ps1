param(
    [string]$Exe = "$PSScriptRoot\..\artifacts\大肥龙桌宠.exe",
    [string]$DataDirectory
)

$ErrorActionPreference = 'Stop'

function Assert-Case($condition, $message) {
    if (!$condition) { throw $message }
}

$root = Split-Path -Parent $PSScriptRoot
if (!$DataDirectory) {
    Assert-Case (Test-Path -LiteralPath $Exe -PathType Leaf) "Executable not found: $Exe"
    . "$PSScriptRoot\ArtifactPaths.ps1"
    $DataDirectory = Join-Path $testRoot ('pin-ocr-wpf-' + [Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($DataDirectory)
    try {
        Copy-Item -LiteralPath $Exe -Destination (Join-Path $DataDirectory '大肥龙桌宠.exe')
        $hostExe = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
        & $hostExe -NoProfile -STA -ExecutionPolicy Bypass -File $PSCommandPath -DataDirectory $DataDirectory
        Assert-Case ($LASTEXITCODE -eq 0) "Isolated Pin/OCR WPF regression failed ($LASTEXITCODE)."
    } finally {
        $full = [IO.Path]::GetFullPath($DataDirectory)
        $testRootFull = [IO.Path]::GetFullPath($testRoot) + '\'
        if ($full.StartsWith($testRootFull, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $full)) {
            Remove-Item -LiteralPath $full -Recurse -Force
        }
    }
    return
}

Add-Type -AssemblyName PresentationFramework, System.Drawing
$assembly = [Reflection.Assembly]::LoadFrom((Join-Path $DataDirectory '大肥龙桌宠.exe'))
$type = $assembly.GetType('ShuanglingDesktop', $true)
$flags = [Reflection.BindingFlags]'Instance,NonPublic'
$app = New-Object Windows.Application
$app.ShutdownMode = [Windows.ShutdownMode]::OnExplicitShutdown
$pet = [Activator]::CreateInstance($type, $true)
function Field($name) { $type.GetField($name, $flags).GetValue($pet) }
function Invoke-Pet($name, [object[]]$values) { $type.GetMethod($name, $flags).Invoke($pet, $values) }

$pet.Show()
(Field 'timer').Stop()

try {
    # 1. Verify top-level menu stays at 9 items and AI Assistant -> 截图贴图 submenu exists
    Invoke-Pet 'RefreshPetMenu' @()
    $menu = (Field 'picture').ContextMenu
    $topItems = @($menu.Items | Where-Object { $_ -is [Windows.Controls.MenuItem] -and $_.Visibility -eq 'Visible' -and $_.IsEnabled })
    Assert-Case ($topItems.Count -eq 9) "Expected 9 top-level menu items, got $($topItems.Count)."
    $ai = $topItems | Where-Object { $_.Header -eq 'AI 助手' }
    $captureMenu = $ai.Items | Where-Object { $_.Header -eq '截图贴图' }
    $closeAllItem = Field 'closeAllPinsMenu'
    Assert-Case ($null -ne $captureMenu -and $captureMenu.Items.Count -eq 3 -and !$closeAllItem.IsEnabled) 'Missing capture submenu entries or unexpected closeAll state.'

    # 2. Verify Alt+S hotkey flag file toggle
    $offFlag = Join-Path $DataDirectory 'desktop-pet.capture-hotkey-off'
    Invoke-Pet 'SetCaptureHotkeyEnabled' @($false)
    Assert-Case ((Test-Path -LiteralPath $offFlag) -and !(Field 'captureHotkeyEnabled')) 'Disabling capture hotkey did not persist flag.'
    Invoke-Pet 'SetCaptureHotkeyEnabled' @($true)
    Assert-Case (!(Test-Path -LiteralPath $offFlag) -and (Field 'captureHotkeyEnabled')) 'Enabling capture hotkey did not clear flag.'

    # 3. Create synthetic image with mixed Chinese/English + confusable chars and pin it
    $bmp = New-Object System.Drawing.Bitmap(740, 200, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    try {
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.Clear([System.Drawing.Color]::White)
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
        $font = New-Object System.Drawing.Font('Microsoft YaHei', 26, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
        $enFont = New-Object System.Drawing.Font('Segoe UI', 24, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
        $g.DrawString('霜铃 Personal Agent', $font, [System.Drawing.Brushes]::Black, 24, 24)
        $g.DrawString('B8 O0 HelloWorld_2026', $enFont, [System.Drawing.Brushes]::Black, 24, 102)
        $enFont.Dispose()
        $font.Dispose()
        $g.Dispose()

        $pin = Invoke-Pet 'ShowPinWindow' @($bmp.PSObject.BaseObject, $null)
    } finally {
        $bmp.Dispose()
    }

    Assert-Case ($null -ne $pin -and $pin.IsVisible -and $pin.Topmost) 'Pin window did not open as topmost.'
    Assert-Case ((Field 'pinWindows').Count -eq 1) 'Pin window was not tracked.'
    Invoke-Pet 'RefreshPetMenu' @()
    Assert-Case ($closeAllItem.IsEnabled) 'Close all pins menu should be enabled when a pin window is open.'

    $pinType = $pin.GetType()

    # 4. Verify rendering sharpness guarantees: zero overlay buttons, no parent DropShadowEffect on Image, 1px integer border, 1:1 NearestNeighbor
    $overlayBtns = $pinType.GetProperty('OverlayButtonCount', $flags).GetValue($pin, $null)
    Assert-Case ($overlayBtns -eq 0) "Expected 0 overlay buttons in clean pin mode, got $overlayBtns."
    Assert-Case (-not $pinType.GetProperty('HasParentDropShadowOnImage', $flags).GetValue($pin, $null)) 'Image ancestor chain must not contain DropShadowEffect.'
    $borderThickness = $pinType.GetProperty('BorderPixelThickness', $flags).GetValue($pin, $null)
    Assert-Case ($borderThickness.Left -eq 1.0 -and $borderThickness.Top -eq 1.0) "Expected 1px integer border, got $($borderThickness.Left)."
    $scaling1x = $pinType.GetProperty('CurrentBitmapScalingMode', $flags).GetValue($pin, $null)
    Assert-Case ($scaling1x -eq [Windows.Media.BitmapScalingMode]::NearestNeighbor) "Expected NearestNeighbor at 1:1 scale, got $scaling1x."

    # Verify topmost & scale switching to HighQuality and back to NearestNeighbor
    $pinType.GetMethod('SetPinnedTopmost', $flags).Invoke($pin, @($false))
    Assert-Case (!$pin.Topmost) 'Failed to unpin topmost.'
    $pinType.GetMethod('SetPinnedTopmost', $flags).Invoke($pin, @($true))
    Assert-Case ($pin.Topmost) 'Failed to restore topmost.'

    $wBefore = $pin.Width
    $pinType.GetMethod('SetScale', $flags).Invoke($pin, @([double]1.5))
    Assert-Case ($pin.Width -gt $wBefore) 'Pin window did not scale.'
    $scaling15 = $pinType.GetProperty('CurrentBitmapScalingMode', $flags).GetValue($pin, $null)
    Assert-Case ($scaling15 -eq [Windows.Media.BitmapScalingMode]::HighQuality) "Expected HighQuality when scaled, got $scaling15."
    $pinType.GetMethod('SetScale', $flags).Invoke($pin, @([double]1.0))
    $scalingBack = $pinType.GetProperty('CurrentBitmapScalingMode', $flags).GetValue($pin, $null)
    Assert-Case ($scalingBack -eq [Windows.Media.BitmapScalingMode]::NearestNeighbor) "Expected NearestNeighbor after resetting scale, got $scalingBack."

    # 5. Wait for automatic background OCR without toggling any mode switch
    [void]$pinType.GetMethod('EnsureBackgroundOcrStarted', $flags).Invoke($pin, @())
    $ocrTask = $pinType.GetProperty('OcrReadyTask', $flags).GetValue($pin, $null)
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    while (!$ocrTask.IsCompleted -and [DateTime]::UtcNow -lt $deadline) {
        [void]$app.Dispatcher.Invoke([Windows.Threading.DispatcherPriority]::Background, [Action]{})
        Start-Sleep -Milliseconds 25
    }
    Assert-Case ($ocrTask.IsCompleted) 'Timed out waiting for automatic background OCR.'
    $ocrTask.GetAwaiter().GetResult()

    $words = $pinType.GetProperty('Words', $flags).GetValue($pin, $null)
    $engineTag = $pinType.GetProperty('OcrEngineTag', $flags).GetValue($pin, $null)
    Assert-Case ($words.Length -gt 0 -and $engineTag.Contains('rapidocr')) "Expected RapidOCR words, got count=$($words.Length), tag=$engineTag."

    # Unselected state must keep canvas completely clean (0 overlay boxes)
    $overlay = $pinType.GetProperty('SelectionCanvasOverlay', $flags).GetValue($pin, $null)
    Assert-Case ($overlay.Children.Count -eq 0) "Expected clean image with 0 boxes before selection, got $($overlay.Children.Count)."

    # Direct selection without mode switching
    $pinType.GetMethod('SelectByImagePoints', $flags).Invoke($pin, @(
        [Windows.Point]::new(10, 10),
        [Windows.Point]::new(720, 190)
    ))
    Assert-Case ($pinType.GetProperty('HasSelection', $flags).GetValue($pin, $null)) 'Selection flag was not set.'
    Assert-Case ($overlay.Children.Count -gt 0) 'Selected words should render highlight boxes.'

    $selected = $pinType.GetMethod('GetSelectedText', $flags).Invoke($pin, @())
    Assert-Case ($selected.Contains('霜铃') -and $selected.Contains('Personal') -and $selected.Contains('B8') -and $selected.Contains('O0') -and $selected.Contains('HelloWorld_2026')) "Unexpected selected OCR text: $selected"

    # 5b. Verify controlled local bridge: selected text -> chat draft (zero outbound/memory) and todo preview (zero pre-confirm write)
    Assert-Case ($pinType.GetProperty('OverlayButtonCount', $flags).GetValue($pin, $null) -eq 0) 'Overlay buttons must remain 0.'
    $pinType.GetMethod('SelectByImagePoints', $flags).Invoke($pin, @(
        [Windows.Point]::new(10, 10),
        [Windows.Point]::new(720, 190)
    ))
    $chatTask = $pinType.GetMethod('SendTextToChatAsync', $flags).Invoke($pin, @())
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    while (!$chatTask.IsCompleted -and [DateTime]::UtcNow -lt $deadline) {
        [void]$app.Dispatcher.Invoke([Windows.Threading.DispatcherPriority]::Background, [Action]{})
        Start-Sleep -Milliseconds 15
    }
    Assert-Case ($chatTask.IsCompleted -and $chatTask.GetAwaiter().GetResult()) 'SendTextToChatAsync failed.'
    $chatWin = Field 'personalityWindow'
    $chatBox = Field 'chatInput'
    Assert-Case ($null -ne $chatWin -and $chatWin.IsVisible) 'Personality window did not open for chat draft bridge.'
    Assert-Case ($chatBox.Text.Contains('霜铃') -and $chatBox.Text.Contains('HelloWorld_2026')) "Chat input missing bridged text: $($chatBox.Text)"
    Assert-Case ($null -eq (Field 'socialRequest')) 'Chat draft bridge must not start an outbound request.'
    $store = Field 'identities'
    $activeMem = $store.MemoryFor($store.Active.Id)
    Assert-Case ($activeMem.Turns.Count -eq 0 -and $activeMem.Notes.Count -eq 0) 'Chat draft bridge must not persist turns or notes.'

    $chatTask2 = $pinType.GetMethod('SendTextToChatAsync', $flags).Invoke($pin, @())
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    while (!$chatTask2.IsCompleted -and [DateTime]::UtcNow -lt $deadline) {
        [void]$app.Dispatcher.Invoke([Windows.Threading.DispatcherPriority]::Background, [Action]{})
        Start-Sleep -Milliseconds 15
    }
    Assert-Case ($chatTask2.IsCompleted -and $chatTask2.GetAwaiter().GetResult()) 'Second SendTextToChatAsync failed.'
    Assert-Case ($chatBox.Text.Contains("`n") -and ($chatBox.Text.Split([string[]]@("`r`n", "`n"), [StringSplitOptions]::RemoveEmptyEntries).Count -ge 4)) "Second bridge should append on a new line instead of overwriting: $($chatBox.Text)"

    $todosPath = Join-Path $DataDirectory 'todos.json'
    if (Test-Path -LiteralPath $todosPath) { Remove-Item -LiteralPath $todosPath -Force }
    $script:todoBridgeError = $null
    $script:todoBridgeOk = $false
    $script:todoBridgeTask = $null
    $script:todoPreviewVerified = $false
    $todoFrame = New-Object Windows.Threading.DispatcherFrame
    $todoTimer = New-Object Windows.Threading.DispatcherTimer
    $todoTimer.Interval = [TimeSpan]::FromMilliseconds(25)
    $todoDeadline = [DateTime]::UtcNow.AddSeconds(10)
    $todoTimer.Add_Tick({
        try {
            $todoWin = $null
            foreach ($w in $app.Windows) {
                if ($w.Title -eq '确认添加待办' -and $w.IsVisible) { $todoWin = $w; break }
            }
            if ($null -ne $todoWin) {
                $previewBox = $null
                foreach ($child in $todoWin.Content.Children) {
                    if ($child -is [Windows.Controls.TextBox]) { $previewBox = $child; break }
                }
                Assert-Case ($null -ne $previewBox) 'Todo preview textbox not found.'
                Assert-Case (-not $previewBox.Text.Contains("`r") -and -not $previewBox.Text.Contains("`n")) "Todo preview title must be single-line: $($previewBox.Text)"
                Assert-Case ($previewBox.Text.Contains('霜铃') -and $previewBox.Text.Contains('HelloWorld_2026')) "Todo preview missing bridged text: $($previewBox.Text)"
                Assert-Case (!(Test-Path -LiteralPath $todosPath)) 'todos.json must not be created before confirmation.'
                $script:todoPreviewVerified = $true
                $todoWin.Close()
                $todoTimer.Stop()
                $todoFrame.Continue = $false
                return
            }
            if ([DateTime]::UtcNow -ge $todoDeadline) {
                $script:todoBridgeError = 'Timed out waiting for todo preview window.'
                $todoTimer.Stop()
                $todoFrame.Continue = $false
            }
        } catch {
            $script:todoBridgeError = $_.Exception.Message
            $todoTimer.Stop()
            $todoFrame.Continue = $false
        }
    })
    $todoTimer.Start()
    [void]$app.Dispatcher.BeginInvoke([Action]{
        try {
            $script:todoBridgeTask = $pinType.GetMethod('SendTextToTodoAsync', $flags).Invoke($pin, @())
            $script:todoBridgeOk = $true
        } catch {
            $script:todoBridgeError = $_.Exception.Message
            $todoTimer.Stop()
            $todoFrame.Continue = $false
        }
    })
    [Windows.Threading.Dispatcher]::PushFrame($todoFrame)
    $todoTimer.Stop()
    Assert-Case ($null -eq $script:todoBridgeError) "Todo bridge failed: $($script:todoBridgeError)"
    Assert-Case ($script:todoBridgeOk -and $null -ne $script:todoBridgeTask -and $script:todoBridgeTask.IsCompleted -and $script:todoBridgeTask.GetAwaiter().GetResult()) 'SendTextToTodoAsync did not complete cleanly.'
    Assert-Case ($script:todoPreviewVerified) 'Todo preview window was not verified.'
    [void]$app.Dispatcher.Invoke([Windows.Threading.DispatcherPriority]::Background, [Action]{})
    Assert-Case (!(Test-Path -LiteralPath $todosPath)) 'Closing todo preview must not write todos.json.'
    Assert-Case ($null -eq (Field 'socialRequest')) 'Todo bridge must not start an outbound request.'

    # Clear selection returns overlay to clean state
    $pinType.GetMethod('ClearSelection', $flags).Invoke($pin, @())
    Assert-Case (-not $pinType.GetProperty('HasSelection', $flags).GetValue($pin, $null)) 'Selection should be cleared.'
    Assert-Case ($overlay.Children.Count -eq 0) 'Overlay boxes should be cleared after ClearSelection.'

    # 6. Verify initial capture overlay includes '复制全部文字' and copies formatted OCR text directly to clipboard
    $overlayType = $assembly.GetType('ScreenCaptureOverlay', $true)
    $capBmp = New-Object System.Drawing.Bitmap(460, 170, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $capturedCrop = $null
    try {
        $cg = [System.Drawing.Graphics]::FromImage($capBmp)
        $cg.Clear([System.Drawing.Color]::FromArgb(30, 30, 30))
        $cg.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $cg.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
        $cFont = New-Object System.Drawing.Font('Consolas', 16, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
        $cBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(220, 224, 232))
        $cg.DrawString('{', $cFont, $cBrush, 20, 16)
        $cg.DrawString('    "port": 8080', $cFont, $cBrush, 20, 52)
        $cg.DrawString('}', $cFont, $cBrush, 20, 88)
        $cBrush.Dispose()
        $cFont.Dispose()
        $cg.Dispose()

        $bmpCopy = New-Object System.Drawing.Bitmap($capBmp)
        $ctor = $overlayType.GetConstructors([Reflection.BindingFlags]'Instance,Public,NonPublic')[0]
        $overlayWin = $ctor.Invoke(@(
            $bmpCopy.PSObject.BaseObject,
            [System.Drawing.Rectangle]::new(0, 0, 460, 170),
            $null
        ))
        $overlayWin.Width = 460
        $overlayWin.Height = 170
        $overlayWin.Content.Measure([Windows.Size]::new(460, 170))
        $overlayWin.Content.Arrange([Windows.Rect]::new(0, 0, 460, 170))
        $btnLabels = $overlayType.GetProperty('ActionButtonLabels', $flags).GetValue($overlayWin, $null)
        Assert-Case ($btnLabels -contains '复制全部文字' -and $btnLabels.Count -eq 5) "Expected '复制全部文字' in 5 capture overlay buttons, got: $($btnLabels -join ', ')"
        $overlayType.GetMethod('PrepareSelectionForTest', $flags).Invoke($overlayWin, @([Windows.Rect]::new(0, 0, 460, 170)))
        $copyAllBtn = $overlayType.GetMethod('FindActionButtonForTest', $flags).Invoke($overlayWin, @('复制全部文字'))
        Assert-Case ($null -ne $copyAllBtn) "Button '复制全部文字' not found in action bar."
        $copyAllBtn.RaiseEvent((New-Object Windows.RoutedEventArgs([Windows.Controls.Primitives.ButtonBase]::ClickEvent)))
        $lastAct = "$($overlayType.GetProperty('LastAction', $flags).GetValue($overlayWin, $null))"
        $capturedCrop = $overlayType.GetMethod('TakeTestCrop', $flags).Invoke($overlayWin, @())
        Assert-Case ($lastAct -eq 'CopyText' -and $null -ne $capturedCrop) "Overlay CopyText click failed: action=$lastAct"

        try {
            [Windows.Clipboard]::Clear()
        } catch {}
        $copyTask = Invoke-Pet 'CopyCapturedTextAsync' @($capturedCrop)
        $deadline = [DateTime]::UtcNow.AddSeconds(20)
        while (!$copyTask.IsCompleted -and [DateTime]::UtcNow -lt $deadline) {
            [void]$app.Dispatcher.Invoke([Windows.Threading.DispatcherPriority]::Background, [Action]{})
            Start-Sleep -Milliseconds 20
        }
        Assert-Case ($copyTask.IsCompleted -and $copyTask.GetAwaiter().GetResult()) 'CopyCapturedTextAsync did not succeed.'
        $clipText = [Windows.Clipboard]::GetText()
        Assert-Case ($clipText.Contains('{') -and $clipText.Contains('"port": 8080') -and $clipText.Contains('}') -and $clipText.Contains("`n  ")) "Unexpected clipboard OCR text: $clipText"
    } finally {
        if ($null -ne $capturedCrop) { $capturedCrop.Dispose() }
        $capBmp.Dispose()
    }

    # 7. Close all pins cleanly
    Invoke-Pet 'CloseAllPinWindows' @()
    Assert-Case ((Field 'pinWindows').Count -eq 0 -and !$pin.IsVisible) 'CloseAllPinWindows left pin window open.'

    Write-Output "PASS: Lossless 1:1 pin rendering, automatic background RapidOCR ($engineTag), layout-preserving join, initial capture CopyText, mode-free selection, controlled local chat/todo bridge, and teardown"
} finally {
    Invoke-Pet 'CloseAllPinWindows' @()
    $pet.Close()
    $app.Shutdown()
}
