# MTSG QUIC（初期相容性預覽）

MS-SFTP 1.8.3.2 對接 MTSG v0.1.2 的 v1 HTTP API。兩個獨立專案，不是 SFTP over QUIC。以使用者指定的 UDP 服務端口建立 HTTP/3，TLS 1.3，無 TCP 降級。

## 使用方式

1. 啟動 MTSG storage 或 relay，取得 **data-only pairing**（url、fingerprint、dataToken）。透過可信管道核對服務端憑證 SHA-256 指紋；不要使用 Admin Token。
2. 在 MS-SFTP 連線控制台選 MTSG (QUIC / HTTP/3)。Primary Host 輸入 URL 的主機部分（可為 IPv6，不含 https://），Port 填 URL 的實際 UDP 埠（不是必定 443）。
3. TLS SHA-256 Fingerprint 填 64 個十六進位字元的 fingerprint；Data Token 填 dataToken。可用既有 DPAPI 儲存連線機制。
4. 連線會先透過 HTTP/3 GET /v1/probe 檢查服務，再列出 /v1/files。從本機／遠端視窗使用原有單檔上下載按鈕。Log 顯示 MTSG 連線，傳輸狀態顯示 QUIC stream。

## 範圍及安全

- 優先使用實際可用的 System.Net.Quic / MsQuic。Windows 10 或原生 QUIC 不可用時，使用同目錄的 MS-SFTP-MTSG-QUIC.exe（Go 1.26 / quic-go），不依賴 Schannel TLS 1.3。仍需 UDP 可達；實機相容性待驗證。缺少 helper 時不影響其他協定。
- Helper 每次請求獨立程序，使用標準輸入輸出串流；無 localhost 監聽、不在命令列傳送 token、無 TCP 降級。Windows 10 1809 仍是原有安裝下限。
- 僅明確選擇的 HTTPS origin。TLS pin 比對憑證 DER SHA-256 及有效日期（支援 MTSG 自簽章憑證）。無自動信任、Redirect、Proxy、網卡、路由、DNS、WebRTC 或 UAC 變更。
- 檔案上限 1 GiB（另受本機傳輸預算限制），平面 ASCII 檔名清單最多 1,000 筆、2 MiB。上傳採單一 PUT，由 MTSG 自身暫存與無覆寫原子提交，強制本機 SHA-256 和伺服端摘要確認，即使 UI 選擇 Disabled。結果不明則保留來源，提示檢查，不重送 PUT。
- 下載沿用既有預算、暫存、MOTW、句柄式無覆寫提交。需已知且一致的 Content-Length；可選 Full Readback（增加流量），MTSG v0.1.2 未提供下載伺服端摘要 API。Auto 在無可用摘要時自動完整回讀。
- 目前不支援資料夾、遠端刪除或重新命名、覆寫、續傳、Range 多流、MTSG 管理 API、CLI MTSG 或自動匯入 JSON pairing。Relay 由 MTSG 服務端自行配置。此版不承諾跨 WAN 聚合。

## 驗收（待 Windows 實機）

- TCP／UDP 同一通訊埠、確認伺服端觀察到 UDP 而非 TCP，並測試 IPv4/IPv6。
- 正確/錯誤/過期 pin、錯誤 token、read-only、UDP 被阻擋、不可用 Windows QUIC（不得降級）。
- 空檔案、正常檔案、大小上限、同名碰撞、PUT 途中中斷及遺失回應（不得重送）、下載 Content-Length 變動、MOTW。
- 直接 storage 和 relay；另測原有 SFTP / FTP / WebDAV / HTTP Direct、CLI help、安全回歸和四語系。


## Windows 開發版手動建置

安裝 Go 1.26 或更新版本（版本須符合 go.mod），在專案根目錄：

```powershell
dotnet build
./scripts/Build-MtsgQuic.ps1 -OutputDir ./bin/Debug/net10.0-windows10.0.17763.0
```

Helper 須與 MS-SFTP.exe 同目錄；正式 CI 安裝包自動包含對應 x64/x86/ARM64 版本。
建置會下載 Go 模組並產生 go.sum；首次建置後應審查並提交 go.sum。
不需安裝 Wintun 或 Hyper-V，不修改系統網路設定。原生 QUIC 的失敗不自動重發 PUT。
