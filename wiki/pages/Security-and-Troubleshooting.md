# 安全性與疑難排解

[返回首頁](Home)

## 1.8.2.1 Security Hotfix

本版重點是降低攻擊面、先保護資料及正常傳輸，而不是聲稱已消除所有競態與第三方解碼／協定函式庫風險。

| 項目 | 本版行為 |
| --- | --- |
| 舊虛擬網卡提權代理 | 移除代理、UAC 入口與舊租約清理；GUI 拒絕管理員啟動 |
| SMB 與本機路徑 | 暫停 SMB；本機拒絕 UNC／網路磁碟及不安全來源 |
| JPEG | 收緊標記白名單；其他容器仍非完整解碼驗證 |
| MOTW | 嚴格檢查 Zone.Identifier；複製及一般下載固定適用的檔案句柄 |
| 續傳與快取 | 拒絕不安全／稀疏續傳暫存，改善可移動碟快取清理及租約句柄 |
| 本機重新命名 | 相容性 Hotfix 改用 NtSetInformationFile；同目錄使用來源句柄相對名稱，跨目錄使用已檢查的目標目錄句柄；不回退路徑式重新命名 |
| HTTP Direct | 直連來源 IP 集合固定，限制跨來源非公網重新導向；Proxy 拒絕跨來源重新導向 |
| PackedTransfer | 限制探測期限，Host Key 不符直接報錯，改善下載封裝暫存清理 |
| SFTP 檔案管理 | 刪除使用已列出的項目；遠端重新命名及剪下貼上暫停 |
| DLL | 系統 P/Invoke DLL 搜尋限制至 System32 |

重新命名相容性 Hotfix 仍需 Windows 回歸結果確認；原始修補版實機檢查為 42 passed、5 failed，五項均指向 Win32 Error 87 的提交函式。直到測試全通過，不應宣稱原生句柄操作或全部安全檢查已驗收。

## SSH 連線提前關閉或 Host Key 變更

若顯示收到合法 SSH identification 之前連線已關閉，檢查主機、Port、Proxy、服務端是否提供 SSH 以及防火牆日誌。服務端尚未送出識別字串時無法取得指紋。

若 Host Key 不一致，請透過可信管道與管理員確認是否更換金鑰。不要為了排除錯誤任意接受新金鑰或關閉驗證。雙端點需分別核對；認證與主機金鑰失敗不會當成可降級的摘要不支援情況。

## SHA-256 驗證或 Session 逾時

- 大檔完整回讀會增加流量與時間。Server-side／Auto 需要服務端摘要支援。
- 遇到摘要不可用時依設定選擇重試、回讀或停止；雜湊不一致則不得提交。
- 控制連線會在合規唯讀操作中重新連線；不會盲目重播提交、刪除、改名等可能已成功的操作。
- 恢復既有續傳、雙端點與安全移動不得省略必要整檔驗證。

## HTTP Direct 無法下載

先確認連結是直接檔案而非 HTML 登入／錯誤頁，signed URL 未過期，以及 TLS 憑證合法。強 ETag／Range 不支援可能回退單流。1.8.2.1 拒絕跨來源非公網重新導向及 Proxy 跨來源跳轉；請確認真正目標是否為使用者預期的合法來源，不要修改安全門禁去強行跟隨。

## MOTW、無法提交、檔名與檔案系統

正式下載要求 Windows 目的地可支援 Zone.Identifier 命名資料流；寫入失敗即停止發布。FAT/exFAT 等未提供 ADS 的磁碟可能無法完成下載，即使磁碟仍有空間。

本機不接收 UNC、裝置路徑或網路磁碟；可疑控制字元、保留裝置名稱、特殊檔案、重解析點及不安全物件會被拒絕。在同一磁碟選合法路徑再試，請勿手動移除 MOTW 或關閉安全檢查以解決問題。

若出現「提交結果不明」、CLI exit 5、Error 87，或暫存殘留，先保留現狀及 Log。核對版本是否含最新 rename hotfix；在沒有新的 Windows 回歸結果前不要聲稱此錯誤已完全消失。

## FTP／WebDAV 傳輸中斷

檢查狀態紀錄階段與底層錯誤、伺服器限制、反向代理請求大小、TLS／閒置逾時及空間。結果不明的 PUT／rename 不自動重播；先核對正式目的與暫存。不應用 FTP 明文傳輸解決 FTPS 憑證問題。

## 資源設定與暫存

資源設定檔：`%LOCALAPPDATA%\MS-SFTP\transfer-limits.json`。參照 [範例](https://github.com/SIACONE-ART/MS-SFTP/blob/main/transfer-limits.example.json)。

| 欄位 | 預設 |
| --- | --- |
| MinimumFreeBytes | 2 GiB 保留 |
| MaximumFileBytes | long.MaxValue；仍受磁碟及其他限制 |
| MaximumDirectoryEntries | 100,000 |
| MaximumDragCacheBytes | 50 GiB |
| DragCacheTtlHours | 24 小時 |
| MaximumTransferHours | 48 小時 |
| FtpPasvEx | false |
| WebDavUploadLimitMiBps | 0（不另設限速） |

程式內資源預留不等於跨程序或所有卷的強制總配額。調高上限前先確認系統可用空間與可信來源。使用自訂拖曳快取路徑時仍需本機安全檢查。

續傳的 .part 與 .journal 是一組；欲繼續請保持來源、目的及 Chunk 一致。欲放棄須先停止相關工作、確認沒有接收端或其他程序持有檔案，再清理對應的一組暫存。覆寫 .bak 可能是原始檔的備份，先核對原檔與新檔，不要做萬用字元刪除。

## 已知限制及後續工作

- 仍存在遠端 SFTP 路徑競態與服務端語義差異，不能保證所有遠端操作原子性。
- FTP 目錄解析的函式庫記憶體限制仍有待處理。
- Quick Look 媒體解碼未建置獨立低權限程序，不是完整媒體安全驗證。
- 拖放 Token、UI 重入、主機指紋儲存競態、Windows 短路徑別名和跨程序磁碟預留等仍有加固空間。
- 不提供自動網路接管、WAN 分流保證或虛擬網卡提權清理。

## 回報問題

請提供版本及是否套用 hotfix、Windows build、協定、重現步驟與最小必要 Log。遮蔽帳號、主機、完整私人路徑、URL query／token、私鑰與密碼。安全問題優先透過可信私人管道與維護者聯絡，不在公開 Issue 附可利用資料或私人憑證。
