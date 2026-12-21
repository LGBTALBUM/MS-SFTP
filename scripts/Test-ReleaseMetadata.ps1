param([string]$Root = (Split-Path $PSScriptRoot -Parent))
$ErrorActionPreference = 'Stop'
$project = [xml](Get-Content -LiteralPath (Join-Path $Root 'MS-SFTP.csproj') -Raw)
$version = [string]$project.Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+\.\d+$') { throw 'Expected four-part project version.' }
foreach ($name in @('AssemblyVersion','FileVersion')) {
    if ([string]$project.Project.PropertyGroup.$name -ne $version) {
        throw "$name does not match project version $version"
    }
}
foreach ($file in @('src/MainForm.cs','wwwroot/index.html','CHANGELOG.md')) {
    $content = Get-Content -LiteralPath (Join-Path $Root $file) -Raw
    if (-not $content.Contains($version)) { throw "$file does not contain version $version" }
}
$catalog = Get-Content -LiteralPath (Join-Path $Root 'wwwroot/i18n.json') -Raw | ConvertFrom-Json
$key = "MS SFTP v$version 已啟動"
foreach ($locale in @('zh-TW','en-GB','ja-JP','ca-ES')) {
    $entry = $catalog.$locale.PSObject.Properties[$key]
    if ($null -eq $entry -or -not ([string]$entry.Value).Contains($version)) {
        throw "Missing versioned startup message in $locale"
    }
}
Write-Host "PASS release metadata $version"
