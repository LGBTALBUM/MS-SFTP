# MS-SFTP 1.5.1.0 Windows 發行驗收

## 建置

- [ ] Windows .NET 10 SDK 執行 `./scripts/Test-ReleaseMetadata.ps1`。
- [ ] 執行 `./tests/Run-SecurityTests.ps1`，確認 C#、前端及安全回歸通過。
- [ ] GitHub Actions 的 build-check 完成 win-x64、win-x86、win-arm64 自包含建置與 PE 檢查。
- [ ] 確認依賴稽核及安裝程式建置通過。

## 實機

- [ ] 使用測試資料驗證 SFTP 大檔分塊與小檔並行。
- [ ] 取消下載後續傳，核對完整 SHA-256。
- [ ] 雙端點各自核對主機指紋，確認同一儲存後端。
- [ ] 模擬連線中斷，檢查遠端暫存及目的檔，確認來源保留。
- [ ] 測試 WebDAV、FTP/FTPS、SMB 與 Explorer 拖放。
- [ ] 測試安裝、升級、解除安裝及 WebView2 Runtime 提示。

## 發布

- [ ] 確認版本、變更紀錄及 Git 工作區。
- [ ] 確認是否要推送 main。現有工作流程在 main push 後會自動建立對應 tag 和公開 Release。
- [ ] 核對三個安裝程式與 SHA256SUMS.txt。

本清單的勾選需由實際驗收結果確認。
