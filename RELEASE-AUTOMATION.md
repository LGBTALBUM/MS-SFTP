# Windows 發布流程

## 自動發布

將變更推到 main，GitHub Actions 會先執行安全回歸及依賴檢查，再產生三個 Windows 安裝程式。版本取自 MS-SFTP.csproj 的 Version，例如 1.4.4.0 對應 tag v1.4.4.0。

- 發布成功後，GitHub Releases 會有 x64、x86、ARM64 的 Setup.exe 與 SHA256SUMS.txt。
- 已有同名 Release 時會跳過。若只有同名 tag 且指向其他 commit，流程會停止並要求更新版本。
- 推送 v* tag 也可觸發，tag 必須與專案版本完全一致。手動執行 workflow 時請選 main。
- 需要 GitHub Actions 的 contents: write 權限。若組織規則禁止建立 tag 或 Release，請調整儲存庫政策。
- Pull request 僅執行測試，不建立公開 Release。

## 安裝程式

使用 Inno Setup 6.3.3。每個架構各有固定安裝識別與獨立的使用者安裝目錄，可同架構升級及解除安裝。安裝時若缺少 WebView2 Runtime，會詢問並執行內附的 Microsoft Evergreen bootstrapper；安裝 Runtime 需要網路。應用程式本身包含 .NET Runtime。安裝程式目前未做程式碼簽章，Windows 可能顯示安全警告。

本機建置請先安裝 Inno Setup 6.3.3，使用 dotnet publish 產生對應架構的自包含目錄，下載並驗證 Microsoft WebView2 Evergreen bootstrapper，然後執行 installer/Build-Installer.ps1，提供 Runtime、PublishDir、OutputDir、Bootstrapper 和 ISCC 參數。


自 1.6.2.0 起，GUI 與 CLI 使用相同 csproj，但獨立主控台入口及建置中間目錄。需先發行 GUI，再以 `-p:CliBuild=true` 將同 RID 自包含 CLI 發行至 GUI publish 目錄的 `cli` 子資料夾，安裝程式會檢查兩個 EXE 均存在。Actions 驗證兩個 PE 的 CPU 架構及 GUI/Console subsystem；x64 另執行 CLI help/exit-code smoke test。
