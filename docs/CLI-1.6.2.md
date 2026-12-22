# MS-SFTP CLI 1.6.2.0

CLI 為獨立的 Windows 主控台程式，與 GUI 共用同一個 C# 專案及既有傳輸引擎，不會開啟 GUI 或 WebView2。安裝程式自 1.6.2.0 起將 CLI 放在安裝目錄的 `cli\MS-SFTP-cli.exe`。首次版本不會替你修改 PATH；在 PowerShell 可用完整路徑或進入該目錄後使用 `.\MS-SFTP-cli.exe`。

## Help / Version

```powershell
.\MS-SFTP-cli.exe --help
.\MS-SFTP-cli.exe -h
.\MS-SFTP-cli.exe --version
.\MS-SFTP-cli.exe http -h
.\MS-SFTP-cli.exe get --help
.\MS-SFTP-cli.exe put -h
.\MS-SFTP-cli.exe ls --help
```

Help 以英文提供，兩個 help 別名等價，無參數亦顯示全域說明。

## HTTP(S) 下載

```powershell
.\MS-SFTP-cli.exe http --url "https://example.org/file.zip" --output "D:\Downloads\file.zip" --workers 12 --chunk 16 --resume
```

HTTP 僅在驗證強 ETag 及 Range 回應後使用多流；不支援則回退單流。HTML、非法重新導向及變更的 Range 會拒絕。目的父資料夾必須存在，檔案不可已存在。

帶有簽名或 token 的 URL 應透過環境變數傳入，避免出現在程序命令列或 shell history：

```powershell
# 由腳本或 secret manager 將 URL 注入 MS_SFTP_URL
.\MS-SFTP-cli.exe http --url-env --output "file.zip" --sha256 $expectedHash
Remove-Item Env:MS_SFTP_URL -ErrorAction SilentlyContinue
```

`--sha256` 接受 64 位 HEX 字元；有可信預期雜湊時無須完整回讀。`--verify` 在未提供預期雜湊時執行完整遠端回讀。兩者皆可與續傳搭配。

## SFTP

須透過可信外部管道取得 SSH 伺服器的 OpenSSH SHA-256 Host Key 指紋，CLI 不會自動信任新指紋，也不修改 GUI 的 known-hosts 檔案或 DPAPI 憑證。

```powershell
# $pin 為已確認的完整 SHA256:... 指紋，非範例文字
.\MS-SFTP-cli.exe ls --host server.example --user alice --host-key $pin --remote /
.\MS-SFTP-cli.exe get --host server.example --user alice --host-key $pin --remote /data/file.zip --output file.zip --workers 12 --resume --verify
.\MS-SFTP-cli.exe put --host server.example --user alice --host-key $pin --remote /data/new.zip --input file.zip --workers 12 --verify
```

預設 SSH 22；`--port` 自訂。登入預設於互動主控台不回顯地輸入密碼，或由自動化環境提供 `MS_SFTP_PASSWORD`。私鑰可加 `--key C:\path\id_ed25519`；未設定環境變數時嘗試無密碼私鑰，若加密則須注入 passphrase 至 `MS_SFTP_PASSWORD`。不支援命令列明文密碼參數。

SFTP 多流預設自適應，`--fixed` 關閉自適應限制（實際 worker 不超過分塊數）。雙端點需明確提供 `--secondary-host`、`--secondary-host-key` 及可選 `--secondary-port`，必須啟用 `--verify`。確認兩個端點確實指向同一儲存空間。普通 SHA-256 驗證會回讀遠端檔案，若自行選用 `--server-hash`，則透過既有 SHA-256 SSH exec 機制（需要授權與相容伺服器）；不支援時拒絕，不會靜默放寬。

## 參數及資源限制

| 參數 | 預設 | 說明 |
|---|---|---|
| --workers | 8 | 1–64 |
| --chunk | 16 | 1–256 MiB |
| --verify | off | SHA-256 驗證 |
| --resume | off | 只適用下載 |
| --quiet | off | 不顯示定期進度；保留錯誤及清理警告 |
| --proxy-kind | direct | http / socks5 可指定 |
| --proxy-host / --proxy-port | — | 使用 Proxy 必填，Port 為 1–65535 |
| --proxy-user | — | Proxy 帳號，密碼由 MS_SFTP_PROXY_PASSWORD 注入 |

CLI 不讀取 GUI 的登入設定，不會自動使用系統 Proxy。環境變數仍可能被其他具有相應程序存取權限的程式讀取；勿儲存於腳本或歷史記錄，使用完畢清除。

沿用 `%LOCALAPPDATA%\MS-SFTP\transfer-limits.json`、磁碟保留、傳輸 Deadline、路徑驗證與下載 MOTW。預設只允許正常磁碟路徑，不支援 UNC、裝置路徑及 ADS。檔案不得覆寫、來源不得刪除。CLI 不更改 GUI 的主題或設定。

資源預留仍是**程序內**共享：不要同時啟動大量 CLI 程序或與 GUI 競爭同一低空間磁碟，尚未提供跨程序容量配額。初版只支援單檔 SFTP/HTTP 及 SFTP 目錄列表；FTP、FTPS、SMB、WebDAV、遞迴/批次、封裝傳輸及 session/profile 管理仍由 GUI 使用。

## 自動化

一般傳輸 stdout 僅回傳一行 JSON，進度、提示與錯誤走 stderr；help/version 為文字。ls 成功回傳 JSON entries 陣列。使用 Ctrl+C 要求取消；SSH 連線與正在執行的同步操作可能需要等待既有 timeout。已開始的提交不會盲目重試，若退出碼 5 請先檢查目的與暫存檔。

```powershell
$result = .\MS-SFTP-cli.exe http --url-env --output "file.zip" --quiet | ConvertFrom-Json
$code = $LASTEXITCODE
if ($code -ne 0) { throw "MS-SFTP failed (exit $code)" }
$result.bytes
```

| Exit code | Meaning |
|---|---|
| 0 | 成功 |
| 2 | 參數或本機目的路徑衝突 |
| 3 | SSH host key / authentication 失敗 |
| 4 | 傳輸／IO／deadline 失敗 |
| 5 | 提交或暫存狀態不完整，先檢查再重試 |
| 130 | Ctrl+C 已取消（若提交狀態不完整則 5 優先） |

## 自行編譯

從原始碼在 Windows .NET 10：

```powershell
dotnet publish MS-SFTP.csproj -c Release -r win-x64 --self-contained true -o .\bin\release-bundle
dotnet publish MS-SFTP.csproj -c Release -r win-x64 --self-contained true -p:CliBuild=true -o .\bin\release-bundle\cli
.\bin\release-bundle\cli\MS-SFTP-cli.exe -h
.\scripts\Test-Cli.ps1 -Path .\bin\release-bundle\cli\MS-SFTP-cli.exe
```

CLI 使用 console subsystem，避免 WinExe 在 CMD 下不能同步等待及回傳退出碼的情況。若要建置 x86 或 ARM64，兩個 publish 皆改為相同 RID。保留整個輸出目錄；安裝器建置必須同時包含 GUI 及 CLI。
