[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDir,
    [ValidateSet('x64','x86','arm64')][string]$Architecture
)
$ErrorActionPreference = 'Stop'
if (-not $Architecture) {
    # PROCESSOR_ARCHITEW6432 describes the host when running 32-bit PowerShell
    # on 64-bit Windows. These environment variables also work in PowerShell 5.1.
    $machine = if ($env:PROCESSOR_ARCHITEW6432) { $env:PROCESSOR_ARCHITEW6432 } else { $env:PROCESSOR_ARCHITECTURE }
    $Architecture = switch ($machine) {
        'AMD64' { 'x64' }
        'x86'   { 'x86' }
        'ARM64' { 'arm64' }
        default { throw "Cannot determine Windows architecture ('$machine'); specify -Architecture x64, x86, or arm64." }
    }
}
$target = switch ($Architecture) { 'x64' { 'amd64' }; 'x86' { '386' }; 'arm64' { 'arm64' } }
$go = (Get-Command go -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$output = Join-Path (Resolve-Path -LiteralPath $OutputDir).Path 'MS-SFTP-MTSG-QUIC.exe'
$module = Join-Path (Split-Path $PSScriptRoot -Parent) 'tools/mtsg-quic'
$prior = @{}
foreach ($key in @('GOOS','GOARCH','CGO_ENABLED','GOWORK','GOFLAGS')) {
    $prior[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
}
Push-Location $module
try {
    $env:GOOS = 'windows'
    $env:GOARCH = $target
    $env:CGO_ENABLED = '0'
    $env:GOWORK = 'off'
    $env:GOFLAGS = ''
    & $go build -mod=mod -trimpath -buildvcs=false -o $output .
    if ($LASTEXITCODE -ne 0) { throw "MTSG QUIC helper build failed: $LASTEXITCODE" }
    & (Join-Path $PSScriptRoot 'Verify-PeArchitecture.ps1') -Path $output -Architecture $Architecture -Subsystem Console
} finally {
    Pop-Location
    foreach ($key in $prior.Keys) { [Environment]::SetEnvironmentVariable($key, $prior[$key], 'Process') }
}
