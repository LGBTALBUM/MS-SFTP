# 命令列工具（MS-SFTP-cli）

[返回首頁](Home)

CLI 是獨立的 Windows 主控台程式，與 GUI 共用傳輸引擎，但不啟動 GUI／WebView2，也不讀取 GUI 保存的登入資料。安裝目錄內的 `cli\MS-SFTP-cli.exe` 預設不會自動加入 PATH；可使用完整路徑或 cd 至該目錄。

## 指令與 Help

```powershell
.\MS-SFTP-cli.exe --help
.\MS-SFTP-cli.exe -h
.\MS-SFTP-cli.exe --version
.\MS-SFTP-cli.exe get --help
.\MS-SFTP-cli.exe network -h
```

| 指令 | 功能 |
| --- | --- |
| http | 下載單一 HTTP(S) 檔案 |
| get | 單一 SFTP 檔案下載 |
| put | 單一 SFTP 檔案上傳 |
| ls | SFTP 目錄清單（JSON） |
| network | 來源位址清單及明確選擇的 TCP 探測 |

不支援 FTP／FTPS、WebDAV、SMB、批次、遞迴資料夾及封裝 CLI 傳輸；一般 CLI 傳輸不覆寫目的檔、不刪除來源。

## HTTP(S)

```powershell
.\MS-SFTP-cli.exe http --url "https://example.org/file.zip" --output "D:\Downloads\file.zip" --workers 12 --chunk 16 --resume
```

目的父目錄必須已存在。如果 URL 含私密 query、token，請由腳本或 secret manager 注入 `MS_SFTP_URL`，使用 `--url-env`，避開命令列及 shell history：

```powershell
# 先由可信來源注入 MS_SFTP_URL 及可信雜湊 $expectedHash
.\MS-SFTP-cli.exe http --url-env --output "file.zip" --sha256 $expectedHash
Remove-Item Env:MS_SFTP_URL -ErrorAction SilentlyContinue
```

`--url` 與 `--url-env` 二選一；`--sha256` 為 64 位 HEX，避免回讀；`--verify` 若未提供預期雜湊則完整回讀。HTTP 安全邊界同 [HTTP Direct Download](HTTP-Direct-Download)。

## SFTP

先透過可信外部管道取得真實 SSH Host Key 指紋，以 `$pin` 代入完整 OpenSSH SHA256:... 字串（不得用範例指紋）。

```powershell
.\MS-SFTP-cli.exe ls --host server.example --user alice --host-key $pin --remote /
.\MS-SFTP-cli.exe get --host server.example --user alice --host-key $pin --remote /data/file.zip --output file.zip --workers 12 --resume --verify
.\MS-SFTP-cli.exe put --host server.example --user alice --host-key $pin --remote /data/new.zip --input file.zip --verify
```

SSH 預設 22，可用 `--port` 自訂。使用絕對遠端路徑，除 ls 的根目錄外不允許結尾斜線。互動主控台預設不回顯密碼；自動化使用 `MS_SFTP_PASSWORD`。私鑰可用 `--key C:\path\id_ed25519`，加密私鑰通行片語亦透過該環境變數注入。不支援命令列明文密碼。

## 參數

| 參數 | 說明 |
| --- | --- |
| `--workers N` | 1–64，預設 8 |
| `--chunk MIB` | 1–256 MiB，預設 16 |
| `--verify` | 整檔 SHA-256；一般預設關閉 |
| `--resume` | 下載續傳；恢復既有區塊強制驗證 |
| `--fixed` | SFTP 關閉自適應 Worker 限制 |
| `--server-hash` | SFTP Server-side SHA-256，須加 --verify |
| `--auto-hash` | SFTP 優先伺服器摘要，允許完整回讀；須加 --verify，不與 --server-hash 同用 |
| `--secondary-host`／`--secondary-port`／`--secondary-host-key` | SFTP 雙端點，同可信儲存後端；各自核對指紋，強制驗證 |
| `--proxy-kind` | direct（預設）、http、socks5 |
| `--proxy-host`／`--proxy-port` | 啟用 Proxy 時必填，Port 1–65535 |
| `--proxy-user` | 可選帳號；密碼從 MS_SFTP_PROXY_PASSWORD 取用 |
| `--quiet` | 隱藏週期性進度，保留錯誤及清理警告 |

各指令只接受對應選項，請以 `<command> --help` 為準。CLI 雙端點即使未明確加 --verify，也會強制完整性驗證。

環境變數仍可能被具相應權限的程式讀取，不是秘密保險庫。使用完畢清除密碼／通行片語／URL 等變數，勿直接存入腳本。

## 網路診斷

```powershell
.\MS-SFTP-cli.exe network
.\MS-SFTP-cli.exe network --host server.example --port 2022
```

無 host 時只讀本機資訊；指定 host 時發起有上限的 TCP 探測，不做 SSH 認證、不使用 Proxy、不傳輸內容或改動網路。見 [實驗性網路診斷](Network-Diagnostics)。

## 自動化及退出碼

一般傳輸 stdout 回傳一行 JSON；進度、錯誤及提示走 stderr。ls 與 network 回傳 JSON；help/version 為文字。Ctrl+C 要求合作式取消，同步 I/O 可能等 timeout 才完成。

```powershell
$result = .\MS-SFTP-cli.exe http --url-env --output "file.zip" --quiet | ConvertFrom-Json
$code = $LASTEXITCODE
if ($code -ne 0) { throw "MS-SFTP failed (exit $code)" }
$result.bytes
```

| Exit code | 含義 |
| ---: | --- |
| 0 | 成功 |
| 2 | 參數或本機目的路徑衝突 |
| 3 | SSH Host Key／認證失敗 |
| 4 | 傳輸、IO 或期限失敗 |
| 5 | 提交／暫存狀態不完整，先檢查後重試 |
| 130 | Ctrl+C 取消（若提交狀態不完整，5 優先） |

CLI 與 GUI 遵守同一資源限制設定檔，但目前磁碟預留只在程序內共享；不要在低空間磁碟同時大量啟動 CLI 和 GUI。CLI 不會修改 GUI 登入、主題、路由或 Windows 網路設定。
