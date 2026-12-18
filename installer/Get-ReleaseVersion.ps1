[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '..\MS-SFTP.csproj'
[xml]$xml = Get-Content -LiteralPath $project -Raw
$versions = @($xml.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })
if ($versions.Count -ne 1 -or $versions[0] -notmatch '^\d+\.\d+\.\d+\.\d+$') {
    throw 'MS-SFTP.csproj must contain one four-part Version, for example 1.4.4.0.'
}
[string]$versions[0]
