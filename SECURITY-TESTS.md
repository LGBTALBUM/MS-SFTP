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

## v0.10 streaming export regression (Windows, pending)

- Run the new `bounded streaming` C# fixture: parallel readers, cross-window byte equality, independent clone cursor, COM vtable Read and S_FALSE at EOF, cancellation and late-read rejection. It does not test actual Explorer marshaling across processes.
- With a disposable SFTP file, verification off and StreamingDragExport true, drag a file larger than configured cache capacity to a volume with enough space. Check no new per-file drag-cache folder, independent TCP connections, destination SHA-256 using Get-FileHash, and retained remote source. Repeat on SMB. Check 0-byte and >4 GiB files, several selected files, cancel midway, sever connection, mutate source, and close/reopen client.
- Enable SHA-256, repeat small-file export; disk staging and normal verification must be used. Test FTP/FTPS/WebDAV fallback, compatibility button, and StreamingDragExport=false. A cache-full fallback must fail cleanly. No automatic fallback after extraction begins.
- Inspect final Explorer MOTW separately; a streaming source cannot guarantee destination ADS. Test destination disk full, synchronous target, target with no EndOperation, and concurrent Clone/Seek/Read. No source deletion and no false success claim. Monitor process memory separately from the bounded data window.
