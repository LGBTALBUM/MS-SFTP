param(
    [Parameter(Mandatory)][string]$Path,
    [Parameter(Mandatory)][ValidateSet('x64','x86','arm64')][string]$Architecture,
    [ValidateSet('Windows','Console')][string]$Subsystem
)
$ErrorActionPreference = 'Stop'
$machines = @{ x64 = 0x8664; x86 = 0x014c; arm64 = 0xaa64 }
$resolved = (Resolve-Path -LiteralPath $Path).ProviderPath
$stream = [System.IO.File]::OpenRead($resolved)
$reader = [System.IO.BinaryReader]::new($stream)
try {
    if ($stream.Length -lt 64 -or $reader.ReadUInt16() -ne 0x5a4d) {
        throw "Invalid DOS header: $Path"
    }
    $stream.Position = 0x3c
    $offset = $reader.ReadInt32()
    if ($offset -lt 64 -or $offset -gt ($stream.Length - 6)) {
        throw "Invalid PE offset: $Path"
    }
    $stream.Position = $offset
    if ($reader.ReadUInt32() -ne 0x00004550) { throw "Invalid PE signature: $Path" }
    $machine = $reader.ReadUInt16()
    if ($machine -ne $machines[$Architecture]) {
        throw ('Unexpected PE machine 0x{0:x4}; expected {1}: {2}' -f $machine,$Architecture,$Path)
    }
    if ($Subsystem) {
        # PE32 and PE32+ both store Subsystem 68 bytes into the optional header.
        $optional = $offset + 24
        if ($optional + 70 -gt $stream.Length) { throw 'Missing PE optional header.' }
        $stream.Position = $offset + 20
        if ($reader.ReadUInt16() -lt 70) { throw 'Truncated PE optional header.' }
        $stream.Position = $optional
        if ($reader.ReadUInt16() -notin @(0x10b,0x20b)) { throw 'Invalid PE optional header.' }
        $stream.Position = $optional + 68
        $expected = if ($Subsystem -eq 'Console') { 3 } else { 2 }
        if ($reader.ReadUInt16() -ne $expected) { throw "Unexpected PE subsystem: $Path" }
    }
    Write-Host ('PASS PE architecture {0} (0x{1:x4}): {2}' -f $Architecture,$machine,$Path)
} finally {
    $reader.Dispose()
}
