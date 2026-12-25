param([Parameter(Mandatory)][string]$Path)
$ErrorActionPreference = 'Stop'
# Negative CLI tests intentionally return a non-zero native exit code.
$PSNativeCommandUseErrorActionPreference = $false
$cli = (Resolve-Path -LiteralPath $Path).ProviderPath
foreach ($command in @('', 'http', 'get', 'put', 'ls', 'network')) {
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
    $invalidExit = $LASTEXITCODE
    $invalidJson = $result | ConvertFrom-Json -ErrorAction Stop
    if ($invalidExit -ne 2 -or $invalidJson.ok -ne $false) { throw 'Invalid arguments did not fail.' }
} finally { Remove-Item -LiteralPath $errFile -Force }
$network = & $cli network | ConvertFrom-Json -ErrorAction Stop
if ($LASTEXITCODE -ne 0 -or $network.ok -ne $true -or $null -eq $network.inventory) { throw 'Network inventory failed.' }
Write-Host 'PASS CLI help aliases, version, invalid argument exit, JSON and local network inventory'
# All assertions passed. Do not leak the expected failure code to the CI shell.
exit 0
