#requires -Version 7.2
param(
    [Parameter(Mandatory)][string]$LegacyExe,
    [Parameter(Mandatory)][string]$ProjectExe
)
$ErrorActionPreference = 'Stop'

function Read-BuildContract([string]$path) {
    $file = (Resolve-Path -LiteralPath $path).ProviderPath
    $stream = [IO.File]::OpenRead($file)
    $reader = [Reflection.PortableExecutable.PEReader]::new($stream)
    try {
        $headers = $reader.PEHeaders
        if ($headers.PEHeader.Subsystem -ne 'WindowsGui' -or
            $headers.CoffHeader.Machine -ne 'I386' -or $headers.CorHeader.Flags -ne 'ILOnly') {
            throw "Expected AnyCPU GUI without Prefer32Bit: $file"
        }
    } finally { $reader.Dispose() }

    $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($file))
    if ($assembly.GetType('LiveHoldout')) { throw "Unexpected holdout test code: $file" }
    $main = $assembly.EntryPoint
    if ($main.DeclaringType.FullName -ne 'ShuanglingDesktop' -or $main.Name -ne 'Main' -or
        'System.STAThreadAttribute' -notin $main.CustomAttributes.AttributeType.FullName) {
        throw "Unexpected application entry point: $file"
    }
    $icon = [Drawing.Icon]::ExtractAssociatedIcon($file)
    $buffer = [IO.MemoryStream]::new()
    try {
        $icon.Save($buffer)
        'Icon ' + [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($buffer.ToArray()))
    } finally { $buffer.Dispose(); $icon.Dispose() }

    $assembly.GetReferencedAssemblies() | ForEach-Object { 'Reference ' + $_.FullName }
    $resources = $assembly.GetManifestResourceNames()
    if ($resources.Count -ne 10) { throw "Expected ten embedded resources: $file" }
    foreach ($name in $resources) {
        $stream = $assembly.GetManifestResourceStream($name)
        try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
        finally { $stream.Dispose() }
        $asset = Join-Path $PSScriptRoot "..\assets\$name"
        if ($hash -ne (Get-FileHash -LiteralPath $asset).Hash) { throw "Asset mismatch: $name" }
        "Resource $name $hash"
    }
}

if ((Resolve-Path -LiteralPath $LegacyExe).ProviderPath -eq (Resolve-Path -LiteralPath $ProjectExe).ProviderPath) {
    throw 'Supply two different builds.'
}
$legacy = Read-BuildContract $LegacyExe
$project = Read-BuildContract $ProjectExe
$diff = Compare-Object $legacy $project -CaseSensitive
if ($diff) { throw "Build differences: $($diff | Out-String)" }
$legacy
'PASS AnyCPU WinExe, STA entry, references, icon and embedded assets'
