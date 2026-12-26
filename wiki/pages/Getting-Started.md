# 開始使用

[返回首頁](Home)

## 安裝

1. 從 [Releases](https://github.com/SIACONE-ART/MS-SFTP/releases) 選擇對應架構的 Setup.exe：Intel／AMD 64 位元使用 win-x64、32 位元使用 win-x86，Windows on ARM 優先使用 win-arm64。
2. 核對同頁發布的 SHA256SUMS.txt，例如在 PowerShell 執行 `Get-FileHash -Algorithm SHA256 .\Setup.exe`（請代入實際檔名）。校驗碼必須來自可信發布管道，不能代替簽章。
3. 安裝包包含 .NET Runtime；GUI 仍需要 Microsoft Edge WebView2 Evergreen Runtime。若缺少，安裝程式可提示安裝。
4. 以一般使用者權限啟動程式。1.8.2.1 GUI 拒絕以管理員權限啟動，不需 UAC 才能傳輸或進行網路診斷。

安裝門檻為 Windows 10 1809（build 17763）。這是技術門檻，不代表所有 Windows 10 Edition 均屬 .NET 10 正式支援範圍；詳見 [建置與測試](Building-and-Testing)。

## 連線

| 協定 | 預設 Port | 用途與注意事項 |
| --- | ---: | --- |
| SFTP | 22 | SSH 加密傳輸，多連線；首次核對 Host Key |
| FTP | 21 | 明文，僅在確有必要且了解風險時使用 |
| FTPS | 21 | FTP over TLS；依服務端設定 |
| WebDAV HTTP | 80 | HTTP WebDAV，明文 |
| WebDAV HTTPS | 443 | TLS；可填服務根路徑，例如 `/dav/` |
| SMB | — | **1.8.2.1 暫停支援**，不應改用本機 UNC 路徑規避 |

在連線控制台填入 Host、Port、Username、Password，選擇協定後按「連線」。SFTP 支援本機私鑰及通行片語；請勿分享私鑰。首次 SFTP 連線請透過管理員或可信管道核對實際指紋；雙端點各自核對。已儲存 Host Key 變更會拒絕連線。

HTTP(S) **URL 下載**與 WebDAV 連線不同，無需先登入，請使用主視窗「從 URL 下載」。詳見 [HTTP Direct Download](HTTP-Direct-Download)。

## 儲存登入與進階設定

- 勾選「儲存登入資料」並成功連線，可新增或更新對應的主連線資料；可透過清單切換、刪除選取項目。
- 登入資料受目前 Windows 使用者的 DPAPI 保護。不代表同一使用者下所有程式均無法取得，也不取代 Windows 帳號隔離。
- 進階設定獨立保存上次的輔助 SFTP、Proxy 及傳輸選項；選擇另一個主連線不會重置進階設定。登入路徑改變時可能需要重新輸入密碼。
- 上傳和下載對話框獨立記住上一次確認的本機資料夾。HTTP URL 下載共用下載位置；消失、不安全的路徑會回退。

## 工作視窗與主題

點連線控制台的圖示，按需開啟本機、遠端、傳輸狀態、狀態紀錄或進階設定。各視窗可獨立排列。

- 拖曳標題列到其他 MS-SFTP 視窗或已吸附組合的外側邊緣；放開即可吸附。按住 Alt 放開略過吸附。
- 拖離吸附組合恢復原有尺寸；第三、第四個視窗可補成格狀配置。
- 淺色、深色、跟隨系統三種主題同步至內建視窗。
- 介面提供繁體中文、English、日文及加泰隆尼亞文。

## 系統匣與結束程式

關閉主視窗會隱藏工作區，程式與正在進行的傳輸仍在背景執行。按兩下通知區圖示還原；右鍵選單可開啟工作視窗或選擇退出。退出時如有工作，確認後會要求取消，等待現有 I/O 安全結束；不應強制結束進程來清理暫存。
