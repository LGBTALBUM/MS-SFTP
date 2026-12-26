# HTTP(S) Direct Download

[返回首頁](Home)

在控制台選「從 URL 下載」，於獨立 WebView2 視窗填入 HTTP(S) 檔案連結、Worker、Chunk、續傳、SHA-256 與是否使用進階 Proxy，再指定本機儲存路徑。無需先連線 SFTP／WebDAV。不支援網址 userinfo（帳密）或 fragment；可接受正常 query，例如 signed URL。不將含 query 的原始 URL 記入傳輸 Log 或續傳日誌；請勿把 token 分享給他人。

## 多流及一致性

- 以 GET Range 探測且最多讀取 4 KiB；只有強 ETag、有效的 206 及 Content-Range 才啟用分片。
- 伺服器不提供條件時改用普通 GET；未知長度仍有資源上限。
- 分片及後續回讀使用固定最終 URL，驗證 range、長度與 ETag，不接受分片中途重新導向或不符的表示。
- MIME 為 HTML 或檔頭看似 HTML 時拒絕；這是保守辨識，不支援網頁內容解析，即使作為 attachment 的 HTML 也會拒絕。
- 最多五次 Redirect；禁止 HTTPS → HTTP 降級。TLS 採系統憑證驗證，無網站登入、Cookie 或 WebView 導覽。

## 1.8.2.1 網路信任邊界

| 使用方式 | 行為 |
| --- | --- |
| 明確輸入公網 URL | 可用，仍受 TLS、內容與路徑檢查 |
| 明確輸入內網 URL | 直連可用；混合 DNS 答案優先只採公網位址 |
| 直連公網 URL 重新導向公網 CDN | 允許合規的目標 |
| 直連跨來源重新導向至非公網 IP | 拒絕（包括 Loopback、私網、Link-local 等） |
| 使用 Proxy 跨來源重新導向 | 拒絕 |

來源（origin）由 scheme、host、port 組成。直連工作固定每個來源解析出的合規 IP 位址集合，連線不再任由每個 Worker 重新解析；這是減少下載信任邊界與 DNS Rebinding 風險的措施，不是整個 Windows 的網路防火牆。Proxy 路徑的 DNS 由代理處理，不能宣稱與直連具有相同位址固定保證。

## SHA-256、續傳與提交

- 有可信預期 SHA-256 時，可直接比對；CLI `--sha256` 接受 64 位十六進位字元。
- 啟用 SHA-256 但沒有預期值會完整回讀遠端資料。恢復既有區塊時必須驗證。
- 續傳要求強 ETag、一致大小和合規本機目的；用相同 URL（含 query）、目的檔名、Chunk 及 ETag 重啟。來源變動不應重用舊片段。
- 目的檔不得已存在。暫存以句柄固定，寫入 MOTW 後提交；驗證不符不發布正式目的檔。

單 URL 一次工作，無多 URL 批次、HLS／DASH 合併、第三方網站登入或繞過網站授權。CLI 請參考 [命令列工具](CLI)。
