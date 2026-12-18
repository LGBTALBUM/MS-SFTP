# 1.4.4.9 遠端上傳與另存

遠端工具列的上傳圖示可開啟 Windows 檔案選擇視窗，支援多選。選取遠端檔案後按下載圖示，可用「另存新檔」選擇位置及檔名。多檔案會逐一詢問，取消任一視窗會取消整批；選取資料夾時則選擇下載目的資料夾。現有目的檔案不會被覆寫。

# 1.4.4.2 WebDAV 連線診斷

若上傳出現 ConnectionAborted，請先確認 WebDAV 伺服器、反向代理和本機網路的日誌。此錯誤無法單獨判定是哪一端中止。新版會記錄耗時及底層錯誤碼。唯讀目錄重試改用新連線池；PUT/MOVE 結果不明時不自動重送，請檢查遠端 .part。

可選限速測試：關閉程式，編輯 %LOCALAPPDATA%\MS-SFTP\transfer-limits.json，加入 "WebDavUploadLimitMiBps": 2。數值單位為 MiB/s，範圍 0–1024，0 表示不限速。同一 WebDAV 連線的並行上傳共用此上限。限速無法修復伺服器大小限制或網路故障。完整設定見 transfer-limits.example.json。

Windows 安裝包與 GitHub Release 自動發布方式見 [RELEASE-AUTOMATION.md](RELEASE-AUTOMATION.md)。

# 1.4.4.0 SFTP 私鑰登入

選擇 SFTP，勾選「使用 SSH 私鑰」，選取本機私鑰並按需填寫通行片語。支援 SSH.NET 可讀取的 OpenSSH、PEM、PuTTY 等格式。私鑰限本機固定磁碟、非重解析路徑，大小不超過 1 MiB。勾選儲存登入資料時，路徑與通行片語存於目前 Windows 使用者的 DPAPI 設定，私鑰檔案留在原處。未勾選時需重新輸入通行片語。雙端點、Proxy、伺服器 SHA-256 及 SSH 封裝沿用同一登入方式。首次連線仍須核對伺服器 Host Key。此版未支援 SSH Agent、硬體金鑰或多因素驗證。

# 1.4.3.0 WebDAV 小檔案並行

WebDAV HTTP/HTTPS 的連續已知大小檔案若不超過 Chunk 設定，會依上傳／下載連線數並行處理，最多 4 個檔案。每檔仍使用獨立暫存、大小檢查及不覆寫提交；勾選 SHA-256 時沿用完整回讀，會增加下載流量。大型或未知大小檔案、目錄、移動及原生拖出維持原有流程。並行增加同時 HTTP 請求數，伺服器負載較高時可將連線數調低至 1。其他非 SFTP 協定維持逐檔傳輸。

# 1.4.2.1 WebDAV 穩定性修正

WebDAV PUT 使用已知 Content-Length 的非同步檔案串流及 HTTP/1.1，分別限制連線、寫入閒置和上傳後回應等待。失敗日誌包含階段、已寫入位元組與例外類型。唯讀 PROPFIND 在連線錯誤時最多重試一次，憑證驗證失敗不重試。PUT 和 MOVE 結果不明時不自動重送，遠端 .part 需檢查後手動清理。HTTPS 維持系統憑證驗證。

此修正需要 Windows 與實際 WebDAV 伺服器驗證。若持續在約 30 秒中斷，請查反向代理或伺服器的 request body、upstream 及 idle timeout 日誌。日誌中的寫入量為用戶端交給 HTTP 串流的資料量。

# 1.4.2.0 SFTP 小檔案共享佇列

連續、已知大小不超過 Chunk 的 SFTP 檔案採用共享佇列，空閒 worker 立即領取下一項。最多 8 個資料 worker，且不超過上傳／下載設定。每個 worker 獨占並重用自己的控制和資料 SFTP 連線，遇到連線錯誤時資料連線關閉並按原重試策略重建。SSH Exec 的 SHA-256 驗證與完整回讀仍可能各自建立其他連線。每個檔案仍獨立執行路徑及雙端點的驗證、SHA-256 和提交，失敗時停止派發並取消其餘工作，已提交檔案保留。大檔案、目錄、封裝任務為佇列邊界。進度為連續小檔案群組，檔案大小若在掃描後變化，進度估算可能偏差。其他協定、原生匯出和移動操作仍採用既有排程。

# 1.4.0.2 security maintenance

- 一般雙端點傳輸須明確勾選 SHA-256。若要節省流量，再勾選伺服器端 SHA-256。兩個端點必須屬於同一個可信儲存後端，連線時會確認。遠端摘要是可信伺服器提供的資料，無法證明惡意伺服器的誠信。
- 自動封裝需在控制台明確勾選「允許 SSH Exec 封裝」（預設關閉）。封裝 Helper 會核對整個私人 TAR 暫存檔及其內部檔案，再提交解包結果，無需另外完整回讀 TAR。
- 封裝下載的每個檔案在 staging tree 提交前設定 MOTW，失敗會發出警告。本機複製保留原有 Zone.Identifier（最大 64 KiB），無法保存時拒絕提交複製品；其他 ADS 未複製。
- 本機檔案管理限制在固定磁碟，使用 Volume/File ID、大小與時間核對剪貼簿，刪除與重新命名透過已開啟的 handle；仍存在目的祖先路徑和複製暫存清理的競態。遠端 SFTP 操作僅以路徑與屬性核對，無法原子確認身份。若來源的時間、大小或身份變動，請重新選取。
- SFTP 目錄列舉採用 async iterator、60 秒限制、項目及字串長度預算；文件窗限制 20,000 筆與 1 Mi UTF-16 字元，避免 WebView 超大 DOM。FluentFTP 的完整列表配置仍是已知風險。大型資料夾瀏覽會拒絕超限，遞迴傳輸仍受原有目錄預算限制。
- OLE 在放開前拒絕資料讀取，取消後撤銷未完成的授權；已交付的資料與進行中的原生 I/O 無法收回。Explorer 實際行為等待 Windows 測試。

## 1.4.0 experimental: two SFTP endpoints

Enter the IPv6-only hostname in Host and the IPv4-only hostname in Secondary SFTP Host, with their respective ports. Both must use the same credentials, SSH host key and filesystem. Leave secondary blank for legacy behavior. No DNS changes required. Workers alternate endpoints and rotate on transient retry; control, final verification and rename use the primary. Upload workers read a random marker in the destination directory before opening the partial file. Download workers compare source size and mtime; final SHA-256 is mandatory for multi-endpoint jobs. For ordinary multi-endpoint transfers, explicitly enable SHA-256 before starting. Select server-side SHA-256 to save bandwidth; otherwise full readback adds download traffic. No automatic readback fallback. Packed jobs use the same engine with the private archive verified by the explicitly authorised packing helper before extraction. Explorer streaming, DNS address enumeration, independent proxy pools, primary control failover and WAN detection are not implemented. Both endpoints must be reachable at login. Windows build and real dual-endpoint tests are pending.

# MS SFTP 1.4.0.2

## Recursive Folder Transfer（1.3.0，SFTP）

- 在本機或遠端列表單擊選取資料夾（Ctrl／Shift 多選），按「上傳」或「下載」即可複製整個目錄樹；雙擊仍為進入資料夾。程式內資料夾拖放使用既有 Web 拖放路徑，跨 WebView 視窗相容性需實機確認；按鈕為主要入口。
- 先掃描來源，再依父目錄優先建立目的資料夾，保留空資料夾與相對路徑。檔案逐一排程，每檔仍使用原有多 TCP、Chunk Retry、Proxy 及可選 SHA-256。資料夾建立亦算一個佇列項目，並非全樹的位元組進度。
- 上限為 `MaximumDirectoryEntries`（預設 100,000）及根目錄以下 64 層。不接受 `..`、不安全的 Windows 名稱、隱形控制字元、大小寫碰撞、符號連結／重解析點或特殊檔案。來源及目的路徑在工作開始前再次檢查；SFTP 需要可列舉祖先目錄的權限，深層或大量小檔案會有額外目錄查詢及連線成本。路徑式 API 無法完全避免其他程序或伺服器並行改動造成的競態。
- 僅複製，不遞迴刪除或自動覆寫／合併既有資料夾。失敗或取消即停止，保留已成功提交的目的檔與已建立的目錄，以及所有來源；不自動回滾。資料夾佇列不使用持久化續傳；單獨下載檔案仍可使用 1.2.0 的續傳。
- 暫不支援其他協定的資料夾傳輸、Explorer 原生資料夾拖入／拖出、資料夾時間戳及 ACL 保留。混合選取檔案與資料夾時停用原生 Explorer 匯出，以免無聲漏掉資料夾。

## Persistent Resume（1.2.0，SFTP 下載）

- 在連線控制台勾選「下載斷點續傳」，正常下載至本機固定磁碟。取消、斷線或重啟後，重新連線、勾選此選項，再下載同一來源至同一目的資料夾，並使用同一 Chunk 大小。
- 每個已完成區塊先將資料 Flush 到磁碟，再寫入並 Flush 完成索引。重啟後僅排程未完成的區塊；舊區塊不計入本次傳輸的流量。
- `.ms-sftp-resume-<SHA256>.part` 與 `.journal` 存在目的資料夾，不在 C: 的拖曳暫存。識別包含已信任的 Host Key、主機、連接埠、帳號、遠端路徑、大小、修改時間、目的路徑、Chunk 大小，不保存密碼。更換識別會建立新工作，不刪除舊工作。
- 續傳後仍必須驗證整份檔案；只有同時明確勾選 SHA-256 與伺服器端 SHA-256 時才使用遠端摘要，其他情況完整回讀並產生額外下載流量。伺服器端驗證不支援時停止，不自動改成回讀。驗證不一致時不提交，清除完成索引，下一次從頭下載。成功才提交為目的檔，且不覆寫既有檔案。
- 不適用於上傳、SMB、FTP(S)、WebDAV、拖曳暫存；目的非本機固定磁碟或超過 100 萬區塊時回到一般下載。重解析點、硬連結、異常 checkpoint 或其他執行個體已鎖定的暫存會拒絕開啟。
- 未完成檔案會保留占用磁碟空間；尚無工作管理器或自動清理機制。若不再續傳，請先關閉相關傳輸，再手動刪除同一組 `.part` / `.journal`；不要將 `.part` 當成完整檔案。突然終止在初始化兩檔之間可能留下不完整組合，需人工清理。
- 主視窗取消高度 containment，測量內容實際高度，保留合理最低高度及小幅留邊。手動改變高度後不強制縮放。


**Multi-Stream SFTP Client · Windows / .NET 10 / WebView2**

MS SFTP 是支援多條獨立 TCP 連線、單檔分段傳輸的圖形化檔案傳輸工具。1.1.0 新增傳輸資料量統計（實驗性）；1.1.2 改為自訂視窗外框並新增 Proxy。歷史版本說明見 [CHANGELOG.md](CHANGELOG.md)。

## 功能

- SFTP：多 TCP 單檔並行上傳、下載、自適應連線與區塊重試。連線數為資料 Worker 上限（控制連線另計）；路由及 WAN 分配由作業系統與上級路由器處理。
- SMB、FTP、FTPS Explicit、WebDAV HTTP/HTTPS：瀏覽與單檔串流；WebDAV 支援最多 4 檔並行。SMB Multichannel 由 Windows 管理。
- 獨立 WebView2 原生視窗：啟動僅顯示連線控制台，按圖示切換本機、遠端、傳輸及唯讀 Log 視窗。欄位可雙向排序，包含修改日期。
- Windows Shell 拖放：外部拖入、程式內跨視窗拖放、先暫存再以 CF_HDROP 拖出。
- 可選 SHA-256 完整回讀或伺服器端驗證，SFTP 完整回讀使用多 TCP；支援有限條件下的 Shift 安全移動。
- Windows DPAPI 加密保存最近一組登入資料、SSH Host Key 驗證、Bridge 白名單、傳輸預算、OLE watchdog、暫存回收、MOTW、Unicode 檔名提示與 SMB 安全診斷。
- zh-TW（預設）、en-GB、ja-JP、ca-ES；介面與自訂 Log 共用語系表。

## Integrated Shell（1.1.2–1.1.3）

1.1.3 統一三個標題列按鈕的大小、筆畫與位置，移除非作用中視窗的焦點框；連線控制台依內容高度自動調整，手動改變高度後保留使用者設定，較短視窗可捲動。

五個 WinForms 視窗共用客戶區自繪標題列，去除原生灰色標題列及 WebView 外層重複框線。保留可調整大小的原生 HWND、工作列、系統選單及 OLE 子視窗；自繪最小化、最大化／還原及關閉按鈕。Windows 11 請求小圓角。高對比模式在啟動時選擇原生外框。自繪材質為不透明淡色玻璃感漸層，非桌面折射或真正背景模糊。原生 Snap 拖曳及 Win+方向鍵、DPI、最大化及高對比須實機測試；自繪最大化按鈕不提供 Windows 11 懸停 Snap Layout 選單。保留 1.1.1 小倒角 Icon。

## Proxy（1.1.2）

在連線控制台選擇 Direct、SOCKS5 或 HTTP CONNECT（HTTP WebDAV 使用 HTTP forward proxy，HTTPS 使用 CONNECT）。支援無認證或獨立 Proxy Username / Password。SFTP 控制、資料 Workers、重試、暫存拖出及 SSH 伺服器端 SHA-256 命令共用 Proxy；FTP(S) 使用 FluentFTP 專用同步／非同步代理類別，代理必須允許被動資料連線的目的埠。WebDAV 使用顯式 HttpClient Proxy；Direct 不使用系統 HTTP Proxy。SMB 使用 Windows redirector，不支援程式內代理，請使用系統 VPN/TUN 等網路路由。無主動直連降級；不保證所有協定均無本機 DNS 查詢。Proxy 本身未加密，HTTP/SOCKS5 認證可能明文傳輸至代理；請只使用可信代理。既有 SSH Host Key 與 TLS 憑證驗證不變。勾選儲存登入資料才以 DPAPI 保存連線及代理憑證，WebView 不收到已保存的密碼。未實測代理伺服器及 Windows UI。

## Traffic Statistics（1.1.0）

傳輸狀態視窗顯示本檔上下載資料量、額外驗證下載量、重試次數及 SFTP 資料重試量，以及本次程式工作階段累計上下行（下載含驗證）。重新啟動程式歸零。重試資料量已包含於本檔資料量，不應再加一次；驗證重試已包含於驗證量，重試次數包含 SFTP 驗證重試。Streaming 的預讀與重讀均計入下載，進度不是接收端落盤證明。非 SFTP 依協定進度回報估計，無法觀察函式庫內部重試。計數不含 SSH/TLS/TCP 標頭、ACK、TCP 重傳、伺服器摘要命令或未成功返回的 I/O，不能用於精確計費。SMB 也可能命中 OS 快取。未新增持久化或匯出功能。

## 建置與啟動

需要 Windows、.NET 10 SDK、Microsoft Edge WebView2 Evergreen Runtime。一般使用不需要 Node.js 或 PowerShell 7。

```powershell
dotnet restore
dotnet build -c Release
dotnet run -c Release
```

建議以一般使用者身分執行，避免 Windows 權限隔離阻礙 Explorer 拖放。

## 發行 Windows x64

```powershell
dotnet publish .\MS-SFTP.csproj -c Release -r win-x64 --self-contained true
```

輸出位於 `bin\Release\net10.0-windows\win-x64\publish\`。發行時保留整個目錄（不要只取 EXE）。Self-contained 已包含 .NET Runtime，但仍需要 WebView2 Evergreen Runtime。前端資源已編入 Assembly。可將 `win-x64` 改為 `win-arm64` 另行建置；ARM64 尚未驗證。可選 `Sign-Release.ps1` 使用自有程式碼簽章憑證；本原始碼包未包含已編譯或已簽署的二進位檔。Self-contained 發行需隨 .NET 安全更新重新建置。

## 連線

| 協定 | 預設 Port | 根路徑／共享 |
|---|---:|---|
| SFTP | 22 | 不需填寫 |
| SMB | 445 | Share 名稱；不支援自訂 Port |
| FTP / FTPS Explicit | 21 | `/` 或起始目錄 |
| WebDAV HTTPS | 443 | 例如 `/dav/` |
| WebDAV HTTP | 80 | 例如 `/dav/` |

FTP 與 HTTP WebDAV 會提示明文傳輸；FTPS/HTTPS 不略過憑證驗證。首次 SFTP 連線確認指紋，已知 Host Key 變更時拒絕連線。SMB 安全狀態查詢僅供診斷，不會變更 Windows 原有策略。

## SHA-256 與移動

- 未啟用 SHA-256：保留傳輸協定原有的完整性保護及程式的長度檢查，並非整檔 SHA-256 核驗。
- 完整回讀：需要額外下載流量。SFTP 使用最多 16 條資料連線與最多 16 MiB 的有序資料窗口；Shift Move 可能需要再次核驗最終檔。
- 伺服器端 SHA-256：需明確勾選；使用 SFTP SSH exec（sha256sum）或支援 SHA-256 的 FTP checksum，不支援則報錯，不暗中回讀或略過驗證。SMB/WebDAV 沒有本版實作的省流量 hash 路徑。SFTPGo 特殊檔名、Shell/SFTP 路徑差異及物件儲存後端配額須留意。遠端摘要不代表資料已持久保存。
- Shift Move：僅在本機一般檔案上傳至可信 SFTP、確認安全條件後允許刪除來源；強制 SHA-256 並以同一來源 Handle 刪除。其他方向/協定改為詢問是否複製。向 Explorer 拖出始終為複製。重要資料應先備份；跨主機移動不是原子交易。

## Streaming 與 Drag Cache

遠端拖出會先下載至本機暫存，附加來源安全標記後透過 CF_HDROP 交付。完成暫存後再次拖曳即可。可先按「準備拖出」啟動暫存。

進階設定：關閉程式後編輯 `%LOCALAPPDATA%\MS-SFTP\transfer-limits.json`，範本見 `transfer-limits.example.json`。預設暫存上限 50 GiB、最低磁碟保留空間 2 GiB、TTL 24 小時。`DragCachePath` 可指定專用本機資料夾，省略或 null 時使用 `%LOCALAPPDATA%\MS-SFTP\drag-cache`；不在 GUI 顯示路徑。外部拖出一律先下載至暫存並附加 MOTW，再以 CF_HDROP 交付。第一次拖曳會啟動準備，完成後請再拖一次。舊版 StreamingDragExport 設定不再生效。容量預檢並非 OS 空間保留；暫存仍為明文，使用中的檔案不強制回收。

設定、語言、DPAPI 憑證及 SSH 信任資料沿用原有 `%LOCALAPPDATA%\MS-SFTP` 位置，不需轉移；升級前可備份設定。已儲存密碼不回傳 DOM；手動輸入密碼仍經 WebView2 Bridge。

## 安全回歸與驗證

完整測試需要 Node.js 22 與 .NET 10 SDK；PowerShell 5.1 或 7 均可：

```powershell
& .\tests\Run-SecurityTests.ps1
dotnet package list --vulnerable --include-transitive
```

只執行 C# 測試：`dotnet run --project tests/MS-SFTP.SecurityTests.csproj -c Release -- 9471`。

測試套件目前包含 2,000 組前端生成式測試、280 組四語系字串及 15 項 Windows/C# 回歸測試。使用者先前回報 v0.10.0 的 12 項 C# 測試通過，並確認大型檔案、長時間傳輸及 v0.10.1 初步測試未遇到重大問題。這並非 1.0.0 的全面安全認證；本次打包環境沒有 Windows/.NET SDK，需在 Windows 重新建置並執行完整測試（包含 v0.10.1 新增的兩項測試）。詳細手動案例見 SECURITY-TESTS.md。

## 目前限制

尚未支援非 SFTP 資料夾遞迴傳輸、上傳持久化續傳、跨工作階段資料夾佇列續傳、SSH 私鑰登入、多站點同時連線與按伺服器獨立流量統計。除 SFTP 外的協定不使用應用層單檔多 TCP 上下載。SMB 安全狀態屬診斷；MOTW 不保證由 Explorer 保留；不能保證所有伺服器或 OLE 接收端相容。安全回歸測試並非全面惡意伺服器／跨程序 COM fuzzing。

本原始碼包未指定公開授權條款；若要公開散布，請由專案權利人另行決定授權及第三方相依套件告知事項。

### Automatic packed upload (1.3.2 experimental)
A single selected folder with at least 128 files, at most 10,000 child entries, files up to 1 MiB and aggregate payload up to 512 MiB is eligible. The Linux server must expose the same absolute path via SSH exec and SFTP, with Python 3 and renameat2. The archive is temporary; the destination receives a directory, not a TAR. Both archive and extracted files are SHA-256 checked regardless of the ordinary verification checkbox. The server performs verification locally. Failed capability probes fall back to ordinary upload; failures after packing begins stop the job. Download and other protocols remain unchanged. Additional disk space is needed on both ends; failed extraction can leave a staging tree. File timestamps and permissions are not preserved by packed mode. Use only trusted server accounts and directories without concurrent hostile writers.

### Automatic packed download (1.3.3 experimental)

Single-folder SFTP downloads with 128 or more small files (up to 1 MiB each, 512 MiB total, 10,000 child entries) can use remote TAR packaging on Linux with Python 3 and SSH exec. The remote parent must be writable. Both archive and extracted files are SHA-256 checked regardless of the UI verification option. Local staging is on the destination volume. Failed extraction may leave staging files; no source files are deleted. Other protocols retain ordinary recursive transfer.

### 1.4.0.1 file management
Use the native bottom drop strip if WebView2 does not expose dropped folders. Folder uploads are copy-only and require a common source parent. File management is local/SFTP only, with separate in-app clipboards; folder copy and recursive deletion are not implemented. SFTP copy streams through the client and is not the transfer engine SHA-256 workflow. Rename and cut use filesystem rename; cross-volume moves may fail. Column widths last for the current window instance.


### 進階設定

在連線控制台的工具列開啟齒輪圖示，即可設定輔助 SFTP、Proxy 與傳輸參數。按「套用」後設定生效，「取消變更」可還原尚未套用的編輯。已連線時可在閒置狀態調整傳輸參數，連線路由需先中斷連線才能修改。


### 下載安全限制

下載目的地必須支援 Windows 命名資料流。無法寫入 Internet Zone 標記時，程式會取消提交。含不可見格式或方向控制字元的檔名會被拒絕。SMB 連線需要可確認的簽署或加密；Windows 無法提供狀態時也會拒絕。外部接收程式及目的檔案系統是否保留 ADS 仍由 Windows 與接收端決定。


### 雙 SFTP 端點的指紋

主端點與輔助端點各自核對及儲存 SSH Host Key。首次連線時，未儲存的端點會分別顯示主機、埠與 SHA-256 指紋。請透過可信管道核對。選「是」會儲存，「否」僅信任本次工作階段，「取消」停止連線。已儲存的指紋變更時會拒絕連線。

兩端點可以使用不同的主機金鑰。程式仍會要求確認兩者使用同一個可信儲存後端。若伺服器在 SSH 識別階段提前斷線，程式無法取得指紋。


已準備的檔案可重複拖出。Explorer 接收 CF_HDROP 後可能在拖曳返回後繼續讀取，程式無法確認任意外部程式的最終寫入結果。暫存會依 TTL 自動回收。確認目的檔案完整且接收程式已停止讀取後，可按「清除暫存」提早回收。
