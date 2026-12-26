## 1.8.3.2 — Maintenance update

- Hide the disabled SMB option from the protocol menu while preserving saved profile recognition.
- Fix QUIC helper architecture detection in Windows PowerShell 5.1.

## 1.8.3.1 — Windows 10 MTSG QUIC compatibility preview

- Optional user-mode Go/quic-go HTTP/3 helper when native Windows QUIC is unavailable; no TCP fallback, drivers, UAC, DNS or route changes.
- TLS SHA-256 pin and validity checks, bearer token via private stdin, bounded streaming over inherited pipes; no local listener.
- Release builds include architecture-matched helper; manual development builds can use scripts/Build-MtsgQuic.ps1.

## 1.8.3.0 — MTSG QUIC preview

- Add MTSG v1 GUI direct HTTP/3 connection with explicit TLS certificate pin and data-only token.
- Support flat file listing, single-file upload/download and bounded preview; require server-confirmed upload SHA-256. No overwrite, folders, TCP downgrade, proxy, or system network changes.
- Keep existing Windows installation baseline; QUIC requires a compatible newer runtime.

## 1.8.2.1 — Security hotfix
- Remove the legacy elevated network adapter broker and all GUI cleanup entry points; diagnostics remain experimental and read-only.
- Temporarily disable SMB and reject UNC/network drive paths in local file checks. Refuse elevated GUI startup.
- Strict JPEG marker allowlist, stricter MOTW INI parsing, pinned file copy/upload and parent-relative rename.
- HTTP direct: pin DNS addresses for direct connections, reject non-public cross-origin redirects and cross-origin proxy redirects.
- Packed-transfer bounded probe and explicit host-key mismatch propagation; clean downloaded archives on failure.
- Remote SFTP management deletion uses listed objects; remote rename/cut-paste disabled pending safe path handling. Remaining remote path races and FTP listing limits are not resolved.
- Windows integration tests required before release.

## 1.8.2.0 — Experimental network stability and non-interference

- Permanently designate networking experiments as opt-in diagnostics, never a default transfer path.
- Compare Windows-selected TCP source addresses with explicitly bound existing IPv4/IPv6 addresses for the same configured destination. The combined cap is 24 connections, four concurrently.
- Separate global IPv6, ULA and heuristic /64 groups; report a distinct local source without claiming a separate WAN or public address.
- Remove Hyper-V adapter creation from the UI and elevated broker. Retain explicit, exact-lease legacy cleanup only.
- No Wintun driver installation, adapter creation, route, DNS, proxy or browser changes. Wintun requires a routed peer and remains a future isolated experiment.
- Incorporate the 1.8.1 folder overwrite, SFTP compatibility rename, successful backup cleanup and security test TargetPath hotfixes.

## 1.8.1.0 — Temporary Hyper-V management adapter experiment

- Add an explicit, UAC-confirmed action to create a temporary Management OS vNIC on a named, pre-existing Hyper-V External vSwitch. The app never creates or reconfigures the vSwitch or physical NIC.
- Launch a small elevated broker that owns the adapter lifetime, removes only the exact generated adapter identity, and cleans up after the GUI process exits. Keep a lease for stale-adapter recovery after abnormal termination.
- Set IPv4 and IPv6 interface metrics to 4096 and disable DNS registration on the new interface. Windows may still learn addresses and routes from the upstream network.
- Show the new address inventory through existing network diagnostics. This release does not bind SFTP sockets to the adapter and cannot promise a new public address or WAN path.
- Add adapter lifecycle controls to Advanced settings.

## 1.7.2.0 — Source address pool and network diagnostics

- Add read-only interface and IPv4/IPv6 address inventory with candidate filtering, DAD status, address origin, gateway list and heuristic IPv6 /64 grouping.
- Add opt-in, source-bound TCP connectivity tests for explicitly configured direct SFTP endpoints; bounded DNS results, 24 attempts, four in parallel, per-probe deadline, no SSH auth or payload. Proxy sessions cannot use the GUI direct probe.
- Add advanced WebView diagnostics and CLI `network` with help aliases and JSON results. No changes to system networking, DNS configuration, credentials, SSH trust or transfer routing.

## 1.7.1.0 — Adaptive SFTP endpoint routing

- Replace fixed odd/even worker routing with load- and throughput-aware chunk scheduling, connection reuse, bounded transient-failure cooldown and periodic idle-path probes.
- Share scheduling across small-file batch slots and show per-endpoint active workers and payload rates in every transfer view.
- Preserve endpoint trust, mandatory verification, retry limits and commit rules; no changes to Windows network adapters, DNS or routing tables.

## 1.7.0.8 — Recover expired SFTP control channels during verification

- Release large-job control connections while payload workers run and release control before long SSH Exec verification. Recreate and validate the pinned primary connection for readback metadata and final commit checks.
- Retry only read-only metadata/EOF checks and existing bounded chunk/readback operations on transient disconnects, including SSH.NET's exact closed-subsystem exception. Report reconnect attempts; never replay create, rename, delete or uncertain commits.
- Recheck source size, regular-file type and modification time before local commit; preserve mandatory verification and existing resume identity. Improve SSH Exec disconnection diagnostics.
- Added policy regression cases; Windows runtime and real SFTP integration still pending.

## 1.7.0.7 — Remember native file dialog locations

- Remember the last accepted upload source folder and download destination folder independently in the existing CurrentUser DPAPI settings. Single-file save, folder download, and direct HTTP(S) download share download history.
- Subsequent files in a multi-file save selection start in the last accepted folder; cancelling the selection does not replace persisted history. No automatic change to the Local pane or destination overwrite policy.
- Revalidate remembered local-drive directories and skip unavailable, excluded, reparse or network/device paths. Fall back to the current Local pane directory or native dialog default; preference write failures do not prevent transfer.
- Added persistence and fallback regressions. Windows native dialog behaviour / C# tests pending.

## 1.7.0.6 — Optional advanced route ports

- Clearing the secondary SFTP host and port can now be saved; an inactive port is ignored and normalized internally to 22. A populated secondary host with a blank port uses 22; explicitly invalid active ports remain rejected.
- Direct proxy mode ignores the inactive proxy port. Non-SFTP/SMB hidden fields and read-only connected route fields no longer block saving transfer preferences.
- Changing an unused secondary port no longer invalidates a saved login route; disabling or changing an active secondary endpoint still requires route validation.
- Added frontend and host-side validation regressions; Windows C# validation pending.

## 1.7.0.5 — Verification strategy and recovery

- Replace the two verification checkboxes with four persisted strategies; migrate prior preferences without enabling automatic extra traffic.
- Auto explicitly allows full readback when a server digest is unavailable; strict GUI mode offers one server retry or a readback choice before releasing the staging file. Digest mismatch, host-key / authentication failures and mandatory verification boundaries remain fail-closed. Dual-endpoint normal transfers force SHA-256.
- Distinguish SSH exec status, timeout, unsupported path, response format and response size failures without exposing untrusted command output. Size-aware server digest timeout, bounded small-download and empty-upload probes; large read-only downloads avoid a redundant full-file probe.
- Separate local hash, remote readback and indeterminate server hash progress from payload transfer; update CLI help and add policy/progress regression cases.
- Existing download resume identity unchanged. Windows C# and actual SSH/FTP/WebView2 validation pending.

## 1.7.0.4 — Saved connections and persistent advanced settings

- Multiple saved primary connection profiles (protocol, host, port, user, password, root and optional key path). Select a saved entry or create a new one; a successful remembered login updates only its matching primary identity. Delete one selected entry after confirmation; unchecking remember never deletes others.
- Advanced settings persist independently on Apply & save, including secondary endpoint, proxy and all transfer options. Switching profiles does not overwrite the latest advanced settings.
- Migrate the legacy single DPAPI login into an atomically written, bounded DPAPI settings database. Only non-secret profile metadata is sent to WebView; saved passwords require matching primary identity and secondary/proxy route.
- Added settings and bridge regressions; Windows C# / WebView2 validation pending.

## 1.7.0.3 — Background workspace and system tray

- Main window close hides the workspace and keeps transfers running; ordinary minimise remains on the taskbar. Double-click the MS-SFTP notification-area icon to restore the previously visible workspace. Individual tool windows remain independently closable and reopenable.
- Native tray menu opens individual tool windows, hides the workspace, or requests a real exit. Active operations require confirmation and cooperative cancellation; exit waits for pending I/O, modal dialogs and native drag operations. Windows shutdown is not treated as hide-to-tray.
- Hide-to-tray revokes Quick Look snapshots and mutes preview audio. No virtual adapter, driver, privileged service or system route changes are installed.
- Added lifecycle policy regression tests and four locales. Native Windows tray and shutdown tests pending.

## 1.7.0.2 — Restorable docking and balanced four-window layout

- Remember each window's size and DPI before its first docking. Dragging it away restores its normal size at the drop location, clamped to the current monitor; when only one group member remains, restore it too. Explicit manual resize establishes a new normal size.
- Reflow remaining members toward their preferred sizes after detaching, so repeatedly attaching and removing windows does not accumulate enlarged bounds.
- A fourth window can fill the unsplit lane in a three-window T-shaped group (2 × 2 grid, or the rotated equivalent) without enlarging the group's envelope. Drop near the lane's side, outer half, or offset outer edge; a centred drop may still create an additional row/column.
- Double the magnetic distance from 18 to 36 DIP; retain Alt to bypass, minimum-size checks and same-monitor restrictions.
- Added geometry regressions for balanced fill, stronger magnet and restored sizes. Windows runtime tests pending.

## 1.7.0.1 — Window docking and security regression fixes

- Snap visible MS-SFTP native windows at the end of a title-bar drag. Join either horizontally or vertically, or insert another window along an existing group's outer edge. Reflow within the monitor work area, respecting minimum sizes; use Alt while dropping to opt out. Manually moving, resizing, hiding or maximising a member detaches it rather than unexpectedly moving the other windows.
- MS-034: recheck video dimensions when the browser reports a resize, including after metadata; stop playback and revoke the matching memory snapshot on rejected media. This is a presentation limit, not a decoder resource sandbox.
- MS-039: Cancel commands carry the current operation identity (including URL, folder scan and preview loading). Reject missing, stale and repeated commands; cancellation still applies to the current queue/operation.
- Added geometry, cancellation and video resize regressions. Windows native docking and C# tests remain pending.

## 1.7.0.0 — Transfer stability and control safety

- Manual SFTP connection reset requeues interrupted chunks without consuming automatic retry attempts; only the owning worker closes connections at an I/O boundary. A per-job identifier and three-second reset cooldown reject stale and repeated control commands.
- Optional SHA-256 skip is available only in final verification of ordinary single-endpoint copies. Upload preflight, multi-endpoint, resume, export, move and packed transfers retain their required checks. Skipped verification has an explicit completion phase and warning log; known hash mismatches remain fatal.
- Adaptive probes get a ten-second settling window before assessment; related failures within thirty seconds cannot repeatedly halve the worker count. Manual reset clears the sample and rolls back an outstanding probe without lowering the ceiling.
- Added frontend and Windows regression cases; Windows build, protocol and performance validation remain pending.

## 1.6.4.2 — Connection reset and verification controls

- SFTP data connections can be reset at the next cooperative I/O boundary. The current chunk is retried without consuming its retry budget. Existing completed chunks remain.
- Optional SFTP SHA-256 verification can be skipped after confirmation. Unverified files are explicitly logged. Move, export and resume jobs retain mandatory verification.
- Adaptive SFTP limits use 10-second samples and retain a ceiling after a rejected probe or failure, reducing repeated oscillation.
- Controls currently apply to ordinary SFTP jobs. Other protocols and packed/batched jobs retain existing controls.

## 1.6.4.1 — Transfer display and Quick Look zoom

- Keep local/remote selection and sorting available while a transfer runs, including Ctrl/Shift selection; preserve surviving selections on same-directory refresh. Navigation, another transfer, file management and drag/drop remain guarded.
- Add four exclusive transfer display modes: default table, responsive worker cards, relative instantaneous-rate lines and summary-only view. Keep progress, throughput, traffic totals and cancellation in every mode; switching never restarts a job.
- Add content-only Quick Look zoom: image/video 25–400% relative to fit, text 50–300%; toolbar, Ctrl +/−/0 and Ctrl+wheel. Audio remains unchanged. New files reset zoom; media playback does not reload on zoom.
- Frontend regression coverage and four locales (416 keys); Windows runtime validation pending.

## 1.6.4.0 — Quick Look audio and video

- Add bounded, read-only MP3/WAV/FLAC/Ogg/Opus/AAC/M4A audio and MP4/MOV/WebM video snapshots via the existing local and remote Quick Look providers.
- Native WebView2 media controls (manual play, pause, seek, volume), explicit codec/container errors, metadata-level 4K presentation guard, and no playlist, external player or remote playback.
- Token-scoped memory resource supports GET/HEAD and bounded single byte ranges with 200/206/416 responses; no-store, no direct remote requests from the browser.
- Mute in the native host on close, clear media elements and revoke snapshot token; only the current loaded media can request unmute. Preserve theme and Space/Esc behavior.
- 64-bit audio/video caps 64/128 MiB (32-bit 32/64 MiB), known-length allocation without a second full buffer, 180-second cooperative media load deadline.
- Four locales (406 keys), generated media fixtures, range, size and lifecycle regressions. See [media preview](docs/QUICK-LOOK-MEDIA-1.6.4.md).

## 1.6.3.0 — Quick Look

- Add Space / Escape Quick Look and accessible preview toolbar buttons for single regular files in local and remote panes, with existing WebView2 and Light/Dark/System theme.
- Bounded read-only memory snapshots through local pinned handles, SFTP, SMB, FTP/FTPS and WebDAV, retaining existing protocol trust and resource limits.
- Preview UTF-8 and BOM-marked UTF-16/32 source as literal text; static PNG/JPEG/GIF/WebP with bounded size and dimensions. Reject active content rendering, mismatched signatures, animated images and oversized payloads.
- Dedicated preview bridge and private no-store image resource scoped by an ephemeral token, cleared on close. Four locales and frontend/Windows regression cases.
- See [Quick Look](docs/QUICK-LOOK-1.6.3.md); audio/video is deferred.

## 1.6.2.0 — Console CLI

- Add a separate Windows console executable (MS-SFTP-cli.exe) using the same C# project and transfer core.
- HTTP(S) direct download, SFTP single-file get/put and bounded JSON directory listing; mandatory SSH host-key pins, password environment variable or no-echo prompt, private key and explicit proxy.
- SFTP adaptive multi-stream, dual endpoints, optional SHA-256 verification and download resume; HTTP strong-validator Range and optional expected checksum.
- Global and command-specific `--help` / `-h`, version, JSON stdout, diagnostic stderr, exit codes and Ctrl+C cancellation. No destructive commands or overwrite.
- Include CLI in x64/x86/ARM64 installers; validate Windows/Console PE subsystems and smoke-test help aliases. See [CLI](docs/CLI-1.6.2.md).

## 1.6.1.0 — Global theme and URL WebView

- Add persistent Light, Dark and System preferences, shared across all embedded WebView2 windows and custom WinForms chrome.
- Theme native drag/drop and export controls; retain OS high-contrast priority and OS-owned file dialogs.
- Replace the native direct HTTP URL input dialog with a dedicated embedded WebView2 window. Keep URL/checksum out of snapshots and logs; allow cancellation during HTTP probe/download.
- Add four-language labels and theme/URL bridge regression fixtures.

## 1.6.0.0 — HTTP(S) direct downloads

- Add a separate URL download launcher with no SFTP/WebDAV connection required.
- Probe actual HTTP Range responses; use bounded parallel transfers and opt-in checkpoint resume only with a strong ETag.
- Reject HTML response types and common HTML signatures, apply explicit proxy configuration, bounded redirects and existing disk/MOTW/handle commit protections.
- Optional expected SHA-256 or full remote readback verification; resumed downloads require verification.
- Add loopback fixtures and four-language labels. See [HTTP Direct Download](docs/HTTP-DIRECT-1.6.md).

## 1.5.2.0 — Security and packed transfer corrections

- Fix packed TAR upload lifetime and enforce the archive ceiling inside SFTP transfer.
- Share local output reservations across concurrent jobs; keep download data handles through verification, MOTW and commit.
- Report uncertain remote mutations and retain staging; add FTP listing deadline and framework lock verification in CI.
- Add Windows regression fixtures. See [security notes](docs/SECURITY-1.5.2.md) for limits and outstanding validation.

## 1.5.1.0 — Windows release preparation

- Add release metadata consistency checks to Windows CI.
- Document the Windows release acceptance and recovery checklist.
- Retain the 1.5 transfer, cancellation and checkpoint behaviour.

## 1.5.0.4 — Windows build verification

- Check self-contained x64, x86 and ARM64 publishing on pushes and pull requests.
- Share PE architecture validation between CI checks and installer publishing.
- Keep release publishing gated on regression and architecture checks.

## 1.5.0.3 — Recovery regression tests

- Add a Windows child-process termination fixture for durable download checkpoints.
- Verify corrupted checkpoint headers leave existing files unchanged.
- Exercise chunk ownership and retries across 100 deterministic seeds.
- Document manual interruption and recovery acceptance checks.

## 1.5.0.2 — Cancellation and recovery

- Classify failures and centralise bounded chunk retry decisions.
- Preserve incomplete remote uploads and uncertain commit staging for inspection.
- Avoid replaying final renames and whole uploads.
- Validate small-file scheduler arguments and add recovery regression tests.

## 1.5.0.1 — Transfer phases and events

- Introduce typed transfer phases, ordered events and progress snapshots.
- Route SFTP, other protocols and packed transfers through the shared state API.
- Preserve existing phase labels, transfer counters and log presentation.
- Add regression coverage for event ordering, duplicate phases and snapshots.

## 1.5.0.0 — Windows transfer core organization

- Separate SSH connection settings, transfer state, verification, retry policy and chunk scheduling into dedicated source files.
- Keep existing transfer behavior, security checks, UI and settings format unchanged.
- Update application version and documentation. Windows build and live integration testing remain required.

## 1.4.4.10 — Source layout and documentation

- Move application C# source files into src/ and update the project and packed-helper test paths.
- Rewrite the README with current usage, build, security and release guidance.
- Update GitHub Actions setup and artifact download actions to Node.js 24 runtimes.

## 1.4.4.9 — Remote file dialogs

- Add upload and download icons to the remote toolbar.
- Upload multiple local files using the Windows file picker.
- Save selected remote files using native Save As dialogs; choose a destination folder for directory selections.
- Keep existing no-overwrite, transfer validation and download marking rules.

## 1.4.4.8 — Prepared export reuse

- Reuse prepared files on repeated preparation and drag attempts.
- Retain advertised CF_HDROP files until the cache TTL, even after selection changes.
- Add a confirmed cache-clear action for batches whose destination copy has finished.

## 1.4.4.7 — Independent SSH endpoint fingerprints

- Confirm and store primary and secondary SSH host keys independently.
- Workers use the pinned fingerprint for their selected endpoint. Changed keys remain blocked.
- Retain the separate shared-storage confirmation for dual endpoints.

## 1.4.4.6 — Download and staging hardening

- Require Internet-zone marking before publishing remote downloads; use extended Win32 paths and reject invisible formatting characters.
- Remove virtual IStream export. Remote files are staged and delivered through CF_HDROP.
- Create private Linux packing directories and archives with restrictive permissions.
- Validate SMB endpoints and require a confirmed signed or encrypted session. Attempt non-forced cleanup of newly created Windows connections.
- Delete managed cache files through verified handles. Remove plaintext drag-token fallback.
- Preserve forced SHA-256 verification when resuming downloads.

## 1.4.4.5 — Compact console header

- Move window launchers into the top header with Advanced last.
- Tighten connection spacing and fit the native console to its intrinsic content height.

## 1.4.4.4 — Advanced settings window

- Move secondary SFTP, proxy and transfer options into a separate native Advanced window.
- Apply or discard edits explicitly. Connection routing remains locked while connected, and transfer options can be adjusted when idle.

## 1.4.4.3 — File toolbar layout

- Replace local and remote file action labels with accessible SVG icons and tooltips.
- Group clipboard actions, compact path controls and show WebView drop hints during dragging.

## 1.4.4.2 — WebDAV connection diagnostics

- Report elapsed time and HTTP/socket error codes without logging credentials or URLs.
- Retry read-only PROPFIND once using a fresh connection pool after transient transport errors. TLS authentication failures are not retried.
- Add an optional shared WebDAV upload rate limit. PUT and MOVE are never automatically replayed after uncertain results.

## 1.4.4.1 — Build hotfix

- Fix WebDAV HttpRequestMessage.VersionPolicy property name for .NET 10 compilation.

## 1.4.4.0 — SFTP private key login

- Choose a local SSH private key and optional passphrase in the connection console. Password login remains available.
- Apply key authentication to SFTP, secondary endpoints, SSH server hashing and optional packing commands, including explicit proxies.
- Remembered passphrases and key paths use the existing current-user DPAPI profile. Private key files remain on disk.
- Restrict key files to local fixed drives without reparse points, up to 1 MiB. Host key pinning remains mandatory.
- Add key parsing, proxy and profile regression tests. Windows and live SSH verification remain pending.

## 1.4.3.0 — WebDAV small-file concurrency

- Schedule up to four independent WebDAV file transfers, bounded by the configured upload/download count. Chunk size sets the small-file threshold.
- Reuse the thread-safe HTTP client; each file retains its own temporary path, verification and no-overwrite commit. Directory operations remain ordering barriers.
- Stop dispatch on failure or cancellation. Existing uncertain remote .part files require inspection.
- Add queue cap, cumulative accounting and parallel WebDAV loopback regression coverage. Windows and real HTTPS integration require validation.

## 1.4.2.1 — WebDAV upload reliability

- Separate connection, upload body and response timeouts; report failure stage and exception chain types.
- Use fixed-length asynchronous HTTP/1.1 file uploads and retry read-only directory queries once on transport errors.
- Preserve uncertain remote temporary files and validate source metadata before commit.
- Add loopback PUT/MOVE test. Windows and real HTTPS integration remain pending.

## 1.4.2.0 — SFTP small-file queue

- Replace waves with a bounded shared queue and single-owner reusable SFTP connections.
- Preserve per-file security checks, cancellation and endpoint verification; continue large-file and directory barriers.
- Windows build, real SFTP reuse and dual-endpoint tests pending.

## 1.4.1.0 — Concurrent small-file copies

- Run up to eight known-size small SFTP files concurrently, bounded by configured data workers.
- Preserve directory ordering, SHA-256, per-file no-overwrite and failure cancellation. Aggregate batch progress and traffic.
- Windows build and real network tests pending.

## 1.4.0.2 — Security maintenance

- Apply MOTW to extracted files; preserve Zone.Identifier on local copy; bounded copy and archive staging.
- Require explicit packing exec opt-in and explicit ordinary multi-endpoint verification; clarify resume digest policy and trusted shared-storage assumption.
- SFTP bounded asynchronous listing and UI pane limits; check file/parent paths more consistently.
- Local file identities and handle-based deletion/rename; remote metadata rechecks.
- Revoke cancelled OLE sessions, add Windows regressions and Linux packed-helper CI gate.
- Residual risks and unverified Windows checks are recorded in SECURITY-TESTS.md.

## 1.4.0.1 — File manager hotfix

- Explorer folder drop-in via existing recursive transfer planner (same source parent per batch).
- Local and SFTP file management toolbar; separate internal clipboards, file copy, file/folder rename and cut, empty-folder deletion only.
- Resizable file and worker columns; corrected version labels and nullable log argument.
- Windows compilation and interactive WebView2/SFTP tests pending.

## 1.4.0 — Experimental two-endpoint SFTP

- Explicit secondary host and port, same pinned SSH key, alternating workers and retry rotation. Mandatory final SHA-256, upload namespace marker. Windows integration pending.

## 1.3.1 — Multi-protocol folder transfer

- Extend copy-only folder plans to SMB, FTP/FTPS and WebDAV; preserve existing per-file transfer engines.
- SMB checks reparse points; FTP and WebDAV rely on server listing metadata, which cannot guarantee detection of server-side aliases.
- No Explorer folder export or persistent folder resume. Windows integration not yet tested.

## 1.3.0 — Recursive SFTP folder transfer

- Select folders (including empty folders) and files together; scan a bounded copy-only plan before creating directories and transferring files using existing per-file workers.
- Reject unsafe components, case collisions, links, special files and existing destinations; cancel cooperatively, never recursively delete or roll back committed output.
- Keep folder transfers in the application, not Explorer virtual files; do not enable persistent resume for folder batches. Other protocols retain file-only transfers.
- Add folder plan and frontend selection regression tests; Windows build and real SFTP integration remain unverified.

## 1.2.0 — Persistent SFTP download resume

- Opt-in destination-local partial file and durable chunk journal; resume skips completed chunks after reconnect/restart.
- Require full SHA-256 verification for any resumed download, preserve destination no-overwrite semantics, and reset checkpoint on mismatch.
- Restrict persistent resume to normal SFTP downloads on local fixed drives; no upload or Explorer export resume yet.
- Correct console intrinsic height by removing block-axis size containment; retain native caption hotfixes and four locales.
- Add checkpoint regression coverage; Windows integration and cross-architecture CI still require execution.

# MS SFTP — 歷史版本記錄 / Historical development notes

以下保留各版當時的說明與測試狀態，並非現行操作指南。現行功能與限制以 README.md 為準。

---

# MS SFTP v1.1.3 — Caption & Compact Console

- Custom caption glyphs share the same DPI-scaled geometry and stroke weight; standard buttons retain accessibility and keyboard activation without inactive focus rectangles.
- Connection page reports intrinsic height through a connection-only bounded layout message. Direct / proxy fields, locale wrapping and notices can change the fitted height; manual vertical resize opts out until restart. File/transfer/log windows retain their size.
- Includes the SSH.NET UTF-8 password constructor hotfix from v1.1.2. Windows native rendering and C# regression require CI/real-device verification.

---

# MS SFTP v1.1.2 — Integrated Shell & Proxy

- Client-drawn caption and unified native/WebView surface, small Windows 11 corners; existing logo retained. Custom caption buttons; no true desktop refraction or hover Snap Layout menu.
- Explicit SOCKS5 / HTTP proxy for SFTP (including server hash SSH), FTP(S), WebDAV. Direct is explicit; SMB is OS-managed. DPAPI stores proxy credentials only with remembered login.
- Added proxy validation, configuration and loopback HTTP proxy regression. Windows builds and runtime smoke tests pending.

---

# MS SFTP v1.1.1 — Native Glass Shell

- All five native windows share `GlassForm`: documented Windows 11 DWM Desktop Acrylic, small system corners and a six-DIP inset when restored, with ordinary native caption and resize behaviour. No WebView CSS/JS or transfer-engine changes.
- Standard frame fallback for older Windows, high contrast and unsupported APIs; maximized windows have no added margin. Actual material is OS-controlled.
- Existing logo receives a small, antialiased corner mask; native ICO and embedded PNG/SVG updated together.
- Windows rendering and full native regression remain unverified in the authoring environment; see SECURITY-TESTS.md.

---

# MS SFTP v1.1.0 — Traffic Statistics (experimental)

- Per-file payload, verification readback and SFTP retry counters; process-session totals.
- Four locales; retained SHA-256 Git CI compatibility and Windows matrix build.
- Payload estimates only, not provider billing counters. Windows build and integration tests pending.

---

# MS SFTP v0.10.1 — Adaptive Transfer & Traffic-aware Verification (experimental)

以 v0.10.0 Hotfix 2 為基礎；保留安全強化、原生窗口、四語系及 Streaming Virtual File。

## 連線調度

- 控制台「自適應連線」預設啟用；上傳/下載連線數為上限。SFTP 由最多 4 條開始，約每 5 秒以傳輸進度取樣，逐步 +2 試探；改善不到 5% 時回退，遇暫時性網路錯誤降低並行度。不以單線低於 10 Mbps 作為斷線條件。取消勾選即固定並行數；控制連線另計。一般傳輸分批建立 SSH，60 秒 SFTP 操作逾時；辨識到的暫時性 SSH/Socket/Timeout 錯誤重排失敗區塊、退避並重試，最多 5 次嘗試（含第一次），不吞掉 Host Key、權限、磁碟、資料完整性或取消錯誤。重試預算耗盡仍停止該檔案；不宣稱所有錯誤皆可恢復。
- Streaming Drag-out 的窗口仍最多 64 MiB、16 條資料連線，依自適應策略限制同時讀取 Worker，暫時性錯誤重連後重讀該段；直到整個窗口成功才交付。沒有完整檔案磁碟暫存的行為不變。

## SHA-256 選項

- 不勾 SHA-256：一般複製僅做原有長度、來源狀態等檢查；SSH/TLS 仍提供原有傳輸保護。Shift 移動仍強制驗證，僅限原有安全策略允許的 SFTP 上傳。
- 勾 SHA-256、未勾「伺服器端 SHA-256（省流量）」：沿用完整回讀驗證。SFTP 改以配置的下載連線數（最多 16）並行讀回，使用最多 16 MiB 資料窗口依序合成標準整檔 SHA-256；不另外保存完整驗證副本。Log 顯示預期與實際回讀 payload，重試可能增加流量。回讀驗證的 Worker 計數與原傳輸監視器未合併，故原傳輸速率不代表驗證速率。SMB/FTP/WebDAV 完整回讀仍沿用原路徑。
- 同時勾 SHA-256 及「伺服器端 SHA-256（省流量）」：明確授權 SSH exec（SFTP）或 FTP SHA-256 checksum。SFTP 用既有 Host Key pin 另開 SSH 連線執行 sha256sum；常見絕對檔名以保守字元白名單直接傳遞，適配 POSIX/OpenSSH 與 SFTPGo；特殊字元以八進位 UTF-8 編碼組成 POSIX 命令（不適用 SFTPGo 特殊檔名，拒絕控制字元），回應須符合精確 SHA-256 格式及預期檔名。上傳前用本次唯一空暫存檔探測，不傳輸大檔即能發現不支援；FTP/FTPS 先檢查 HASH SHA-256/XSHA256 能力，並驗證回傳演算法。伺服器讀取資料並只回傳摘要及少量協定資訊，客戶端不額外下載檔案。伺服器可能仍需讀取雲端後端及計入自己的下載配額。SSH Shell 與 SFTP 命名空間不同或沒有 hash 命令、SMB/WebDAV 無可用標準 SHA-256 介面時，會失敗，不默默回讀或降級。若驗證失敗，目的暫存檔盡力清除，來源保留；安全移動的最終路徑仍另行驗證，才允許以同一 Handle 刪除來源。信任伺服器並不等於證明資料永久保存。伺服器端模式預設不勾，以維持舊伺服器相容性及避免未經使用者選擇便執行 SSH 命令。
- 啟用任何 SHA-256 時，外部 Virtual File 仍使用完整磁碟暫存，不能在 Explorer 已接收資料後才宣稱核驗成功。未驗證的直接串流保留。

## 測試

```powershell
dotnet restore
dotnet build
& .\tests\Run-SecurityTests.ps1
```

新增 C# 政策、區塊所有權及 SHA-256 命令/回應格式測試。已執行 Node.js 2,000 組前端測試、四語系（278 keys）及 XML 檢查；以 Linux POSIX shell 驗證特殊檔名編碼能計算正確摘要。尚未在 Windows 編譯執行本版，亦未實測 SSH/FTP 伺服器及故障注入。建議非重要檔案回歸測試；測試項目詳見 SECURITY-TESTS.md。

---

# MS SFTP v0.10.0 — Streaming Virtual File (experimental)

以已實機初測的 v0.9.4 為基礎。SFTP / SMB 已知長度的遠端一般檔案，未啟用 SHA-256 時預設直接以 `TYMED_ISTREAM` 交付 Windows Shell，無需完整磁碟暫存。一般上傳/下載、Shift Move、安全強化、四語系、舊相容模式保持原有程式路徑。

- SFTP 每個讀取窗口由獨立 SSH 連線並行填充，連線在同一檔案內重用。使用下載連線數（本模式最多 16）及 Chunk 設定（每段最多 8 MiB，再按總容量縮小）。所有檔案、IStream Clone 共用一個最多 64 MiB 的資料窗口；不是整個行程記憶體上限。SMB 使用一條 OS 檔案讀取串流。切換檔案或跨窗口 Seek 會丟棄/重讀窗口；不保證峰值速度與一般落盤傳輸一致。
- 支援 64-bit Seek、Stat、Clone、CopyTo、EOF S_FALSE，串流唯讀。依舊使用 Async OLE lifecycle / watchdog；Read 回呼納入 active 計數，所有背景回呼只送佇列而不碰 WebView2。目標不呼叫 EndOperation 時仍有 watchdog；同步/STA 呼叫仍可能阻塞 UI。實際 COM ABI、Explorer 相容性待 Windows 測試。
- 直接串流不使用 Drag Cache 容量預檢，但仍限制 MaximumFileBytes 且有 session deadline。目的磁碟空間、寫入失敗、部分檔案清理、MOTW 由接收端處理。來源大小和可用修改時間在讀取窗口前後核對，但不是伺服器快照，也不是 SHA-256 驗證；遠端原檔永不自動刪除。
- FTP/FTPS/WebDAV、未知長度、啟用 SHA-256 或進階設定關閉串流，一律使用 v0.9.4 的完整暫存流程；仍有 Cache 容量限制。若 Shell 目標不接受直接串流，手動「相容模式暫存」或關閉串流後重試，不在已開始的 OLE 操作中自動改變模式。
- 不新增 GUI 設定。關閉程式後，在 `%LOCALAPPDATA%\MS-SFTP\transfer-limits.json` 合併 `"StreamingDragExport": false` 可停用，預設 true。Drag Cache 路徑與容量依舊在該 JSON 中設定。

```powershell
dotnet restore
dotnet build
dotnet run
& .\tests\Run-SecurityTests.ps1
```

已執行 Node.js 前端測試及四語系一致性、專案 XML、ZIP 檢查；尚無 Windows/.NET SDK，因此新增的 C# 串流回歸測試未執行，也未實測 Windows Shell。先以非重要檔案及不同大小、Seek/Clone、取消、故障、Cache 滿、SHA-256 相容模式進行驗證。詳見 SECURITY-TESTS.md。

---

# MS SFTP v0.9.4 — Security Regression Edition

本版以 v0.9.3 為基礎，保留 GUI、四語系、協定及傳輸功能。新增獨立 Windows 安全回歸測試專案與 Node.js 前端測試，不需額外的測試框架套件。修正 COM 格式列舉器對負數計數、過短陣列的處理，並鎖定列舉位置。尚未進行 Windows 實際編譯或執行原生測試。

```powershell
& .\tests\Run-SecurityTests.ps1
```

可分開執行 `node tests/frontend-tests.cjs` 和 `dotnet run --project tests/MS-SFTP.SecurityTests.csproj -c Release -- 9471`。詳細覆蓋範圍、環境需求及限制見 `tests/README.md`。下方為歷史版本說明。

---

# MS SFTP v0.9.3 — Defence in Depth

本版基於已由使用者初步測試的 v0.9.1，保留四語系、Shift Move 安全限制、Bridge 權限及多 TCP 傳輸。以下新增措施尚未經 Windows 動態驗證；歷史說明與本節相衝突時以本節為準。

## OLE watchdog（MS-006）

- `VirtualFileDrop` 新增失效狀態與單調時鐘。DoDragDrop 返回後，若沒有進行中的 FileContents 回呼，且目標未呼叫 EndOperation，等待 `OleEndWaitSeconds` 後拒絕新內容請求，取消 session。預設 1800 秒（30 分鐘），刻意留較多時間給 Explorer 讀取大型暫存檔。取消傳輸可立即使 session 失效，不必等 watchdog。
- 不強制釋放外部持有的 COM 指標或 IStream；僅釋放本程式自持的額外 COM reference。已開始的回呼必須實際結束，才解除 Busy 並允許重用 backend；晚到的 EndOperation 仍可處理。不能透過 watchdog 強行中斷卡在 OS 或同步 COM 的呼叫。
- Watchdog 看不到目標讀取已交付 IStream 的進度；極慢的多檔複製可能需要調高等待時間。同步 DoDragDrop 阻塞 UI 時，watchdog 無法執行。

## Drag Cache TTL（MS-008）

- 新增 `DragCache.cs`；新暫存位於 `%LOCALAPPDATA%/MS-SFTP/drag-cache/run-<GUID>/<GUID>`，每個執行個體持有 `.lease` 的獨佔 Handle。
- 啟動時掃描過期且不被其他執行個體持有的 run 目錄。預設 TTL 24 小時，檢查 lease 與檔案時間；當前執行個體的所有快取保留至後續啟動，避免與 Explorer 交接競態。拒絕重解析點及不符合預期結構的目錄；開啟中的檔案若拒絕刪除則保留待後續清理。
- 舊版沒有 lease 的 GUID 目錄不自動刪除，確認外部程式停止讀取後可手動清理。仍受原有 50 GiB 累計快取限制；未加密，也不是安全抹除機制，長時間不重啟仍可能達上限。

## I/O Deadline（MS-005）及 FTP（MS-003）

- 一般傳輸每檔預設 48 小時合作式取消期限（含校驗）；Virtual File 整個 session 同樣預設 48 小時。可設定，並保留原有取消操作及來源刪除前檢查。
- 共用串流讀取與寫入設定 60 秒 idle cancellation；WebDAV response headers 預設 60 秒，PROPFIND 仍使用 40 秒整體期限及 16 MiB 上限。PUT 在傳送 body 時使用每次寫入的 idle timeout，避免原先 30 分鐘 HttpClient Timeout 誤殺正常大檔上傳；body 結束後等待 headers 60 秒。
- SSH.NET/FluentFTP 原有連線及操作逾時維持不變；SMB、同步 metadata、OS I/O、COM callback、清理及刷新未保證可即時取消。這是合作式 deadline，不是硬性終止所有 I/O 的保證。
- FTP 預設 EPSV。選配 `FtpPasvEx=true` 可使用 PASVEX（供 IPv4 舊伺服器相容），不啟用一般 PASV 或 AutoPassive；不自動重試切換。尚未測試實際資料連線目的 IP。

## 新設定

將專案的 `transfer-limits.example.json` 參考合併至 `%LOCALAPPDATA%/MS-SFTP/transfer-limits.json`，關閉程式後編輯再重啟。原有欄位維持相容。新增 `DragCacheTtlHours` (24)、`OleEndWaitSeconds` (1800)、`MaximumTransferHours` (48)、`FtpPasvEx` (false)。四語系新增診斷訊息。

驗證：JavaScript 語法、JSON 語系鍵及 placeholder、XML 及 ZIP 完整性；本環境無 .NET SDK/Windows，沒有實際編譯或 OLE、FTP、WebDAV 動態測試。請參考 SECURITY-TESTS.md。MS-006、MS-008、MS-005 不應視為完全結案；v0.9.3 的 MOTW/SMB/Unicode/資源完整性及 v0.9.4 fuzzing 仍待實作。

---

# MS SFTP v0.9.1 — Security Hardening (stage 1)

本版優先於下方歷史版本。基於 v0.9 及安全審計 MS-001 至 MS-013，保留 WebView2 獨立視窗、SFTP 多 TCP、Virtual File / Async OLE、四語系及檔案排序。本版為尚未經 Windows 動態驗證的安全修正候選版，不是已通過審計的正式版。

## 資料完整性（P0）

- Shift 上傳僅在 SFTP + 本機固定磁碟的一般檔案（單一 hard link、無重解析點）可執行來源刪除。每次佇列在原生視窗明確確認遠端儲存可信、列出涉及的檔案數及前五個路徑，預設拒絕。不是永久信任設定。
- `SafeMove.cs` 使用 `CreateFileW`（讀取及 DELETE 權限、只允許 READ share）、`GetFileInformationByHandle`、`GetFinalPathNameByHandleW`；同一個檔案 Handle 供 SFTP 所有區塊讀取、SHA-256 及最後 `SetFileInformationByHandle(FileDispositionInfo)` 刪除，不再解除鎖定後用路徑刪除。Windows 可能等其他開啟的 Handle 關閉才完成刪除。不允許 UNC、網路磁碟、ADS、父目錄 Junction / Symlink 或多 hard link。遇到不支援情況直接失敗並保留來源，不降級為 File.Delete。
- SFTP 移動強制檢驗遠端暫存及 rename 後最終目的檔內容與精確長度。取消、傳輸錯誤、校驗錯誤或刪除失敗不回滾已提交目的檔。SHA-256 無法證明惡意伺服器會永久保留資料，請勿對不可信伺服器使用移動。
- 其他協定的 Shift 上傳及所有遠端至本機的 Shift 下載暫停自動刪除：彈窗詢問是否改為複製，原檔保留。外部 OLE 拖出仍 COPY only。移除了原本遠端來源的按路徑刪除方法。WebDAV 上傳失敗的暫存檔保留並在 Log 提示，以避免對遭替換的 Collection 執行無條件 DELETE。

## 資源防護

`TransferBudget.cs` 在本機預配置之前檢查目的卷可用空間（GetDiskFreeSpaceEx），SFTP 每個 worker 僅寫入已界定的 offset/length，驗證讀取限制為預期長度並檢查 EOF。SMB / FTP(S) / WebDAV 透過 bounded output stream 在寫入前檢查長度，含校驗暫存；FTP 改用 DownloadStream，WebDAV 檢查 Content-Length 與實際資料。未知大小的下載以當前可用空間及設定上限為界。定期檢查磁碟保留空間；並非檔案系統硬配額，不能防止其他程式同時消耗磁碟。未設固定的小檔案限制。

可選設定：關閉程式後將 `transfer-limits.example.json` 複製到 `%LOCALAPPDATA%\MS-SFTP\transfer-limits.json`，修改數值後重新啟動（單位 bytes）。沒有檔案時使用相同預設值。

- MinimumFreeBytes：2 GiB
- MaximumFileBytes：Int64.MaxValue（另受目的磁碟空間限制）
- MaximumDragCacheBytes：50 GiB（暫存目錄累計邏輯長度；大檔案可調高，仍受磁碟空間保護）
- MaximumDirectoryEntries：100,000；前端傳入每批選取最多 4,096，訊息 2 MiB 字元上限；底層 SSH.NET / FluentFTP 的列表仍可能先緩衝，尚非完整的 protocol-level 資源限制。
- WebDAV PROPFIND 使用 40 秒 body 讀取 Deadline 及 16 MiB response 上限，XML 仍禁止 DTD。共用串流讀取使用 60 秒 idle cancellation；SMB、同步函式庫或 OS I/O 不一定立即支援取消。FTP(S) 固定 EPSV、不回退至任意 PASV；不支援 EPSV 的舊伺服器可能無法使用，PASVEX 安全相容模式留待後續測試。
- Log 待處理佇列最多 10,000 筆，單條 2,048 字元（加截斷標記），UI 與 backend 保存最近 5,000 筆。OLE 非同步 watchdog、暫存 TTL / 加密與全域跨程序磁碟 reservation 尚未實作；不要在外部程式仍讀取暫存時刪除 cache。

## Bridge 及密碼

原生 C# Bridge 依窗口和 action 檢查；Log 只允許 ready；Transfer 允許取消；Connection 允許連線與設定；Local / Remote 允許各自瀏覽、選取及對應拖放。Alt 跨窗口拖放需要原有 token，token 只發給 Local / Remote，不視為真正權限憑證。檔案列表只送至對應窗口，Log 與傳輸統計只送對應窗口。DPAPI 解密後的已存密碼不再回傳 DOM；前端收到 hasSavedPassword 狀態與非密碼欄位；重新使用時 C# 核對完整 profile。手動輸入的密碼仍經 WebView bridge 傳至 C#（不是原生密碼框），不應視作完全隔離。

NuGetAudit all、low；NU1903/NU1904 作為錯誤，產生 packages.lock.json（首次 restore 後可提交）。未重新掃描套件，也未改版本。新增文字及 Log 延續 zh-TW / en-GB / ja-JP / ca-ES。

## 驗證

本版已做 JavaScript 語法、XML、語系鍵與 placeholder 對齊及 ZIP 驗證；此環境無 .NET SDK / Windows，未實際編譯，未做 Windows OLE、Handle delete、FTP EPSV 或惡意伺服器動態測試。請參考 `SECURITY-TESTS.md`，以測試檔和測試帳戶先驗證。後續 v0.9.2 完成 OLE watchdog、cache TTL、I/O deadline 及安全相容；v0.9.3 做 MOTW、SMB policy、Unicode、簽章等；v0.9.4 做 fuzzing/CI。尚未處理的安全問題不應當成已修復。

---

# v0.9 — i18n

新增 zh-TW（預設）、en-GB、ja-JP、ca-ES。於連線控制台右上方切換，閒置時即時更新已開啟或隱藏的原生視窗；無需斷線或重新啟動。傳輸期間鎖定語言選單。語言偏好儲存於 `%LOCALAPPDATA%\MS-SFTP\language.txt`，與 DPAPI 登入資料分離。

- `wwwroot/i18n.json` 為四種語言共用的字串表；`I18n.cs` 提供後端查詢、格式化與設定持久化。
- 自訂介面標籤、原生拖放提示、對話框內文、檔案類型、傳輸狀態、重試、驗證及 OLE 診斷等皆使用字串表。日誌保留產生當時的語言，切換後的新記錄使用新語言。第三方函式庫、伺服器、Windows 錯誤與系統 MessageBox 按鈕文字可能仍使用原始或系統語言。
- 檔案名稱、路徑、協定代號、指紋、HRESULT、傳輸單位以及日期的 ISO 樣式保持原樣；內部狀態機識別字串不翻譯。
- 自 v0.9.3 起 `wwwroot` 編譯進 Assembly；修改來源後須重新編譯。保留 v0.8 原有傳輸與 Shell 拖曳邏輯。
- 驗證：JavaScript 語法、四語字串表鍵值及格式參數、專案 XML 與 ZIP 完整性。此環境缺少 .NET SDK/Windows，且瀏覽器本機檔案測試受到政策阻擋，未完成實機測試。

---

# MS SFTP v0.8 — Sortable File Lists / Async Shell Drag-out

## v0.8（本版優先於下方歷史版本說明）

- 本機與遠端檔案列表新增「修改日期」，顯示本機時區的 YYYY-MM-DD HH:mm:ss。SFTP 使用 LastWriteTimeUtc，SMB / 本機使用檔案系統時間，WebDAV PROPFIND 讀取 getlastmodified，FTP(S) 使用 FluentFTP 的 Modified（UTC 轉換，傳統 LIST 的伺服器時區未設定時可能有偏差）。無日期者顯示 —，不捏造時間。
- 四個表頭皆可點選排序。初始名稱升冪（資料夾優先）；切換至其他欄位預設降冪，再點一次反轉。大小使用原始 bytes，日期使用實際時間戳；名稱採自然排序。`..` 永遠置頂，缺少值的項目在對應排序中置底，排序不清除已選檔案。兩窗口各自記住排序直到程式結束，進入其他資料夾不重設。傳輸期間不接受排序操作。
- Virtual File 的 COM data object 加入 IDataObjectAsyncCapability（IID 3D8B0590-F691-11D2-8EA9-006097DF5BD4），預設呼叫 SetAsyncMode(true)。支援 GetAsyncMode、StartOperation、InOperation、EndOperation，非同步期間保留 COM 引用、登入及傳輸資源；目標不支援時保留原同步 GetData 路徑。
- OLE 交接後仍鎖定新傳輸及斷線，直到 EndOperation 與正在執行的 FileContents 回呼完成。依序處理各檔案，SFTP 每檔保留獨立 TCP workers。COM 回呼只寫入 thread-safe 佇列，UI timer 更新 Log / Transfer；取消按鈕可要求取消尚未完成的網路下載，已交給 Explorer 的 IStream 由 Explorer 控制。外部拖出一律 COPY，原檔保留。
- 診斷：`OLE Async StartOperation`、`OLE Async：Started=True，InOperation=True`、`OLE Async EndOperation：HRESULT=...`。若 Started=False，表示目標沒有選擇非同步模式。GetData 仍等待完整暫存檔下載後交付 seekable IStream，並非邊下載邊寫入 Explorer；若 COM 回呼在 UI STA 同步執行，仍可能阻塞。若目標未送 EndOperation，忙碌狀態會保留以避免提前釋放資源；先取消下載並等待目標結束，必要時重啟程式。相容模式暫存仍可使用。
- 暫存檔不自動刪除，位置 `%LOCALAPPDATA%\MS-SFTP\drag-cache`。確認外部複製完成並關閉程式後可清理。
- 測試：JavaScript 語法、專案 XML、ZIP 完整性，以及 Chromium 模擬 DOM 下本機/遠端列表排序、時間轉換、選取保留均已檢查。未在 Windows 實際編譯、驗證 COM 非同步交接、Explorer 拖放或連線各協定。先用 TXT，再用較大的測試檔驗證 Start/End、進度和取消，不要以重要檔案做第一次測試。

編譯：`dotnet clean`、`dotnet restore`、`dotnet build`、`dotnet run`。

---

# MS SFTP v0.7.1 — Virtual File UI-thread hotfix

## v0.7.1 修正

- Virtual FileContents 的 COM 回呼不再直接呼叫 CoreWebView2。Log 先進 ConcurrentQueue，保留產生當下的時間；OLE 拖曳結束後由 UI 執行緒推送到所有 WebView2 視窗。一般傳輸的 Log 仍即時更新。避免同步 Invoke 造成 STA 等待 GetData 時互鎖。
- 新增 OLE HRESULT、Effect、描述/內容請求數、放開前內容請求數與成功提供的 IStream 數量。0x00040100 表示 drop，0x00040101 表示 cancel；Effect=0 表示目標未接受。OLE 接受不代表外部最終寫入成功。
- 重複索取同一檔案索引共用單一下載結果。原檔一律保留。
- 仍是同步 OLE + 磁碟暫存；拖出大型檔案可能阻塞，拖曳期間 Log 會延後顯示。尚未實作 IDataObjectAsyncCapability。未在 Windows 編譯或執行驗證。

## v0.7 操作方式（優先於下方歷史說明）

- 遠端或本機列表直接拖曳檔案到 Explorer 資料夾或桌面：預設攔截 HTML dragstart 並要求 C# 啟動原生 OLE 拖曳。若 WebView2 未能交接滑鼠控制，請先選取檔案，再從下方粉色拖出區直接拖曳（無需準備）。
- 遠端預設使用 FileGroupDescriptorW / FileContents（依索引提供 TYMED_ISTREAM）；放開滑鼠、目標索取內容後才下載。SFTP 保留多 TCP 引擎，SMB、FTP(S)、WebDAV 使用原有串流引擎。每個檔案先完整寫入獨立本機暫存，再透過 SHCreateStreamOnFileEx 提供可 seek 的原生 IStream。不是無暫存的即時網路串流。
- 「相容模式暫存」仍可用：預先下載後，從粉色區拖出原生 CF_HDROP，適用不接受 Virtual File 的目標程式。
- 本機列表 → Explorer：原生 CF_HDROP，無需暫存或連線。
- 本機 ↔ 遠端：預設原生拖曳到對方窗口底部的「原生拖放區」。若要拖到 WebView 列表，按住 Alt 開始拖曳（維持舊 HTML token 路徑）；放開時加 Shift 進行驗證後移動。亦可使用原上下載按鈕。外部 Explorer 拖入遠端仍可使用原生區或 WebView。
- 外部拖出只允許 COPY；不要按住 Shift 拖到 Explorer，來源永遠保留。內部 Shift 移動保留 v0.5 的驗證與來源檢查。
- 同步 OLE 內容請求期間可能阻塞來源/目標視窗；尚未實作 IDataObjectAsyncCapability 或即時傳輸進度／取消。長檔案建議先用相容模式暫存。暫存位於 `%LOCALAPPDATA%\MS-SFTP\drag-cache\<GUID>`，未加密、保留不自動刪除；確認外部複製已完成、關閉程式後可手動清理。拒絕不相容的 Windows 檔名及重複名稱。僅一般檔案，未支援資料夾。
- 檢查步驟：`dotnet clean`、`dotnet restore`、`dotnet build`、`dotnet run`。不要以管理員權限啟動。先拖出一個小 TXT 到已開啟的 Explorer 資料夾，再測試多選、空檔案、Esc 取消與大於 4 GiB 檔案。Log 會顯示 OLE 啟動、FileContents 索取、暫存完成或錯誤；OLE 接受 COPY 並不代表 Explorer 已完成最後寫入。
- 測試狀態：Linux 環境無 .NET SDK、Windows Explorer、WebView2；僅做 JavaScript 語法、專案 XML、檔案/ZIP 完整性檢查，未實測 COM 編譯或 Windows OLE 互通。此版是實驗性原型。

---

歷史版本說明：

# MS SFTP v0.6 · Native Shell Drag-out Edition

Windows 桌面原型：.NET 10 / WinForms / WebView2 / SSH.NET / FluentFTP。

## 執行

安裝 .NET 10 SDK 與 Microsoft Edge WebView2 Evergreen Runtime，解壓後進入 MS-SFTP 目錄：

```powershell
dotnet restore
dotnet run
```

發行：`dotnet publish -c Release -r win-x64 --self-contained true`。保留完整 publish 目錄；Web 資源已嵌入 Assembly。

## 窗口

啟動只建立連線控制台。按本機、遠端、傳輸狀態、狀態記錄圖示第一次建立並顯示獨立原生視窗，再按一次隱藏。子窗口的 X 同樣隱藏；可自由移動、縮放、最大化、拖至其他螢幕，均有自己的 Windows 工作列項目。不使用 MDI 外框或 owned window。隱藏不會中止任務；關閉連線控制台會結束整個應用程式，傳輸中會先要求取消。視窗位置在同次執行期間保留，下次啟動只顯示控制台。

各 WebView 由同一 C# 控制器維護狀態；傳輸參數以控制台為準。Log 唯讀、可選取複製並自動捲動，不寫入磁碟。開啟 Log 時重播最近 5000 筆。跨 WebView 拖放使用工作階段 token 與受驗證的檔案列表；外部 Explorer 拖入可使用 WebView2 additional objects；遠端視窗底部另有 WinForms 原生 OLE 拖放區。跨原生窗口拖放尚未在 Windows 實測，亦可用上傳、下載按鈕操作。

## 協定與設定

| 協定 | 預設 Port | Host | 共享／根路徑 | 傳輸 |
|---|---:|---|---|---|
| SFTP | 22 | 主機名稱或 IP | 不需填寫 | 單檔多獨立 TCP，分段雙向傳輸 |
| SMB | 445 | 主機名稱或 IPv4 | 例如 Backup（單一 Share 名稱） | Windows UNC，單一邏輯串流 |
| FTP | 21 | 主機名稱或 IP | `/` 或起始目錄 | 單一資料串流 |
| FTPS (Explicit) | 21 | 主機名稱或 IP | `/` 或起始目錄 | TLS，單一資料串流 |
| WebDAV HTTPS | 443 | 主機名稱或 IP | 例如 `/dav/` | PROPFIND / GET / PUT / MOVE |
| WebDAV HTTP | 80 | 主機名稱或 IP | 例如 `/dav/` | 同上，未加密 |

SMB 由 Windows redirector 連接 `\\host\share`，不強制切斷其他程式使用中的 SMB session。使用者名稱留空時使用目前 Windows 登入／已存在的憑證；指定帳號時可以填 `DOMAIN\user`。如果 Windows 回傳 1219，表示現有 SMB 連線可能使用不同帳密，請自行檢查既有連線。IPv6 可用 Windows 的 ipv6-literal.net 名稱。自訂 SMB port 不支援。Windows SMB Multichannel 由 OS/Server 自行協商，並非應用程式控制。

FTP 及 HTTP WebDAV 會在連線前警告明文傳輸。FTPS 和 HTTPS 不跳過憑證驗證，WebDAV 不跟隨重新導向，請填實際 DAV 根路徑。SFTP 保留首次 Host Key 確認與指紋變更拒絕機制。

## 儲存登入資料

勾選「儲存登入資料」，成功連線後儲存最近一組設定（協定、Host、Port、帳號、密碼、根路徑）。使用 Windows DPAPI CurrentUser 加密整組資料，位於 `%LOCALAPPDATA%\MS-SFTP\login.dpapi`，不是明文 JSON 或 localStorage。再次啟動會填入，但不自動連線；修改目標或帳號會清除已填密碼。成功連線時未勾選則清除先前資料。按「忘記儲存」可刪除本程式的儲存，不會修改 Windows SMB 憑證或 known-hosts.json。SSH 信任資料仍在原 `known-hosts.json`。

## 傳輸及限制

每次只連一個伺服器；各協定均有瀏覽、檔案上下載、逐檔佇列、進度、取消與可選 SHA-256 驗證。SFTP 保留原版多 TCP Worker；其餘協定暫不分段，避免把 FTP REST、WebDAV PUT 等誤當成通用隨機寫入。SMB / FTP / WebDAV 校驗會下載一份完整遠端檔至系統暫存目錄，所以需額外空間及頻寬。傳輸使用唯一暫存檔再改名；拒絕既有目的檔，FTP 的 rename 防覆寫仍取決於伺服器實作及競態條件。失敗盡力清除暫存檔。未支援資料夾遞迴、跨次斷點續傳、SSH 私鑰、直接由遠端列表一個動作拖出至 Explorer、同時連多個伺服器及跨次保存視窗排布。

## 測試狀態

v0.6 已檢查 JavaScript 語法、專案 XML、ICO 及 ZIP 完整性。此環境沒有 .NET SDK、Windows 或 WebView2，未編譯、未執行原生視窗、DPAPI 或任何實際協定整合測試；請先用非重要檔案測試。

## v0.5 拖放與移動

- Explorer → 遠端視窗：可拖入 WebView2 檔案列表或底部的原生拖放區；後者直接接收 Windows FileDrop 路徑，不經 JavaScript。不要以系統管理員身分啟動程式，否則一般 Explorer 可能無法拖入（Windows UIPI）。
- 本機 ↔ 遠端視窗：維持原本跨窗口拖放；放開滑鼠當下按住 Shift，進行移動。普通拖放或上傳／下載按鈕均為複製。
- 移動強制 SHA-256 驗證，即使控制台未勾選。傳輸成功、驗證相同、暫存檔改名提交後，才刪除來源。下載移動會額外重新讀取遠端來源，與已提交的本機檔案比較後再刪除；FTP/SMB/WebDAV 需要額外暫存空間。上傳移動鎖住本機來源（FileShare.Read）直到傳輸完成，刪除前重新檢查大小及修改時間。
- 所有 OLE/HTML 拖放均要求 COPY，避免 Explorer 在資料真正完成前自行刪除來源。Shift 移動由 C# 管理，不使用系統垃圾桶。
- 若取消、驗證失敗、目標已存在或來源不能確認，不進行該檔案的刪除；若刪除失敗，已提交目的檔保留並停止後續佇列。逐檔提交，先前成功移動的檔案不會回滾。刪除不是跨主機原子交易，仍存在外部程式同時改動檔案的競態；請勿移動正在被其他程式修改的檔案。
- 只支援一般檔案；不支援資料夾、遠端列表單次拖出（v0.6 提供暫存後原生拖出）或拖入本機視窗做本機間搬運。原生拖放及移動需在 Windows 使用非重要測試檔實測。
- 包含 v0.4 的兩個編譯警告修正：移除冗餘 ProtectedData PackageReference，排除不用的 WebView2 WPF Reference。


## v0.6 Windows 原生拖出與圖示

- 上傳／下載窗口原來的 HTML 跨窗口拖放保留。它傳遞自訂 JSON / text/plain，不是 Windows Shell FileDrop，Explorer 不會把它識別為真正的檔案。
- 本機 → Explorer：選取一或多個一般檔案，從本機窗口下方粉色「拖出 N 個檔案」區按住左鍵拖到目標資料夾、桌面或接受 FileDrop 的程式。不必先連線。
- 遠端 → Explorer：選取一或多個一般檔案，按底部「準備拖出」。等待傳輸狀態顯示完成，然後拖曳粉色拖出區到 Explorer。所有協定均可使用，SFTP 的暫存下載仍使用多 TCP Worker。選取變更、刷新遠端列表或斷線後須重新準備。重新按準備會取得新的遠端內容。
- 原生拖出使用 WinForms DoDragDrop + DataFormats.FileDrop，傳送真正的 Windows 本機路徑。沒有把遠端 URL 當成檔案，也沒有將全部檔案載入 RAM。尚未實作 Windows Shell 虛擬檔案 FILEDESCRIPTOR / FILECONTENTS 的直接串流拖出，因此遠端需要先準備再拖曳。
- 外部拖出只允許 COPY。即使按 Shift，也不會刪除來源；Explorer 未回傳可驗證的最終目的檔路徑，不能安全地延伸 v0.5 的 SHA-256 後刪除機制。原來在軟體內雙窗口及 Explorer 拖入遠端的 Shift 移動行為保留。外部目標接受拖放不等於實際寫入完成，Log 不宣稱已完成外部複製。
- 遠端暫存為普通未加密檔案，存於 `%LOCALAPPDATA%\MS-SFTP\drag-cache\<GUID>\`。已完成的暫存不會自動清理，避免 Explorer 的非同步複製途中來源消失；確認所有複製完成後可關閉 MS SFTP，再手動刪除 `drag-cache` 目錄。每次準備會額外佔用所選檔案的本機空間。
- 兩份 SVG 附件位元組相同；直接使用其原始 48×48 PNG 圖案，產生 16/24/32/48 px Windows ICO。EXE、每個 Form、WebView favicon 和控制台標題使用同一圖示；保留原始 SVG。
- Windows 原生拖出、Explorer 非同步複製、圖示實際呈現以及 C# 編譯仍需在 Windows 實測。建議以非管理員身分執行，先測試小檔案、多選、取消拖曳、以及遠端準備後拖至桌面。


## v0.9.2.1 Drag Cache
- 連線控制台只顯示已使用 / 上限與可用容量，不顯示路徑。約每 5 秒更新；原生拖曳同步阻塞期間可能延後。
- 進階設定：關閉程式，編輯 `%LOCALAPPDATA%\MS-SFTP\transfer-limits.json`，例如 `"DragCachePath": "D:\\MS-SFTP-Cache"`，重開程式。省略或 null 使用預設路徑。請選用專用本機資料夾，不要使用磁碟根目錄、UNC 或重解析點；不自動搬移或清理舊路徑。
- 拖曳前掃描並回收可安全清理的暫存，檢查已知選取檔案總大小、容量上限和磁碟保留空間。非 SFTP SHA-256 的額外驗證檔也計入暫存預算。未知大小及其他程序造成的空間變動仍由實際傳輸限制處理；這不是磁碟空間的原子保留。
- Virtual File 在 OLE 結束且現有 FileContents 回呼離開後嘗試清理；逾時失效或 CF_HDROP 相容拖出延後至 TTL。僅能以排他讀取、delete-on-close 開啟的檔案才可回收；被占用時留待下次。仍在執行的其他程式工作階段及未識別舊暫存不清理。
- 若容量不足，Virtual File 擷取不下載並提示錯誤；程式內原生拖放或 Alt 拖放仍可使用目的磁碟直接下載。相容模式需重新準備才能再次拖出。
- 仍使用完整磁碟暫存，不是 streaming IStream；自訂路徑和回收機制無法讓超出可用容量的單檔直接拖出。


## v0.9.3 Defence in Depth

- All ordinary remote downloads attempt to attach `Zone.Identifier` (`ZoneId=3`) before committing the temporary file, including drag cache files. Failure to write ADS is logged and does not discard a successful transfer. This is an ADS mark, not an Attachment Manager scan or an antivirus guarantee. Filesystems without named streams may not support it. Virtual File `IStream` contains only main file data; Explorer/other targets control final-file marking, which is **not guaranteed**. The compatibility CF_HDROP path may preserve ADS depending on target and filesystem.
- SMB logs a snapshot of Windows `Get-SmbConnection` (matching server/share), including dialect and signing/encryption assessment. Uses a fixed non-interpolated PowerShell command, a 10-second deadline, and does not pass credentials or change system policy. Encrypted SMB counts as integrity-protected even when `Signed=False`. Unavailable / ambiguous status is a warning, not a claim of secure SMB; this is not enforcement, may not resolve aliases/DFS, and cannot guarantee reconnect security. For enforcement configure Windows SMB signing/encryption or UNC hardening.
- Filename columns visibly escape Unicode format/control/line separator characters, show a warning marker and actual extension in the tooltip; real paths, bytes, and Shell filenames are unchanged. Logs escape such characters too. Legitimate joiners may be flagged; no claim to detect every visual confusable.
- Web UI and translations are embedded resources in the managed assembly; only exact permitted UI URLs/assets are served by WebResourceRequested, no filesystem mapping or external network fallback for intercepted requests. External wwwroot copies no longer affect the running UI. Build-time edits remain possible; this is not a signature or protection against replacement of the assembly itself.
- Startup logs actual WebView2 Runtime and .NET Runtime. Four locales retained. No changes to cache path or transfer engine scheduling.

### Release signing (optional, requires your own trusted code-signing certificate)

For the existing multi-file publish format, sign both the apphost and managed assembly using `Sign-Release.ps1` from a Windows SDK developer shell. Example:

```powershell
.\Sign-Release.ps1 -PublishDir .\bin\Release\net10.0-windows\win-x64\publish -Thumbprint YOUR_CERT_THUMBPRINT -TimestampUrl https://timestamp.digicert.com
```

This helper signs/verifies the two first-party PE files only; it does not sign or validate all third-party dependencies or protect user configuration, and is not a runtime signature enforcement mechanism. No signed binary or certificate is included in this source archive. Keep publishing via the full directory; do not sign then modify binaries.

## 1.3.2 — Automatic packed SFTP upload (experimental)
- Single selected directory, 128–10,000 small files/items, each file <= 1 MiB, total payload <= 512 MiB. Linux Python 3 SSH exec and renameat2 required. Otherwise ordinary transfer.
- TAR via existing parallel SFTP engine; archive SHA-256 and extracted file SHA-256 always checked before atomic no-replace publication. No source deletion. Download and other protocols retain ordinary transfer.
- Remote staging may remain after failures; no recursive cleanup of remote trees. Source and destination need additional disk space. Windows build and live SFTP integration not yet verified.

## 1.3.3 — Automatic packed SFTP download (experimental)

Remote Python helper builds an uncompressed TAR and per-file SHA-256 manifest. The client downloads using the existing multi-stream engine, checks archive digest, validates entries against the scanned plan and verifies extracted files before moving the staging directory into place. Source files remain untouched. Unsupported servers use ordinary transfer; failures after packing begins stop the job. Windows integration remains untested.
