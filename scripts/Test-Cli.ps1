param([Parameter(Mandatory)][string]$Path)
$ErrorActionPreference = 'Stop'
$cli = (Resolve-Path -LiteralPath $Path).ProviderPath
foreach ($command in @('', 'http', 'get', 'put', 'ls')) {
    $argsBase = @()
    if ($command) { $argsBase += $command }
    $long = & $cli @argsBase --help
    if ($LASTEXITCODE -ne 0 -or ($long -join "`n") -notmatch 'Usage:') { throw "Help failed for $command." }
    $short = & $cli @argsBase -h
    if ($LASTEXITCODE -ne 0 -or ($long -join "`n") -ne ($short -join "`n")) { throw "Help aliases differ for $command." }
}
$version = & $cli --version
if ($LASTEXITCODE -ne 0 -or $version -ne (& "$PSScriptRoot/../installer/Get-ReleaseVersion.ps1")) { throw 'CLI version mismatch.' }
# Redirect stderr to avoid PowerShell native stderr treatment on invalid args.
$errFile = [System.IO.Path]::GetTempFileName()
try {
    $result = & $cli http --workers 0 2> $errFile
    if ($LASTEXITCODE -ne 2 -or ($result | ConvertFrom-Json).ok) { throw 'Invalid arguments did not fail.' }
} finally { Remove-Item -LiteralPath $errFile -Force }
Write-Host 'PASS CLI help aliases, version, invalid argument exit and JSON'
