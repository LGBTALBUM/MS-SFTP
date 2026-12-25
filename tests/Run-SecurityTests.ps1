param([int]$Seed = 9471)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    if (-not (Get-Command node -ErrorAction SilentlyContinue)) { throw 'Node.js is required for frontend tests. For C# only: dotnet run --project tests/MS-SFTP.SecurityTests.csproj -c Release -- 9471' }
    node --check wwwroot/app.js
    if ($LASTEXITCODE -ne 0) { throw 'JavaScript syntax check failed' }
    node tests/frontend-tests.cjs
    if ($LASTEXITCODE -ne 0) { throw 'Frontend regression failed' }
    dotnet restore tests/MS-SFTP.SecurityTests.csproj
    if ($LASTEXITCODE -ne 0) { throw 'Restore failed' }
    dotnet build tests/MS-SFTP.SecurityTests.csproj --no-restore -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    # Ask MSBuild for the Release output so platform-versioned TFMs and
    # custom output directories cannot leave the test runner pointing at stale binaries.
    $targetPath = @(dotnet msbuild tests/MS-SFTP.SecurityTests.csproj -nologo -p:Configuration=Release -getProperty:TargetPath)
    if ($LASTEXITCODE -ne 0) { throw 'Could not resolve security regression output path' }
    if ($targetPath.Count -ne 1 -or [string]::IsNullOrWhiteSpace($targetPath[0])) {
        throw 'MSBuild did not return one security regression output path'
    }
    $dll = $targetPath[0].Trim()
    if (-not (Test-Path -LiteralPath $dll -PathType Leaf)) { throw "Security regression output not found: $dll" }
    $dll = (Resolve-Path -LiteralPath $dll).Path
    Write-Host "Running security regression: $dll"
    # Start-Process -NoNewWindow -PassThru can lose ExitCode on Windows.
    # Own the Process directly so the original process handle stays available.
    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
    $startInfo.Arguments = ('"{0}" {1}' -f $dll, $Seed)
    $startInfo.WorkingDirectory = $root
    $startInfo.UseShellExecute = $false
    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $startInfo
    try {
        if (-not $process.Start()) { throw 'Could not start security regression runner' }
        if (-not $process.WaitForExit(300000)) {
            try {
                if (-not $process.HasExited) {
                    if ($PSVersionTable.PSVersion.Major -ge 6) { $process.Kill($true) }
                    else { $process.Kill() }
                }
            } catch [System.InvalidOperationException] {
                if (-not $process.HasExited) { throw }
            }
            if (-not $process.WaitForExit(10000)) {
                throw 'Security regression exceeded 5 minutes and could not be terminated; inspect the runner process'
            }
            throw 'Security regression exceeded 5 minutes; inspect the scratch directory reported by the runner'
        }
        $exitCode = $process.ExitCode
        if ($null -eq $exitCode) { throw 'Security regression runner exit code unavailable; result could not be verified' }
        if ($exitCode -ne 0) { throw "Security regression failed: $exitCode" }
        Write-Host 'PASS security regression (exit code 0)'
    } finally { $process.Dispose() }
} finally { Pop-Location }
