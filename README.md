# MS SFTP 1.0.0

**Multi-Stream SFTP Client · Windows / .NET 10 / WebView2**

MS SFTP 是支援多條獨立 TCP 連線、單檔分段傳輸的圖形化檔案傳輸工具。1.0.0 以使用者已初步測試的 v0.10.1 為基礎，不再新增傳輸功能或改動調度、安全與 COM 邏輯。發行日期：2026-12-17。歷史版本說明見 [CHANGELOG.md](CHANGELOG.md)。

## 功能

- SFTP：多 TCP 單檔並行上傳、下載、自適應連線與區塊重試。連線數為資料 Worker 上限（控制連線另計）；路由及 WAN 分配由作業系統與上級路由器處理。
- SMB、FTP、FTPS Explicit、WebDAV HTTP/HTTPS：瀏覽、單串流傳輸及逐檔佇列；SMB Multichannel 由 Windows 管理。
- 獨立 WebView2 原生視窗：啟動僅顯示連線控制台，按圖示切換本機、遠端、傳輸及唯讀 Log 視窗。欄位可雙向排序，包含修改日期。
- Windows Shell 拖放：外部拖入、程式內跨視窗拖放、Virtual File 拖出與 CF_HDROP 相容模式；符合條件的 SFTP/SMB 支援有界記憶體串流。
- 可選 SHA-256 完整回讀或伺服器端驗證，SFTP 完整回讀使用多 TCP；支援有限條件下的 Shift 安全移動。
- Windows DPAPI 加密保存最近一組登入資料、SSH Host Key 驗證、Bridge 白名單、傳輸預算、OLE watchdog、暫存回收、MOTW、Unicode 檔名提示與 SMB 安全診斷。
- zh-TW（預設）、en-GB、ja-JP、ca-ES；介面與自訂 Log 共用語系表。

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

未啟用 SHA-256、已知長度的 SFTP/SMB 檔案預設可由 Seekable IStream 直接交付 Explorer，資料窗口上限 64 MiB，並非整個程序記憶體上限。SFTP 最多 16 條串流資料連線。FTP/FTPS/WebDAV、未知長度、SHA-256 驗證、停用 Streaming 或手動相容模式使用完整磁碟暫存。目的檔案的寫入、清理與來源標記由 Shell 接收端控制；同步 OLE 接收端仍可能暫時阻塞。

進階設定：關閉程式後編輯 `%LOCALAPPDATA%\MS-SFTP\transfer-limits.json`，範本見 `transfer-limits.example.json`。預設暫存上限 50 GiB、最低磁碟保留空間 2 GiB、TTL 24 小時。`DragCachePath` 可指定專用本機資料夾，省略或 null 時使用 `%LOCALAPPDATA%\MS-SFTP\drag-cache`；不在 GUI 顯示路徑。`StreamingDragExport: false` 可停用直接串流。容量預檢並非 OS 空間保留；暫存仍為明文，使用中的檔案不強制回收。

設定、語言、DPAPI 憑證及 SSH 信任資料沿用原有 `%LOCALAPPDATA%\MS-SFTP` 位置，不需轉移；升級前可備份設定。已儲存密碼不回傳 DOM；手動輸入密碼仍經 WebView2 Bridge。

## 安全回歸與驗證

完整測試需要 Node.js 22 與 .NET 10 SDK；PowerShell 5.1 或 7 均可：

```powershell
& .\tests\Run-SecurityTests.ps1
dotnet package list --vulnerable --include-transitive
```

只執行 C# 測試：`dotnet run --project tests/MS-SFTP.SecurityTests.csproj -c Release -- 9471`。

測試套件目前包含 2,000 組前端生成式測試、278 組四語系字串及 14 項 Windows/C# 回歸測試。使用者先前回報 v0.10.0 的 12 項 C# 測試通過，並確認大型檔案、長時間傳輸及 v0.10.1 初步測試未遇到重大問題。這並非 1.0.0 的全面安全認證；本次打包環境沒有 Windows/.NET SDK，需在 Windows 重新建置並執行完整測試（包含 v0.10.1 新增的兩項測試）。詳細手動案例見 SECURITY-TESTS.md。

## 目前限制

尚未支援資料夾遞迴傳輸、跨次斷點續傳、SSH 私鑰登入、多站點同時連線與獨立流量統計。除 SFTP 外的協定不使用應用層單檔多 TCP 上下載。SMB 安全狀態屬診斷；MOTW 不保證由 Explorer 保留；不能保證所有伺服器或 OLE 接收端相容。安全回歸測試並非全面惡意伺服器／跨程序 COM fuzzing。

本原始碼包未指定公開授權條款；若要公開散布，請由專案權利人另行決定授權及第三方相依套件告知事項。
