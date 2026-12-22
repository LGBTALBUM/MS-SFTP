[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PublishDir,
    [Parameter(Mandatory)][ValidatePattern('^[A-Fa-f0-9]{40}$')][string]$Thumbprint,
    [Parameter(Mandatory)][uri]$TimestampUrl,
    [string]$SignTool = 'signtool.exe'
)
$ErrorActionPreference = 'Stop'
if ($TimestampUrl.Scheme -notin @('http','https')) { throw 'Invalid timestamp URL.' }
$root = (Resolve-Path -LiteralPath $PublishDir).Path
$files = @('MS-SFTP.exe','MS-SFTP.dll','cli/MS-SFTP-cli.exe','cli/MS-SFTP-cli.dll') | ForEach-Object { (Join-Path $root $_) }
foreach ($file in $files) { if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing first-party PE: $file" } }
$tool = (Get-Command $SignTool -CommandType Application -ErrorAction Stop).Source
foreach ($file in $files) {
    & $tool sign /fd SHA256 /sha1 $Thumbprint /tr $TimestampUrl.AbsoluteUri /td SHA256 $file
    if ($LASTEXITCODE -ne 0) { throw "Signing failed: $file" }
    & $tool verify /pa /v $file
    if ($LASTEXITCODE -ne 0) { throw "Signature verification failed: $file" }
}
