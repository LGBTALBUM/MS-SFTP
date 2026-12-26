# MS SFTP

![MS-SFTP — Multi-Stream SFTP](Assets/MS-SFTP-GH-Banner.png)

**Multi-Stream File Transfer · Windows · .NET 10 · WebView2**

MS SFTP 是 Windows 圖形化檔案傳輸工具，支援 SFTP 多連線分塊傳輸，以及 FTP／FTPS 和 WebDAV（SMB 暫停支援）。介面使用獨立的連線、本機、遠端、傳輸狀態與紀錄視窗。

目前原始碼版本為 **1.8.3.2**。歷史變更見 [CHANGELOG.md](CHANGELOG.md)，安裝程式見 [Releases](https://github.com/SIACONE-ART/MS-SFTP/releases)。

- 視窗吸附：將標題列拖到另一個 MS-SFTP 視窗或已吸附組合外側邊緣，放開滑鼠後自動排列；按住 Alt 放開可略過吸附。拖離組合時恢復吸附前的尺寸；3 窗組合可由第四窗補成 2 × 2 格子。

## 功能

- 多筆主連線：勾選「儲存登入資料」並成功登入，即可新增或更新 Primary Host、Port、Username、密碼及協定；從清單切換或刪除所選連線。密碼由 DPAPI 保護。
- 進階設定「套用並儲存」獨立記住最後一次設定（輔助 SFTP、Proxy 及傳輸參數），不隨主連線切換。若登入路徑不同，需重新輸入密碼。

- 系統匣：主視窗關閉後隱藏工作區、保留傳輸；按兩下通知區圖示還原，右鍵開啟獨立視窗或退出程式。退出時若有工作，確認後安全取消並等待 I/O 結束。

- 傳輸顯示：表格（預設）、格子、線條、簡潔四種模式，傳輸中可即時切換；本機與遠端仍可選取／排序目前資料夾內的檔案。
- Quick Look：本機／遠端單檔選取後按 Space 或眼睛圖示，預覽靜態圖片、純文字、音訊與影片；圖片／影片可縮放（25–400%），文字可調整字級（50–300%），Space / Esc 關閉。見 [快速預覽](docs/QUICK-LOOK-1.6.3.md) 與 [影音預覽](docs/QUICK-LOOK-MEDIA-1.6.4.md)。

- 獨立命令列工具 MS-SFTP-cli.exe：HTTP(S) 下載、SFTP get/put/ls、多連線、自動化 JSON 及完整 `--help` / `-h`。見 [CLI 使用方法](docs/CLI-1.6.2.md)。

- 全域淺色／深色／跟隨系統主題，所有內建視窗同步。

- SFTP 單檔多 TCP、區塊重試、自適應連線及小檔案共享佇列。
- HTTP(S) Direct Download：獨立 WebView2 URL 視窗，不需登入，支援強 ETag 驗證的 Range 多流及續傳；見 [HTTP Direct Download](docs/HTTP-DIRECT-1.6.md)。
- MTSG v0.1.2（HTTP/3 / QUIC）實驗性直連、資料權杖與憑證指紋驗證、Windows 10 Go QUIC 相容後端；見 [MTSG](docs/MTSG-1.8.3.md)。
- SMB、FTP／FTPS、WebDAV HTTP／HTTPS。WebDAV 支援小檔案並行；SMB 自 1.8.2.1 暫停支援。
- 遠端工具列可開啟 Windows 多檔上傳選擇器，或為選取的檔案開啟「另存新檔」。選取資料夾時可指定下載目的目錄。
- 清單排序、欄寬調整、本機與 SFTP 檔案管理、目錄遞迴複製，以及 Explorer 拖放。
- 符合條件的 SFTP 小檔案目錄可經明確授權使用 SSH Exec 封裝傳輸。下載暫存與拖出保留安全標記。
- SHA-256 四種驗證策略（關閉、完整回讀、伺服器端、Auto）、SFTP 下載續傳、雙 SFTP 端點及 Proxy。
- 繁體中文、English、日文與加泰隆尼亞文介面。

## 安裝與連線

1. 在 Releases 選擇符合 Windows 架構的 x64、x86 或 ARM64 Setup.exe，並用同頁的 SHA256SUMS.txt 核對檔案。
2. 安裝程式可能提示安裝 Microsoft Edge WebView2 Runtime。安裝程式目前未簽章，請先核對來源。
3. 開啟程式，選擇協定，填入主機、埠與登入資料。SFTP 預設 22、SMB 445、FTP／FTPS 21、HTTP 80、HTTPS 443。
4. SMB 填寫共享名稱，WebDAV 填寫服務根路徑，例如 `/dav/`。SFTP 可選用本機私鑰。
5. 首次 SFTP 連線請透過可信管道核對主機指紋。雙端點各自核對，已儲存指紋變更時會拒絕連線。

Windows 版本與架構範圍見 [Windows 相容性](docs/WINDOWS-COMPATIBILITY.md)。安裝程式最低要求 Windows 10 build 17763（版本 1809）；這是技術安裝門檻，不代表該版本的所有 Windows Edition 都在 Microsoft .NET 10 正式支援範圍內。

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
| 輔助 SFTP | 可分別填 IPv6 與 IPv4 主機。兩端須使用同一可信儲存後端與登入資料。以實測區塊速率及失敗記錄自動分配 Worker，不再固定奇偶數。實際 WAN 分流仍由系統及路由器決定。 |
| Proxy | 支援 Direct、SOCKS5、HTTP Proxy。SMB 使用 Windows 網路堆疊。 |
| SHA-256 | Disabled / Full Readback / Server-side / Auto。Auto 優先伺服器摘要，不可用時改用完整回讀（額外下載整檔）；雙端點、已恢復的續傳及安全移動仍須驗證。 |
| 下載斷點續傳 | 適用於符合條件的 SFTP 本機下載，續傳完成強制整檔驗證。 |
| SSH Exec 封裝 | 預設關閉。只在信任且支援該功能的服務端啟用。 |

下載不覆寫既有目的檔。Windows 目的地需支援 Zone.Identifier；無法標記時停止提交。含不可見格式或方向控制字元的檔名會被拒絕。SMB 暫停支援；本機面板不接受 UNC 或網路磁碟。FTP 與 HTTP WebDAV 會明文傳輸，優先使用加密協定。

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

### SHA-256 驗證策略（1.7.0.5）

進階設定的 SHA-256 選單會隨「套用並儲存」保存；舊版勾選值自動映射至原本的關閉／回讀／伺服器端策略，不會默默切換至 Auto。

- **Disabled**：普通傳輸不驗證。雙 SFTP 端點即使選關閉仍會強制完整回讀；恢復既有區塊或安全移動的檢查也不會省略。
- **Full Readback**：下載或回讀整個遠端檔案並計算完整 SHA-256。
- **Server-side**：優先使用 SSH Exec `sha256sum` 或 FTP 服務端 SHA-256。GUI 在摘要操作不可用時，可選擇重試同一摘要一次、改用完整回讀或停止任務；不重新傳輸已完成的資料。CLI 僅回報錯誤。
- **Auto**：明確允許在摘要操作不可用時直接改用完整回讀；不會因摘要不一致、Host Key／認證失敗或取消而降級。
- 上傳用空暫存檔檢查 SSH Exec；不大於 1 MiB 的下載以指定檔案預檢。大型唯讀下載只先檢查指令路徑，不會為預檢額外讀完整檔案。SFTP 最終摘要時間限制為 5 分鐘加每 2 MiB 一秒，且不超過任務總期限。
- SHA-256 進度與資料傳輸分開顯示。服務端摘要通常沒有可取得的百分比，因此使用不確定進度，不虛報 100%。
- 已存在的下載續傳暫存識別不受驗證策略影響。若驗證失敗且保留了 `.part`／`.journal`，維持來源、目的及 Chunk 設定，重新提交同一續傳任務即可重用完成區塊。Hash 不一致會清除區塊完成標記，以避免錯誤提交。
- CLI：`--verify --auto-hash` 明確允許回讀 fallback；`--verify --server-hash` 不會自動 fallback。雙端點會強制驗證。

### 上次選擇的資料夾（1.7.0.7）

原生上傳、下載對話框分別記住上一次確認的本機資料夾，包含重啟程式後。單檔案、資料夾、HTTP(S) URL 下載共用下載位置。已刪除或不安全的資料夾會退回本機瀏覽位置或 Windows 預設；UNC 及網路磁碟不會自動重新開啟。

### SFTP 驗證連線恢復（1.7.0.8）

大型傳輸與 SSH Exec 摘要期間不再保留閒置的 SFTP 控制連線。完整回讀及最終提交前的唯讀檢查可重新建立已驗證的 Primary 連線；只重試暫時性連線錯誤，不重送提交、重新命名或刪除操作。既有斷點續傳識別不變。

### 自動端點調度（1.7.1.0）

- 輔助 SFTP 未設定時維持單端點；設定時，兩個已驗證的端點自動分配區塊，不依據 Worker ID 或 IP 版本。
- 以區塊速率的平滑估計、忙碌數及連線失敗冷卻選擇下一個端點；優先保留可用連線，定期重新探測閒置路徑。
- 主視窗小檔案批次共享調度資訊；GUI/CLI 大檔案共用傳輸引擎。控制連線與完整回讀仍以 Primary 為準。
- 傳輸頁顯示 P1/P2 當前 Worker 數及實際 Payload 速率；不表示已確認的 WAN 出口或 RTT。
- 保留獨立 Host Key、共同儲存空間檢查、強制 SHA-256 與既有重試/提交規則。無虛擬網卡、無路由表變更。

### 來源位址池與網路路徑診斷（1.7.2.0）

進階設定 → **網路路徑診斷** → 掃描來源位址。顯示介面、來源 IP、Windows PrefixLength、DAD 狀態、取得方式、預設閘道與 IPv6 /64 比較群組。Preferred、介面 Up、可用的 unicast 位址才納入候選；保留被排除項目供診斷。

連線至已驗證的直連 SFTP 後，可按「測試 TCP 路徑」，使用不同候選來源 IP 建立短暫 TCP 連線，只測連線耗時，不登入、不傳檔、不測第三方服務、不修改網路。若使用 Proxy 則禁用此 GUI 測試。

CLI 亦可使用 `MS-SFTP-cli network`（純本機、JSON）或 `MS-SFTP-cli network --host server.example --port 2022`（明確直連探測）。詳見 [網路路徑診斷](docs/NETWORK-1.7.2.md)。

此版仍沿用 1.7.1 的端點自動調度，真正的傳輸 Socket Binding 留待後續版本；TCP 探測成功不代表不同 WAN 或通過 SSH 身分驗證。

### 實驗性網路功能（1.8.2.0）

進階設定 → **網路路徑診斷**。此分支永久維持實驗性質，不進入正式傳輸預設。比較 Windows 自動選址與現有來源 IP 的短暫 TCP 連線結果及耗時；區分全域 IPv6、ULA 與 /64 比較群組。不同來源不等於不同 WAN，實際公網來源需由服務端確認。

不建立任何網卡、不改動 IP、路由、Metric、DNS 或 Proxy；不為瀏覽器或其他應用設定代理或攔截流量。1.8.1 的 Hyper-V 建卡入口已停用，1.8.2.1 移除自我提權及舊 lease 清理代理；如需清理，請自行從管理員終端核對舊介面。Wintun 是 L3 TUN，尚未啟用；若未來實驗，需要可路由的隧道對端及明確的 IPv6 位址／前綴分配。詳見 [實驗性網路功能](docs/NETWORK-1.8.2.md)。
