# 實驗性網路診斷

[返回首頁](Home)

> [!NOTE]
> 此區永久維持 **Experimental / Opt-in**。不作為正式傳輸預設功能、不會自動建立虛擬網卡、改動 Windows 網路設定或接管其他應用程式的流量。

## 掃描來源位址

進階設定 → 網路路徑診斷 → 掃描來源位址，讀取 Windows 現有介面資料：

- IPv4、IPv6、本機介面與位址狀態（DAD）。
- Windows PrefixLength、位址取得方式、預設閘道。
- 合規 Preferred/Up 等來源候選，以及被排除的位址。
- 區分 IPv6 全球 Unicast、ULA 及 /64 比較群組。

/64 群組是比較用啟發式，不代表 ISP 實際委派或另一個 WAN。掃描自身資訊不發出外部請求。

## 測試 TCP 路徑

GUI 需先連上可信、已驗證的直連 SFTP 端點，不適用 Proxy 連線。開啟 TCP 測試後，對設定好的主機與埠比較：

1. Windows 預設來源位址選擇。
2. 顯式綁定既有候選來源位址進行短暫 TCP Connect。
3. 記錄結果、連線耗時、實際本機 LocalEndPoint。

總計最多 24 個 TCP 探測，4 個並行，每次連線期限 3 秒。明確測試會對設定的端點建立 TCP 連線；不進行 SSH 登入、認證、檔案傳輸、公網 IP 查詢或第三方測速。CLI 同樣可用：

```powershell
.\MS-SFTP-cli.exe network
.\MS-SFTP-cli.exe network --host server.example --port 2022
```

第一項沒有外部連線，第二項只探測指定端點。JSON 中可查看來源、比對路徑及預設路由資訊。

TCP 成功不代表 SSH 主機金鑰已驗證。不同 LocalEndPoint 不代表不同公網位址或 WAN，也不能保證防火牆或 Multi-WAN 路由策略如何分流。要核對真實出口，請在目的服務端或路由器查看合法的連線紀錄。

## 1.8.2.1 的改變

- 1.8.1 的 Hyper-V 管理介面建立功能，及其 UAC 提權／舊租約清理代理皆已移除。
- 程式不自動清除舊版遺留的網路介面。若確有遺留項目，請依實際設備與身分資料由 Windows 管理員另行核對；勿批量刪除網卡。
- 不建立 Wintun 介面，不載入 Wintun 驅動，不修改預設路由、DNS、Metric、IP、系統 Proxy 或瀏覽器設定。不進行 WebRTC／STUN 探測。
- 真正 SFTP 傳輸仍使用既有 Windows 網路設定與 Primary／Secondary 自動端點調度。

Wintun 是 L3 TUN。僅建立虛擬介面不能讓上游 LAN 發放獨立公網 IPv6 或另一條 WAN；若日後研究，需要可路由的可信隧道對端與 IPv6 位址／前綴分配。此方向不是本版功能。
