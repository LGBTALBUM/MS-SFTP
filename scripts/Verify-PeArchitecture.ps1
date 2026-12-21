param(
    [Parameter(Mandatory)][string]$Path,
    [Parameter(Mandatory)][ValidateSet('x64','x86','arm64')][string]$Architecture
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
    Write-Host ('PASS PE architecture {0} (0x{1:x4}): {2}' -f $Architecture,$machine,$Path)
} finally {
    $reader.Dispose()
}
