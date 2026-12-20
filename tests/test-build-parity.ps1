param(
    [Parameter(Mandatory)][string]$LegacyExe,
    [Parameter(Mandatory)][string]$ProjectExe
)
$ErrorActionPreference = 'Stop'

function Get-BytesSha256Hex([byte[]]$bytes) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        return [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-', '')
    } finally { $sha.Dispose() }
}

function Get-StreamSha256Hex([IO.Stream]$stream) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '')
    } finally { $sha.Dispose() }
}

function Test-AnyCpuWinGuiPe([byte[]]$bytes, [string]$file) {
    if ($bytes.Length -lt 0x40 -or [BitConverter]::ToUInt16($bytes, 0) -ne 0x5A4D) {
        throw "Invalid DOS header: $file"
    }
    $peOffset = [BitConverter]::ToInt32($bytes, 0x3C)
    if ($peOffset -lt 0 -or $peOffset + 24 -gt $bytes.Length -or [BitConverter]::ToUInt32($bytes, $peOffset) -ne 0x00004550) {
        throw "Invalid PE signature: $file"
    }
    $machine = [BitConverter]::ToUInt16($bytes, $peOffset + 4)
    $sectionCount = [BitConverter]::ToUInt16($bytes, $peOffset + 6)
    $optSize = [BitConverter]::ToUInt16($bytes, $peOffset + 20)
    $optOffset = $peOffset + 24
    if ($optOffset + $optSize -gt $bytes.Length -or $optSize -lt 0xE0) {
        throw "Invalid optional header: $file"
    }
    $magic = [BitConverter]::ToUInt16($bytes, $optOffset)
    $subsystem = [BitConverter]::ToUInt16($bytes, $optOffset + 0x44)
    if ($machine -ne 0x014C -or $magic -ne 0x010B -or $subsystem -ne 2) {
        throw "Expected AnyCPU PE32 WindowsGui ($file): machine=0x$($machine.ToString('X4')) magic=0x$($magic.ToString('X4')) subsystem=$subsystem"
    }
    $cliRva = [BitConverter]::ToUInt32($bytes, $optOffset + 0x60 + 14 * 8)
    $cliSize = [BitConverter]::ToUInt32($bytes, $optOffset + 0x60 + 14 * 8 + 4)
    if ($cliRva -eq 0 -or $cliSize -lt 20) {
        throw "Missing CLI header: $file"
    }
    $sectionOffset = $optOffset + $optSize
    $cliFileOffset = -1
    for ($i = 0; $i -lt $sectionCount; $i++) {
        $sec = $sectionOffset + $i * 40
        if ($sec + 40 -gt $bytes.Length) { break }
        $virtualSize = [BitConverter]::ToUInt32($bytes, $sec + 8)
        $virtualAddr = [BitConverter]::ToUInt32($bytes, $sec + 12)
        $rawSize = [BitConverter]::ToUInt32($bytes, $sec + 16)
        $rawPtr = [BitConverter]::ToUInt32($bytes, $sec + 20)
        $span = [Math]::Max($virtualSize, $rawSize)
        if ($cliRva -ge $virtualAddr -and $cliRva -lt ($virtualAddr + $span)) {
            $cliFileOffset = $rawPtr + ($cliRva - $virtualAddr)
            break
        }
    }
    if ($cliFileOffset -lt 0 -or $cliFileOffset + 20 -gt $bytes.Length) {
        throw "Unable to locate CLI header in sections: $file"
    }
    $corFlags = [BitConverter]::ToUInt32($bytes, $cliFileOffset + 16)
    if ($corFlags -ne 1) {
        throw "Expected ILOnly AnyCPU without Prefer32Bit ($file): corFlags=0x$($corFlags.ToString('X8'))"
    }
}

function Read-BuildContract([string]$path) {
    $file = (Resolve-Path -LiteralPath $path).ProviderPath
    $bytes = [IO.File]::ReadAllBytes($file)
    Test-AnyCpuWinGuiPe $bytes $file

    Add-Type -AssemblyName System.Drawing
    $assembly = [Reflection.Assembly]::Load($bytes)
    if ($assembly.GetType('LiveHoldout')) { throw "Unexpected holdout test code: $file" }
    $main = $assembly.EntryPoint
    if ($main.DeclaringType.FullName -ne 'ShuanglingDesktop' -or $main.Name -ne 'Main' -or
        'System.STAThreadAttribute' -notin $main.CustomAttributes.AttributeType.FullName) {
        throw "Unexpected application entry point: $file"
    }
    $icon = [Drawing.Icon]::ExtractAssociatedIcon($file)
    $bmp = $icon.ToBitmap()
    try {
        $pixels = New-Object byte[] ($bmp.Width * $bmp.Height * 4)
        $idx = 0
        $nonZero = 0
        for ($y = 0; $y -lt $bmp.Height; $y++) {
            for ($x = 0; $x -lt $bmp.Width; $x++) {
                $c = $bmp.GetPixel($x, $y)
                $pixels[$idx++] = $c.A
                $pixels[$idx++] = $c.R
                $pixels[$idx++] = $c.G
                $pixels[$idx++] = $c.B
                if ($c.A -ne 0) { $nonZero++ }
            }
        }
        if ($nonZero -eq 0) { throw "Empty extracted icon: $file" }
        'Icon ' + (Get-BytesSha256Hex $pixels)
    } finally { $bmp.Dispose(); $icon.Dispose() }

    $assembly.GetReferencedAssemblies() | ForEach-Object { 'Reference ' + $_.FullName }
    $resources = $assembly.GetManifestResourceNames()
    if ($resources.Count -ne 10) { throw "Expected ten embedded resources: $file" }
    foreach ($name in $resources) {
        $stream = $assembly.GetManifestResourceStream($name)
        try { $hash = Get-StreamSha256Hex $stream }
        finally { $stream.Dispose() }
        $asset = Join-Path $PSScriptRoot "..\assets\$name"
        if ($hash -ne (Get-FileHash -LiteralPath $asset -Algorithm SHA256).Hash) { throw "Asset mismatch: $name" }
        "Resource $name $hash"
    }
}

if ((Resolve-Path -LiteralPath $LegacyExe).ProviderPath -eq (Resolve-Path -LiteralPath $ProjectExe).ProviderPath) {
    throw 'Supply two different builds.'
}
$legacy = Read-BuildContract $LegacyExe
$project = Read-BuildContract $ProjectExe
$diff = Compare-Object $legacy $project -CaseSensitive
if ($diff) {
    $summary = ($diff | ForEach-Object { "$($_.SideIndicator) $($_.InputObject)" }) -join ' ; '
    throw "Build differences: $summary"
}
$legacy
'PASS AnyCPU WinExe, STA entry, references, icon and embedded assets'
