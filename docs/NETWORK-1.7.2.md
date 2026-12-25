# Network Path Discovery — 1.7.2.0

## 使用方法

1. 開啟進階設定 → 網路路徑診斷 → 掃描來源位址。純本機讀取，不發出探測封包。
2. 連線至自己的 SFTP 伺服器（不使用 Proxy），再按測試 TCP 路徑。
3. 比較各來源位址的 Connected／Timeout／SocketError 與連線耗時。亦可在上級路由器觀察各 WAN 的連線統計。

CLI（不讀取 GUI 儲存的登入資料或 Proxy 設定）：

```powershell
MS-SFTP-cli network --help
MS-SFTP-cli network
MS-SFTP-cli network --host your-sftp.example --port 2022
```

CLI stdout 為 JSON，status/diagnostic 欄位包含來源位址，分享前請自行遮蔽敏感 IP。
不帶 host 時完全是本機清單。帶 host 時明確測試指定主機與 Port，不輸入任何密碼或 SSH 金鑰。
TCP 成功至少一條時 exit 0；沒有成功路徑時 exit 4；無效參數 exit 2；Ctrl+C exit 130。

## 位址池與邊界

- 收錄已枚舉的非 Loopback 介面。介面 Up、DAD Preferred、一般 IPv4、IPv6 GUA / ULA 才是候選；排除 link-local、APIPA、multicast、unspecified、loopback、IPv4-mapped 位址及 Deprecated/Tentative/Duplicate 等狀態。
- 保留 Windows 回報的 PrefixLength；另用 IPv6 /64 比較位址群組，即使報告 /128。這只是位址比較，不表示 ISP 分配的前綴或 WAN。
- 目前沒有讀取 SkipAsSource；候選表示可嘗試明確綁定的來源，不表示 Windows 自動選路會使用它。
- 探測只執行 `Socket.Bind(source, 0)` 和 TCP Connect；沒有綁定介面 index，不進行 SSH Host Key 驗證，不測吞吐量。毫秒數是 TCP 連線建立耗時，非精確 RTT。
- GUI 只接受已驗證的 direct SFTP 設定，不從 WebView 訊息接受任意探測主機，不繞過 Proxy。探測只能在沒有其他傳輸任務時執行。
- DNS 每個目標最多等待 4 秒，每地址族最多採兩個解析結果；最多 24 個 TCP 探測、4 個並行，每次最多 3 秒，取消會關閉探測 socket。資料只顯示於進階窗口／CLI，不自動寫 Session Log。
- 不變更網路卡、位址、DNS、預設閘道、路由表或防火牆；不需要提升權限。
- 1.7.2 的真實資料 Worker 仍使用 1.7.1 端點調度與 OS Routing。後續版本才會基於驗證結果研究 SSH transport 的來源綁定；不得以 TCP 成功繞過 Host Key 或完整性檢查。
