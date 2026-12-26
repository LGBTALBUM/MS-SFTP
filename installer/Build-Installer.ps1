[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('win-x64','win-x86','win-arm64')][string]$Runtime,
    [Parameter(Mandatory)][string]$PublishDir,
    [Parameter(Mandatory)][string]$OutputDir,
    [Parameter(Mandatory)][string]$Bootstrapper,
    [Parameter(Mandatory)][string]$ISCC
)
$ErrorActionPreference = 'Stop'
$version = & (Join-Path $PSScriptRoot 'Get-ReleaseVersion.ps1')
$publish = (Resolve-Path -LiteralPath $PublishDir).Path
$bootstrap = (Resolve-Path -LiteralPath $Bootstrapper).Path
$compiler = (Resolve-Path -LiteralPath $ISCC).Path
if (-not (Test-Path -LiteralPath (Join-Path $publish 'MS-SFTP.exe') -PathType Leaf)) {
    throw 'Published executable is missing.'
}
if (-not (Test-Path -LiteralPath (Join-Path $publish 'cli/MS-SFTP-cli.exe') -PathType Leaf)) {
    throw 'Published CLI is missing.'
}
if (-not (Test-Path -LiteralPath (Join-Path $publish 'MS-SFTP-MTSG-QUIC.exe') -PathType Leaf)) {
    throw 'Published MTSG QUIC helper is missing.'
}
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$output = (Resolve-Path -LiteralPath $OutputDir).Path
$script = Join-Path $PSScriptRoot 'MS-SFTP.iss'
$env:MS_SFTP_VERSION = $version
$env:MS_SFTP_RUNTIME = $Runtime
$env:MS_SFTP_PUBLISH = $publish
$env:MS_SFTP_OUTPUT = $output
$env:MS_SFTP_BOOTSTRAPPER = $bootstrap
& $compiler $script
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed: $LASTEXITCODE" }
$installer = Join-Path $output "MS-SFTP-v$version-$Runtime-Setup.exe"
if (-not (Test-Path -LiteralPath $installer -PathType Leaf)) { throw 'Installer was not created.' }
if ((Get-Item -LiteralPath $installer).Length -eq 0) { throw 'Installer is empty.' }
Write-Host "Created $installer"
