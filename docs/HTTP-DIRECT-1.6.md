# HTTP(S) Direct Download — 1.6.0.0

與 WebDAV 獨立，不需要建立連線。主視窗按「從 URL 下載」，1.6.1.0 起在獨立 WebView2 視窗輸入 HTTP(S) URL，選擇下載 Worker、Chunk、續傳、SHA-256 和是否採用進階設定中的 Proxy，再選擇儲存檔名。URL 可包含正常的 query（例如 signed URL），不得包含 userinfo 或 fragment。輸入內容只透過既有來源驗證的內建橋接送出，不寫入 Log、設定或 WebView2 snapshots；不會把 URL、query 或帳密寫入續傳日誌；續傳 ID 為來源/目的/ETag 的雜湊。

## 策略

- 真實 GET Range probe，最多讀取 4 KiB；回應 200 時直接串流，不必 HEAD。416 或缺少強 ETag 時改用普通 GET。無已知大小者使用 bounded Output，受現有資源限制。
- 只有強 ETag 及合法 206 Content-Range 才啟用分片。所有請求固定至 probe 最終 URL，附帶 If-Match 並核對 ETag、偏移、長度；不接受分片途中重新導向、壓縮表示或不符的 Range。此為一致性檢查，不是伺服器真實性證明。
- HTTP/1.1 連線池上限 64；每個 Worker 處理獨立 Chunk。小檔仍只會使用所需 Worker；沒有 HTTP 自適應排程、雙端點綁定或自動重試。
- MIME 為 text/html 或 application/xhtml+xml 時拒絕；額外檢查開頭常見的 HTML 標記（包含 BOM / 前導註解）。這是保守的啟發式，不是任意網頁內容的完整辨識器；HTML 檔案即使作為附件也會被拒絕。
- Redirect 最多 5 次，禁止 HTTPS 降級及非 HTTP(S) URL。TLS 採系統預設憑證驗證；無 Cookie、WebView 導覽、網站登入或自動轉發伺服器憑證；顯式選用設定的 Proxy，否則直連。
- 續傳僅支援一致的強 ETag、可預配置的大小、符合既有 Windows 固定磁碟條件的目的地。失敗保留 checkpoint；使用相同 URL（含 query）、目的檔名、Chunk、ETag 再次開始。URL、大小、ETag 改變會建立新的識別，不會誤用舊片段；舊暫存需自行檢查。
- 提供可信來源的 64 位 SHA-256 時直接比對，不需回讀；勾選 SHA-256 且未提供預期值時完整 HTTP 回讀驗證。既有續傳進度強制驗證。雜湊不符重設 checkpoint 或移除非續傳暫存。
- 沿用 TransferBudget、無覆寫、MOTW、同 Handle 提交與不確定提交保留。任務總 deadline 沿用 TransferBudget，HTTP header / body idle 各 60 秒。
- 初版單 URL 任務，不提供多 URL 批次清單、登入 Cookie、HLS/DASH 合併或網站解析；HTTP SHA 回讀流量另計。

## Windows 驗收

```powershell
dotnet restore MS-SFTP.csproj --disable-parallel --locked-mode
dotnet build MS-SFTP.csproj -c Release --no-restore
./tests/Run-SecurityTests.ps1
```

手動測試普通 HTTP、HTTPS、CDN Range、無 Range、未知大小、HTML 錯誤頁、限額/取消、SHA-256、帶 query 下載及斷點續傳。實機確認 MOTW 與不覆寫；下載到不支援 ADS 的磁碟會拒絕提交。

本次 Linux 環境無 .NET 10 SDK 與 Windows Runtime；前端及 Python 封裝回歸可執行，C# build、Win32 與 HTTP loopback fixture 尚需執行。
