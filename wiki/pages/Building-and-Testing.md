# 建置、測試與發行

[返回首頁](Home)

## 環境

MS-SFTP 為 C#／WinForms／WebView2，目標 Framework 為 `net10.0-windows10.0.17763.0`。安裝程式最低 build 17763（Windows 10 1809）；不支援 1709／1803 或更舊系統。Windows 11 為主要目標；Windows 10 的實際相容性以 Edition、.NET 10、WebView2 及安全更新支援範圍為準，安裝門檻不等於 Microsoft 正式支援。

- Windows、.NET 10 SDK、WebView2 Runtime 用於 GUI / C# 測試。
- Node.js 用於前端回歸測試。
- Python 3 用於封裝 Helper 測試。
- 安裝包使用 Inno Setup。自包含建置涵蓋 x64、x86、ARM64；仍需 WebView2 Runtime。

## 建置

```powershell
dotnet restore MS-SFTP.csproj --locked-mode
dotnet build MS-SFTP.csproj -c Release --no-restore
dotnet run --project MS-SFTP.csproj -c Release
```

自包含 GUI 與 CLI 範例：

```powershell
dotnet publish MS-SFTP.csproj -c Release -r win-x64 --self-contained true -o .\bin\release-bundle
dotnet publish MS-SFTP.csproj -c Release -r win-x64 --self-contained true -p:CliBuild=true -o .\bin\release-bundle\cli
.\bin\release-bundle\cli\MS-SFTP-cli.exe --help
```

需要其他架構時兩次 publish 改用相同 RID（win-x86 或 win-arm64），保留完整輸出目錄。

## 回歸測試

```powershell
.\tests\Run-SecurityTests.ps1
python tests/packed-helper-tests.py
dotnet package list --project MS-SFTP.csproj --vulnerable --include-transitive
.\scripts\Test-ReleaseMetadata.ps1
```

1.8.2.1 已知測試情況：531 keys × 4 locales、2,000 前端生成案例以及 Python 封裝檢查通過。原始 Windows 修補版為 42 passed、5 failed（提交 Error 87）。後續 rename hotfix 加入跨目錄覆寫與碰撞檢查；目標為 48 passed、0 failed，但此頁更新時尚未收到該次 Windows 實機完整結果。應以實際 CI 與實機紀錄為準。

發行前應至少確認：

- [ ] Windows GUI 非管理員啟動、系統匣、吸附、WebView2 與安裝。
- [ ] x64／x86／ARM64 建置及實際裝置相容性。
- [ ] SFTP、FTP／FTPS、WebDAV 及 HTTP Direct 上下載、續傳和中斷。
- [ ] MOTW 及長路徑、同／跨目錄句柄提交、碰撞、經確認覆寫與資料夾合併，含 rename hotfix。
- [ ] SSH Host Key 不符、HTTP Redirect、JPEG 格式拒絕及 SMB 禁用。
- [ ] 實驗性網路診斷不建立網卡、不改路由或 DNS、不需要 UAC。
- [ ] CLI 的 help、exit code、JSON、安全取消與實際傳輸。
- [ ] WebView2 影音解碼、縮放、真實 Explorer 拖放及異常退出。

前端／Helper 測試與架構建置不代替 Windows 原生 API、不同檔案系統、正式服務端或競態測試。

## 發行

GitHub Actions 將先執行回歸與套件檢查，再建置多架構安裝程式並生成校驗碼。Release 自動化基於專案版本檔案；已有同名 Release 時跳過，不代表同版本 hotfix 會自動替換原有產物。發行前維護者應核對版本、CI、校驗碼及簽章情況。

詳細參考 [RELEASE-AUTOMATION.md](https://github.com/SIACONE-ART/MS-SFTP/blob/main/RELEASE-AUTOMATION.md) 和 [SECURITY-TESTS.md](https://github.com/SIACONE-ART/MS-SFTP/blob/main/SECURITY-TESTS.md)；舊版文件可能包含歷史 SMB／Hyper-V 行為，以本版限制為準。
