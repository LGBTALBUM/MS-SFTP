# MS SFTP

![MS-SFTP — Multi-Stream SFTP](Assets/MS-SFTP-GH-Banner.png)

**Multi-Stream File Transfer · Windows · .NET 10 · WebView2**

MS SFTP 是 Windows 圖形化檔案傳輸工具，支援 SFTP 多連線分塊傳輸，以及 SMB、FTP／FTPS 和 WebDAV。介面使用獨立的連線、本機、遠端、傳輸狀態與紀錄視窗。

目前原始碼版本為 **1.7.0.3**。歷史變更見 [CHANGELOG.md](CHANGELOG.md)，安裝程式見 [Releases](https://github.com/LGBTALBUM/MS-SFTP/releases)。

- 視窗吸附：將標題列拖到另一個 MS-SFTP 視窗或已吸附組合外側邊緣，放開滑鼠後自動排列；按住 Alt 放開可略過吸附。拖離組合時恢復吸附前的尺寸；3 窗組合可由第四窗補成 2 × 2 格子。

## 功能

- 系統匣：主視窗關閉後隱藏工作區、保留傳輸；按兩下通知區圖示還原，右鍵開啟獨立視窗或退出程式。退出時若有工作，確認後安全取消並等待 I/O 結束。

- 傳輸顯示：表格（預設）、格子、線條、簡潔四種模式，傳輸中可即時切換；本機與遠端仍可選取／排序目前資料夾內的檔案。
- Quick Look：本機／遠端單檔選取後按 Space 或眼睛圖示，預覽靜態圖片、純文字、音訊與影片；圖片／影片可縮放（25–400%），文字可調整字級（50–300%），Space / Esc 關閉。見 [快速預覽](docs/QUICK-LOOK-1.6.3.md) 與 [影音預覽](docs/QUICK-LOOK-MEDIA-1.6.4.md)。

- 獨立命令列工具 MS-SFTP-cli.exe：HTTP(S) 下載、SFTP get/put/ls、多連線、自動化 JSON 及完整 `--help` / `-h`。見 [CLI 使用方法](docs/CLI-1.6.2.md)。

- 全域淺色／深色／跟隨系統主題，所有內建視窗同步。

- SFTP 單檔多 TCP、區塊重試、自適應連線及小檔案共享佇列。
- HTTP(S) Direct Download：獨立 WebView2 URL 視窗，不需登入，支援強 ETag 驗證的 Range 多流及續傳；見 [HTTP Direct Download](docs/HTTP-DIRECT-1.6.md)。
- SMB、FTP／FTPS、WebDAV HTTP／HTTPS。WebDAV 支援小檔案並行；SMB 連線由 Windows 管理。
- 遠端工具列可開啟 Windows 多檔上傳選擇器，或為選取的檔案開啟「另存新檔」。選取資料夾時可指定下載目的目錄。
- 清單排序、欄寬調整、本機與 SFTP 檔案管理、目錄遞迴複製，以及 Explorer 拖放。
- 符合條件的 SFTP 小檔案目錄可經明確授權使用 SSH Exec 封裝傳輸。下載暫存與拖出保留安全標記。
- 可選 SHA-256 完整回讀或伺服器端驗證、SFTP 下載續傳、雙 SFTP 端點及 Proxy。
- 繁體中文、English、日文與加泰隆尼亞文介面。

## 安裝與連線

1. 在 Releases 選擇符合 Windows 架構的 x64、x86 或 ARM64 Setup.exe，並用同頁的 SHA256SUMS.txt 核對檔案。
2. 安裝程式可能提示安裝 Microsoft Edge WebView2 Runtime。安裝程式目前未簽章，請先核對來源。
3. 開啟程式，選擇協定，填入主機、埠與登入資料。SFTP 預設 22、SMB 445、FTP／FTPS 21、HTTP 80、HTTPS 443。
4. SMB 填寫共享名稱，WebDAV 填寫服務根路徑，例如 `/dav/`。SFTP 可選用本機私鑰。
5. 首次 SFTP 連線請透過可信管道核對主機指紋。雙端點各自核對，已儲存指紋變更時會拒絕連線。

## 日常操作

- 開啟「本機」與「遠端」視窗，雙擊資料夾進入，單擊選取，Ctrl／Shift 可多選。
- 遠端工具列的上傳圖示可選取本機檔案，下載圖示可指定另存位置。多檔下載會逐一詢問；取消任一對話框會取消整批。
- 本機與 SFTP 的檔案管理工具列可剪下、複製、貼上、重新命名、刪除及新增資料夾。請確認選取項目，資料夾不提供遞迴刪除。
- 也可將檔案拖入遠端原生拖放區。從遠端拖出至 Explorer 時先準備本機暫存，完成後拖曳底部區域。暫存可重複使用並依 TTL 回收，確認接收端已讀取完畢後可手動清除。
- 點欄名排序，拖曳分隔線調整欄寬。在「傳輸狀態」查看進度，在「狀態紀錄」查看錯誤。

## 進階設定與安全

透過控制台右側齒輪開啟進階設定。路由設定需先中斷連線才能修改，閒置時可調整傳輸參數。

| 設定 | 說明 |
|---|---|
| 上傳／下載連線、Chunk | 控制 SFTP 資料 Worker 上限及區塊大小；實際連線數依工作與策略調整。 |
| 輔助 SFTP | 可分別填 IPv6 與 IPv4 主機。兩端須使用同一可信儲存後端與登入資料。WAN 分流由系統及路由器決定。 |
| Proxy | 支援 Direct、SOCKS5、HTTP Proxy。SMB 使用 Windows 網路堆疊。 |
| SHA-256 | 完整回讀會增加下載流量。伺服器端摘要需明確啟用且由服務端支援。 |
| 下載斷點續傳 | 適用於符合條件的 SFTP 本機下載，續傳完成強制整檔驗證。 |
| SSH Exec 封裝 | 預設關閉。只在信任且支援該功能的服務端啟用。 |

下載不覆寫既有目的檔。Windows 目的地需支援 Zone.Identifier；無法標記時停止提交。含不可見格式或方向控制字元的檔名會被拒絕。SMB 需能確認簽署或加密。FTP 與 HTTP WebDAV 會明文傳輸，優先使用加密協定。

登入資料儲存使用目前 Windows 使用者的 DPAPI。完整限制與安全測試見 [SECURITY-TESTS.md](SECURITY-TESTS.md)。本機資源限制可參考 [transfer-limits.example.json](transfer-limits.example.json)，設定檔位於 `%LOCALAPPDATA%\MS-SFTP\transfer-limits.json`。

## 從原始碼建置

需要 Windows、.NET 10 SDK 及 WebView2 Evergreen Runtime。開發與前端測試另需 Node.js，Linux 封裝測試需 Python 3。

```powershell
dotnet restore MS-SFTP.csproj
dotnet build MS-SFTP.csproj -c Release
dotnet run --project MS-SFTP.csproj -c Release
```

自包含發行範例

```powershell
dotnet publish MS-SFTP.csproj -c Release -r win-x64 --self-contained true -o .\bin\release-bundle
dotnet publish MS-SFTP.csproj -c Release -r win-x64 --self-contained true -p:CliBuild=true -o .\bin\release-bundle\cli
.\bin\release-bundle\cli\MS-SFTP-cli.exe --help
```

保留完整 publish 目錄（含 cli 子目錄）。安裝版 CLI 位於安裝資料夾的 cli 子目錄，預設不修改 PATH。可依目標架構改用 `win-x86` 或 `win-arm64`。自包含發行包含 .NET Runtime，仍需要 WebView2 Runtime。

## 專案結構

```text
src/                         C# 應用程式與傳輸、安全邏輯
wwwroot/                     嵌入式 WebView2 介面及語系
Assets/                      應用程式圖示
tests/                       C#、前端與封裝回歸測試
installer/                   Inno Setup 與建置腳本
.github/workflows/           GitHub Actions
MS-SFTP.csproj               主專案
```

`src/` 內的程式由主專案明確納入編譯。WebView2 資源編入 Assembly，測試專案參照根目錄的主專案。

## 測試與發行

HTTP 直連下載請見 [HTTP Direct Download](docs/HTTP-DIRECT-1.6.md)。Windows 驗收見 [發行清單](docs/RELEASE-CHECKLIST-1.5.1.md) 與 [1.5.2 安全修補](docs/SECURITY-1.5.2.md)。版本一致性可執行 `./scripts/Test-ReleaseMetadata.ps1`。

```powershell
./tests/Run-SecurityTests.ps1
dotnet package list --project MS-SFTP.csproj --vulnerable --include-transitive
python tests/packed-helper-tests.py
```

GitHub Actions 先執行回歸及套件檢查，再建置 x64、x86、ARM64 安裝程式。推送 main 後，工作流程依專案版本建立 tag 與 Release，並附 SHA256SUMS.txt。已有同名 Release 時會跳過。詳細規則見 [RELEASE-AUTOMATION.md](RELEASE-AUTOMATION.md)。

## 疑難排解

- SSH identification 提前關閉時，檢查主機、埠、Proxy 和服務端日誌。尚未收到識別字串就無法取得指紋。
- WebDAV 中斷時查看狀態紀錄中的階段及底層例外，並檢查反向代理逾時與大小限制。結果不明的上傳需先檢查遠端暫存。
- 續傳留下的 `.part` 和 `.journal` 是一組。若確定放棄續傳，先停止相關工作再清理。
- 回報問題時請附版本、協定與重現步驟，並遮蔽帳號、主機及私人路徑。請勿附密碼或私鑰。
