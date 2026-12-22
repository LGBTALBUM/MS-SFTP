$ErrorActionPreference = 'Stop'
$verify = Join-Path $PSScriptRoot 'Verify-PeArchitecture.ps1'
$temp = Join-Path ([System.IO.Path]::GetTempPath()) ('MS-SFTP-PE-test-' + [guid]::NewGuid().ToString('N'))
[System.IO.Directory]::CreateDirectory($temp) | Out-Null
try {
    $machines = @{ x64 = 0x8664; x86 = 0x014c; arm64 = 0xaa64 }
    foreach ($arch in @('x64','x86','arm64')) {
        $bytes = [byte[]]::new(256)
        [Array]::Copy([BitConverter]::GetBytes([uint16]0x5a4d),0,$bytes,0,2)
        [Array]::Copy([BitConverter]::GetBytes([int32]64),0,$bytes,0x3c,4)
        [Array]::Copy([BitConverter]::GetBytes([uint32]0x00004550),0,$bytes,64,4)
        [Array]::Copy([BitConverter]::GetBytes([uint16]($machines[$arch])),0,$bytes,68,2)
        [Array]::Copy([BitConverter]::GetBytes([uint16]96),0,$bytes,84,2)
        [Array]::Copy([BitConverter]::GetBytes([uint16]0x20b),0,$bytes,88,2)
        [Array]::Copy([BitConverter]::GetBytes([uint16]3),0,$bytes,156,2)
        $path = Join-Path $temp "$arch.exe"
        [System.IO.File]::WriteAllBytes($path,$bytes)
        & $verify -Path $path -Architecture $arch -Subsystem Console
        $rejected = $false
        try { & $verify -Path $path -Architecture $arch -Subsystem Windows } catch { $rejected = $true }
        if (-not $rejected) { throw 'Mismatched subsystem was accepted.' }
        $wrong = if ($arch -eq 'x64') { 'x86' } else { 'x64' }
        $rejected = $false
        try { & $verify -Path $path -Architecture $wrong } catch { $rejected = $true }
        if (-not $rejected) { throw 'Mismatched architecture was accepted.' }
    }
    $invalid = Join-Path $temp 'invalid.exe'
    [System.IO.File]::WriteAllBytes($invalid,[byte[]]@(0,1,2))
    $rejected = $false
    try { & $verify -Path $invalid -Architecture x64 } catch { $rejected = $true }
    if (-not $rejected) { throw 'Invalid PE was accepted.' }
    Write-Host 'PASS PE validation fixtures'
} finally {
    Remove-Item -LiteralPath $temp -Recurse -Force
}
