# 1.4.0.2 audit follow-up

| Audit | Implementation / remaining limitation |
|---|---|
| MS-014 | MOTW on each extracted file, with warnings on unsupported filesystem; Windows regression added. |
| MS-015 | Copy the source Zone.Identifier (bounded to 64 KiB) before temp commit; fail closed on copy errors; other ADS are outside scope. |
| MS-016 | Bound SFTP asynchronous enumeration, deadlines, path/name lengths and file pane model. FTP GetListing still materialises in FluentFTP; a malicious FTP peer can exceed the library allocation before our checks. |
| MS-017 | Capture local identity at clipboard creation and before deletion confirmation, verify against opened handle before delete/rename; remote metadata checks cannot atomically pin objects. Destination ancestors and staging cleanup still have race windows. |
| MS-018 | StartOperation alone cannot grant FileContents; cancel marks session expired and cancels pending I/O. Already delivered bytes cannot be revoked. |
| MS-019 | Opt-in packing exec; ordinary multi-endpoint jobs require explicit SHA-256, no implicit exec. |
| MS-020 | CopyExact validates size, cancellation and per-file cap; local Output enforces available space. No remote free-space quota. |
| MS-021 | Bound archive output and extracted files; clean known created staging paths in reverse order; failed cleanup logged. Concurrent modification remains a risk. |
| MS-022 | Recheck local ancestor and remote entry types in ordinary transfers; FTP/WebDAV metadata cannot prove absence of aliases. |
| MS-023 | Confirm common trusted backend and existing fingerprint checks; hash cannot prove an untrusted server is honest. |
| MS-024 | Explicit selected verification mode is respected on resume; verification required. No automatic exec if verify unchecked. |
| MS-025 | Linux packed helper tests are a publish dependency. Actual packages.lock.json generation and locked restores require .NET SDK/NuGet; signing needs owner's signing credentials. Actions tags not pinned to verified commits. |

Executed here: Node syntax, four locale catalogue, generated frontend tests and 9 Python helper tests. Windows C# build, NTFS ADS, native handle rename/delete and OLE tests require Windows CI. No claim of absence of vulnerabilities or zero-days.

## 1.3.0 folder transfer — Windows integration checklist (pending)

- Copy a nested tree containing empty directories and files in both SFTP directions. Compare paths and SHA-256 digests, including through the configured proxy.
- Reject a destination with an existing root, a remote symlink (including to an ancestor), Windows junctions, case-only collisions, reserved names and over-limit depth/count. Test insufficient directory permissions.
- Cancel scanning and cancel mid-transfer; verify no source deletion, no overwrite, no automatic rollback, and the job stops. Mixed folder/file selection must not expose a partial selection to Explorer. Test the in-app drag path separately from the toolbar buttons.
- Test large directories and high-latency servers; the path checks use extra directory listings. A concurrent malicious change of path components is not eliminated by these checks.

# v1.1.2 integrated shell and proxy verification (pending Windows)

- [ ] x64/x86/ARM64 builds, 16 native test groups and frontend suite.
- [ ] Five windows: drag caption, double-click maximise/restore, resize all edges/corners, minimise, Alt+F4, taskbar and Win+arrow; verify secondary monitor, negative coordinates, 100/150/200% DPI, taskbar work area and high contrast at startup. Confirm WebView focus and native OLE drag both directions.
- [ ] Test SOCKS5 and HTTP proxy (with/without auth), SFTP host key rejection, all workers and retries, streaming export, server hash SSH command, FTP passive data ports and TLS, HTTP and HTTPS WebDAV. Stop proxy mid-transfer and confirm no direct fallback using packet capture/firewall. Verify direct mode and SMB rejection. Confirm saved proxy password is not returned to WebView and route changes require re-entry; check logs for secrets.
- [ ] Actual desktop material is opaque; check seam, clipping, focus visuals and light/dark mode. Custom maximise button does not implement hover Snap Layout menu.

# v1.1.1 native shell manual verification (pending)

- [ ] On Windows 11 22H2+, open Connection, Local, Remote, Transfer and Session Log; check the small native corners, translucent caption and narrow surround. Verify no black strips or stale painted areas when moving/overlapping the windows.
- [ ] Maximize/restore, minimize/restore, resize, Snap, keyboard system menu and hide/show each window; check content, footer and drag/drop remain accessible.
- [ ] Check Windows transparency disabled, high contrast, RDP and Windows 10 fallback; switch theme and DPI, including multi-monitor moves. The OS may render a solid backdrop; contrast and usability must remain intact.
- [ ] Verify the small-corner icon in title bar, Alt+Tab, taskbar, Explorer and the connection page; Explorer icon cache may need refresh.
- [ ] Re-run all 15 native test groups and the frontend suite; smoke-test x64/x86/ARM64 published builds on matching Windows systems. Verify the title, startup log and embedded UI show 1.1.1.

---

# v1.0.0 release verification

Re-run all 14 native test groups and the frontend suite on Windows. Verify the published x64 folder starts on a system with Evergreen WebView2 Runtime, displays 1.0.0 in its title and startup log, and retains existing settings. Run the dependency audit and optionally sign the published first-party binaries. The following historical checklists are retained as applicable regression cases; prior smoke tests do not mark all items as passed.

```powershell
& .\tests\Run-SecurityTests.ps1
dotnet package list --vulnerable --include-transitive
dotnet publish .\MS-SFTP.csproj -c Release -r win-x64 --self-contained true
```

---

# v0.10.1 回歸增補

- [ ] 固定 1、8、12、32 worker 與自適應模式；在受限頻寬下確認不以低 Mbps 斷線，自適應探測增減可見。
- [ ] 於測試 SFTP 伺服器模擬單一已認證資料連線掉線，其他 Worker 持續、失敗區塊重排，最終 SHA-256 正確；永久故障或取消不提交不完整檔案、不刪來源。
- [ ] 對 Streaming Virtual File 同樣注入瞬間連線錯誤，Explorer 取得完整且正確資料；對不允許重連或取消確認 COM session 正常結束。
- [ ] OpenSSH/POSIX 與 SFTPGo：伺服器端 SHA-256 模式上傳與下載，擷取網路流量確認沒有檔案回讀，核對伺服器摘要。測試空檔、中文、空格、特殊字元、不同 SFTP root、拒絕 exec、錯誤或超長回應、Host Key 變更。
- [ ] FTP/FTPS HASH/XSHA256，拒絕 MD5 或 SHA1；無能力時不得自動下載驗證。SMB/WebDAV server-only 應清楚失敗，原檔保留。
- [ ] 完整回讀模式按下載 worker 並行，核對跨窗口及結尾 SHA-256 正確；限制 16 MiB 資料窗口，記錄回讀流量，無額外 SFTP 驗證磁碟副本。
- [ ] Shift Move 驗證暫存及最終路徑，故障、錯誤摘要或取消不得刪除原檔。伺服器端模式只在信任目的伺服器及命名空間時使用。
- [ ] 確認選項、狀態及新增 Log 四語系完整；原生 Windows 檔案移動、安全測試與 v0.10.0 Streaming 回歸皆應通過。

---

# v0.9.4 automated regression

See `tests/README.md`. Run `pwsh -File tests/Run-SecurityTests.ps1` from the project root. The frontend suite passed in the authoring environment; the Windows runner has not been executed. The historical manual checklists below remain necessary, especially live protocol servers, Explorer COM interop, and destructive-move integration. A passing runner does not establish absence of vulnerabilities.

---

# v0.9.2 Windows regression / security checklist (stage 2)

Use disposable test files/accounts, never the sole copy of important data. These are manual cases, not claimed executed tests.

| Test | Expected |
|---|---|
| Explorer virtual drag-out of small file and multi-GB file | SHA-256 matches; original retained; async Start/End; UI usable when target invokes async callback off UI thread |
| Multiple files; slow copy of first IStream | Second file still available before configured idle limit; already delivered stream remains readable after expiry |
| Target calls StartOperation but never EndOperation | Set OleEndWaitSeconds=15 for test; after idle threshold, new FileContents fails and Busy clears when no callback active |
| Cancel during active download | Reject new FileContents; Busy remains until active I/O returns, no original deletion |
| Late EndOperation, repeated callback after expiry | No reuse of expired session, no double release, no crash |
| Two instances; old lease held | Startup cleanup skips other instance's run folder |
| Expired unlocked run folder with known structure | Set DragCacheTtlHours=1, use test directory timestamps >1h old; startup cleanup removes it |
| Open stream/share violation, legacy directory, reparse point | No forced deletion; legacy and unexpected structures preserved |
| WebDAV slow headers, stalled body, stalled PUT and delayed final response | Applicable header/body idle or job deadline; no source deletion |
| WebDAV steady large upload >30 minutes | Not cancelled solely because old HttpClient timeout elapsed |
| FTP EPSV; IPv4 PASVEX opt-in | Check data TCP destination is control peer; no normal PASV fallback |
| Old transfer-limits.json | New fields default correctly; malformed limits rejected |
| Four locales | New watchdog, timeout and cache logs translated; previous security controls unchanged |

---

# v0.9.1 Windows regression / security checklist

Use disposable files, a test SFTP account and a scratch directory only. Do not test deletion with the only copy of real data. The following are intended tests, not recorded passing results.

1. `dotnet clean`, `dotnet restore`, `dotnet build`, `dotnet package list --vulnerable --include-transitive`, `dotnet run`. Check first restore generates packages.lock.json. Verify four locales, independent windows, remembered credentials, all protocols and ordinary bidirectional copy.
2. Copy a disposable file to SFTP via normal drag, check both copies remain and SHA-256 matches. Use Shift and reject the native prompt: no transfer/deletion. Accept for a disposable file on a trusted test SFTP server: verify final destination hash independently and source deletion. Cancel during upload, temp hash or final hash; source must remain. Rename failure / destination exists / disconnected server / failed final verification / denied DELETE: source must remain. Committed destination may remain on failure.
3. Try moving a symlink, junction child, hard link, read-only file, UNC/mapped network file. Expect rejection or failure without deleting original. Attempt another process opening source for write/delete during transfer; access should fail or move should be rejected. No path-based fallback. Check final source disposition behaviour on NTFS and other local filesystems before approving public use.
4. Shift download over every protocol and Shift upload over non-SFTP protocols: confirm only ordinary copy is available, source remains. Explorer drag-out is COPY only.
5. Test resource guard safely by setting MaximumFileBytes to 1048576 with free disk space available. Try downloading a disposable 2 MiB file via each protocol, including drag-out; expect rejection. Test a small successful file. Test a malformed server reporting unknown / inconsistent length in an isolated fixture, and a destination with limited available space (small test volume, never fill production disk). Check no completed oversized file. Verify SHA-256 with a temp drive too small. Reset limits after test.
6. Set MaximumDragCacheBytes to 2097152 and use a scratch cache: repeated exports should hit budget; original files retained. Close application and Explorer copy operations before manually removing cache. Cache cleanup/expiry is not implemented yet.
7. Check FTP(S) EPSV support and failure on legacy PASV-only server. Test WebDAV delayed PROPFIND response body, oversized response, DTD response; expect rejection. Test large directory listing with low MaximumDirectoryEntries; no oversized frontend listing.
8. With a test/debug build or instrumented WebView, attempt Log -> disconnect, Local -> connect, Remote -> cancel, tokenless cross-pane transfer: C# must reject. Test valid Alt cross-window drop and normal native drop. Saved credential profile payload must have no password field; edit host/port/user/root/protocol and ensure saved password is not reused. The manual password input is still handled by WebView.
9. Check Log remains responsive when closed/reopened and the displayed history is bounded. Test v0.8 OLE drag-out and async progress; watchdog is deferred, so a target that never calls EndOperation can still cause busy state. Test cancellation and large export before use.

Record OS build, .NET SDK/runtime, WebView2 Runtime, protocol server/version, files used and logs. Stop and retain all sources if behaviour is unexpected.


## v0.9.2.1 Cache regression (Windows; not yet executed)
- [ ] Set DragCachePath to a new dedicated D: folder; restart. Confirm actual exports and alternate-protocol verification files use D:, with no path shown in the console meter.
- [ ] Set a small cache limit; select two files whose combined known size exceeds it. Confirm the external drop reports insufficient capacity before download; internal drop still works.
- [ ] Drag a small file to Explorer. After normal OLE completion and stream release, verify the cache folder is reclaimed and the destination hash matches.
- [ ] Keep a stream open, including with FileShare.Delete. Ensure cleanup cannot open it exclusively, does not delete it, and retries only after release.
- [ ] Cancel or force expiry during a transfer; verify source stays intact and active callbacks/streams are not forcibly reclaimed.
- [ ] CF_HDROP compatibility path: verify delayed consumer can still open before TTL, and no immediate reclamation after drop.
- [ ] Run two app instances; ensure the live lease prevents one from sweeping the other's cache; unknown/legacy folders and reparse points are not removed.
- [ ] Test invalid path, low disk free space, unknown remote size, four locales, and ordinary download to a different drive.

## v0.9.3 Windows security regression (not yet executed)
- [ ] Build and run from a clean output directory; delete/modify external wwwroot copies and confirm the embedded UI and translations still load. Check all five windows, switching locales, external drop and internal drag, including WebView2 AdditionalObjects. Confirm navigation/new window/network requests cannot reach another origin. Verify all static resource URLs and startup runtime logs.
- [ ] Download a disposable file with each protocol to NTFS. `Get-Content -LiteralPath <file> -Stream Zone.Identifier` should show ZoneId=3. Check main content hash. Try a filesystem without ADS; verify warning and retained file. Check source remains. Inspect drag-cache ADS while IStream is active and final Explorer file independently; Virtual File final ADS may be absent.
- [ ] SMB with signed-only, encrypted, and (in isolated lab) unsigned sessions: compare session report with `Get-SmbConnection | Select ServerName,ShareName,Dialect,Signed,Encrypted`. Encrypted session with Signed=False should report integrity protected. Check unavailable provider, aliases and timeout: warning, not false success. No OS policy change. Verify reconnect separately.
- [ ] Test filenames with U+202E, U+2066, U+200B and ordinary Japanese/Catalan/Chinese names; check warning, escaped display, real extension tooltip, correct underlying path and file hash. Confirm logs cannot reorder text via bidi characters. Legitimate format characters can trigger warnings. Test cross-window selection and native drag with these filenames.
- [ ] On a Windows machine with a trusted signing certificate, run the optional signing helper and verify both first-party signatures. Alter a disposable copy and confirm external Authenticode verification fails. This does not implement runtime signature enforcement.

## v1.4.4.6 download and export regression (Windows, pending)

- [ ] Download a disposable file with each protocol. Verify Zone.Identifier contains ZoneId=3. Exercise paths whose temporary ADS name exceeds 260 characters.
- [ ] Attempt a download to a filesystem without named streams. Confirm no final file is published.
- [ ] Test directional formatting characters in file names. Confirm download and export are rejected.
- [ ] Prepare and drag multiple files to NTFS Explorer. Verify final ADS and content hashes. Test cancellation and cache capacity exhaustion.
- [ ] Verify SMB signed/encrypted sessions, unknown status and unsigned sessions. Only confirmed protected sessions should connect.
- [ ] Exercise cache cleanup with active readers, junctions and replaced entries in an isolated test directory.
- [ ] Run packed transfers on Linux with umask 0022 and 0000. Check private work directory and archive permissions.

The removed virtual-file streaming path is no longer available.
