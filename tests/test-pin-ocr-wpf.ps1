param(
    [string]$Exe = "$PSScriptRoot\..\dist\大肥龙桌宠.exe",
    [string]$DataDirectory
)

$ErrorActionPreference = 'Stop'

function Assert-Case($condition, $message) {
    if (!$condition) { throw $message }
}

$root = Split-Path -Parent $PSScriptRoot
if (!$DataDirectory) {
    Assert-Case (Test-Path -LiteralPath $Exe -PathType Leaf) "Executable not found: $Exe"
    $dist = Join-Path $root 'dist'
    $DataDirectory = Join-Path $dist ('pin-ocr-wpf-' + [Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($DataDirectory)
    try {
        Copy-Item -LiteralPath $Exe -Destination (Join-Path $DataDirectory '大肥龙桌宠.exe')
        $hostExe = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
        & $hostExe -NoProfile -STA -ExecutionPolicy Bypass -File $PSCommandPath -DataDirectory $DataDirectory
        Assert-Case ($LASTEXITCODE -eq 0) "Isolated Pin/OCR WPF regression failed ($LASTEXITCODE)."
    } finally {
        $full = [IO.Path]::GetFullPath($DataDirectory)
        $distFull = [IO.Path]::GetFullPath($dist) + '\'
        if ($full.StartsWith($distFull, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $full)) {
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

    # 3. Create synthetic image with clear Chinese + English text and pin it
    $bmp = New-Object System.Drawing.Bitmap(580, 200, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    try {
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.Clear([System.Drawing.Color]::White)
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
        $font = New-Object System.Drawing.Font('Microsoft YaHei', 28, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
        $enFont = New-Object System.Drawing.Font('Segoe UI', 28, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
        $g.DrawString('霜铃贴图测试', $font, [System.Drawing.Brushes]::Black, 30, 30)
        $g.DrawString('Test 2026', $enFont, [System.Drawing.Brushes]::Black, 30, 102)
        $enFont.Dispose()
        $font.Dispose()
        $g.Dispose()

        $pin = Invoke-Pet 'ShowPinWindow' @($bmp.PSObject.BaseObject, $null, $false)
    } finally {
        $bmp.Dispose()
    }

    Assert-Case ($null -ne $pin -and $pin.IsVisible -and $pin.Topmost) 'Pin window did not open as topmost.'
    Assert-Case ((Field 'pinWindows').Count -eq 1) 'Pin window was not tracked.'
    Invoke-Pet 'RefreshPetMenu' @()
    Assert-Case ($closeAllItem.IsEnabled) 'Close all pins menu should be enabled when a pin window is open.'

    # 4. Toggle topmost & scale
    $pinType = $pin.GetType()
    $pinType.GetMethod('SetPinnedTopmost', $flags).Invoke($pin, @($false))
    Assert-Case (!$pin.Topmost) 'Failed to unpin topmost.'
    $pinType.GetMethod('SetPinnedTopmost', $flags).Invoke($pin, @($true))
    Assert-Case ($pin.Topmost) 'Failed to restore topmost.'

    $wBefore = $pin.Width
    $pinType.GetMethod('SetScale', $flags).Invoke($pin, @([double]1.5))
    Assert-Case ($pin.Width -gt $wBefore) 'Pin window did not scale.'

    # 5. Enter text-selection mode, run real offline Windows OCR, select & extract text
    $ocrTask = $pinType.GetMethod('ToggleTextSelectionAsync', $flags).Invoke($pin, @())
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    while (!$ocrTask.IsCompleted -and [DateTime]::UtcNow -lt $deadline) {
        [void]$app.Dispatcher.Invoke([Windows.Threading.DispatcherPriority]::Background, [Action]{})
        Start-Sleep -Milliseconds 20
    }
    Assert-Case ($ocrTask.IsCompleted) 'Timed out waiting for local OCR task.'
    $ocrTask.GetAwaiter().GetResult()

    $isText = $pinType.GetProperty('IsTextMode', $flags).GetValue($pin, $null)
    $words = $pinType.GetProperty('Words', $flags).GetValue($pin, $null)
    Assert-Case ($isText -and $words.Length -gt 0) 'Pin window OCR produced zero words.'

    $pinType.GetMethod('SelectByImagePoints', $flags).Invoke($pin, @(
        [Windows.Point]::new(10, 10),
        [Windows.Point]::new(560, 190)
    ))
    $selected = $pinType.GetMethod('GetSelectedText', $flags).Invoke($pin, @())
    Assert-Case ($selected.Contains('霜铃') -and $selected.Contains('Test') -and $selected.Contains('2026')) "Unexpected selected OCR text: $selected"

    # Exit text mode
    $exitTask = $pinType.GetMethod('ToggleTextSelectionAsync', $flags).Invoke($pin, @())
    $exitTask.GetAwaiter().GetResult()
    Assert-Case (!($pinType.GetProperty('IsTextMode', $flags).GetValue($pin, $null))) 'Failed to exit text selection mode.'

    # 6. Close all pins cleanly
    Invoke-Pet 'CloseAllPinWindows' @()
    Assert-Case ((Field 'pinWindows').Count -eq 0 -and !$pin.IsVisible) 'CloseAllPinWindows left pin window open.'

    Write-Output 'PASS: Alt+S hotkey flag, 9-item menu + capture submenu, topmost/scale pin window, real offline Windows OCR selection and teardown'
} finally {
    Invoke-Pet 'CloseAllPinWindows' @()
    $pet.Close()
    $app.Shutdown()
}
