# MS SFTP 1.3.0 security regression

Windows + .NET 10 SDK + Node.js 22 (no extra npm or test-framework package). From the project root:

```powershell
& .\tests\Run-SecurityTests.ps1
```

Or run the parts separately:

```powershell
node --check wwwroot/app.js
node tests/frontend-tests.cjs
dotnet run --project tests/MS-SFTP.SecurityTests.csproj -c Release -- 9471
```

The deterministic seed can be replaced with another integer. The console prints PASS/FAIL and exits nonzero on test failures. The PowerShell wrapper limits the native runner to five minutes. Run as an ordinary user, with a local writable temp directory (NTFS recommended). The tests only create disposable GUID-named files below the Windows temp directory; the WebDAV fixture binds only to IPv4 loopback on an ephemeral port. No real server, production credentials or application configuration is needed. The runner deletes its own scratch directory on ordinary exit; a forced termination may leave that directory. Do not point tests at production data.

## Coverage and limits

- JS: catalog key/placeholder parity, actual pure sorting and visible-name functions, 2,000 seeded generated cases. Not a browser or UI test.
- Windows: bridge allowlist policy (not end-to-end IPC), file-name rules, embedded assets, DPAPI round trip with dummy credentials, budget enforcement, active cache reader, same-handle deletion/cancel; COM descriptor size, format/index/media checks and enumerator invariants (10,000 seeded iterations); HGLOBAL and IStream acquisition/release; async start/expiry/end transitions; WebDAV loopback valid listing, unsafe href, DTD rejection, directory limit, normal and mismatched-length download.
- COM tests call the managed implementation and real Windows resource APIs; they are not arbitrary native pointer/vtable fuzzing, cross-process marshalling, Explorer integration, or concurrent callback stress. No malformed pointer injection. WebDAV coverage is a small set of deterministic protocol fixtures, not comprehensive network fuzzing. SFTP/FTP/FTPS/SMB hostile-server and live network tests remain manual. Actual MOTW preservation by Explorer, WebView2 bridge isolation, and third-party runtime security still require Windows integration tests.
- GitHub Actions workflow is provided but has not been pushed or run. If using GitHub, put the project directory contents at repository root; `windows-latest` runner needs .NET desktop support. Review action versions and pin hashes before production CI if desired.

## Current verification

The v0.10.0 Windows runner previously returned 12 passed, 0 failed in the user environment. The current runner contains 18 test groups, including adaptive policy / retry ownership, server hash command / strict response parsing and traffic payload accounting. The v1.3.0 package must be re-tested on Windows; the authoring environment has no .NET SDK or Windows. See SECURITY-TESTS.md for remaining manual cases.

- Persistent resume: checkpoint identity, exclusive handle, torn journal tail, invalid index, missing-chunk ownership, reset and cleanup. No live SFTP restart simulation in this test.

## 1.5.0.3 interruption acceptance

The Windows runner starts a disposable child process, writes one durable
checkpoint and an unrecorded partial chunk, then terminates the child. The
parent reopens the checkpoint, completes missing chunks and compares SHA-256.
It also checks that a corrupted header leaves both files untouched and runs
100 seeded chunk scheduling cases. This covers local checkpoint recovery,
not a live SFTP server or network disconnection.

For live acceptance, use a disposable SFTP directory and a test file:

1. Enable download resume and SHA-256 verification. Start a multi-chunk download.
2. Cancel after some progress. Check that the destination was not published and
   that the paired .part and .journal files remain.
3. Restart the same download with the same endpoint, path, file and chunk size.
   Confirm the log reports resumed bytes and the final SHA-256 matches the source.
4. Repeat with a changed source and with a deliberately damaged journal in the
   disposable directory. Confirm no invalid partial is published.
5. Test an interrupted upload separately. Inspect the remote temporary file and
   destination before retrying, especially if the rename response was lost.
   Preserve the source until the destination is verified.

## Windows build verification

The CI build-check job publishes self-contained win-x64, win-x86 and
win-arm64 binaries on a Windows runner and checks their PE machine type.
This verifies publishing and executable architecture. It does not run the
x86 or ARM64 binaries on their native hardware.

To reproduce one check from the project root in PowerShell 7:

```powershell
dotnet publish MS-SFTP.csproj -c Release -r win-x64 --self-contained true -p:PlatformTarget=x64 -p:PublishSingleFile=false -p:PublishTrimmed=false -o .\publish-check
if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
.\scripts\Verify-PeArchitecture.ps1 -Path .\publish-check\MS-SFTP.exe -Architecture x64
```

Substitute win-x86 / x86 or win-arm64 / arm64 for the other architectures.

The Windows security job also runs `scripts/Test-PeArchitecture.ps1`
against temporary PE header fixtures, including mismatched and invalid files.

### 1.5.2.0

Windows fixtures: shared capacity reservation and release; archive hard cap; real client TAR writer lifetime; pinned MOTW and no-overwrite Handle commit. See [security notes](../docs/SECURITY-1.5.2.md).
