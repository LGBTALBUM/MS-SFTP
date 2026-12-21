# MS-SFTP 1.5（Windows）

## 1.5.0.0

整理現有 C# 傳輸程式，維持 Windows、WinForms 與 WebView2。

- `ServerSettings.cs` 管理 SSH 連線設定與主機指紋。
- `TransferState.cs` 保存 Worker 和傳輸狀態。
- `TransferVerification.cs` 放置整檔與平行回讀驗證。
- `AdaptiveTransfer.cs`、`TransferRecovery.cs`、`ChunkWork.cs` 分別管理自適應、重試及區塊排程。
- `TransferEngine` 以 partial class 保留原有呼叫方式。

## 後續

1.5.0.1 已加入型別化階段、事件與進度快照。快照採獨立讀取計數器，僅供顯示與診斷。1.5.0.2 已加入錯誤分類、重試限制與提交結果不明時的暫存保留。具體範圍依 Windows 測試結果調整。

## 驗收

在 Windows 使用 .NET 10 SDK 執行 `dotnet build MS-SFTP.csproj -c Release` 與 `./tests/Run-SecurityTests.ps1`。另以實際 SFTP 端點測試大檔、小檔、取消、續傳、雙端點與 SHA-256。簽章及安裝流程沿用現有 GitHub Actions。

1.5.0.3 增加程序終止後的續傳測試、損壞日誌保留測試及區塊排程回歸。

1.5.0.4 將三種 Windows 架構的自包含發行建置納入 PR 與 push 檢查，並共用 PE 架構驗證腳本。實際 CI 結果仍需在 GitHub Actions 執行後確認。

## 1.5.1.0 發行準備

已整理版本一致性檢查與 Windows 發行驗收清單。正式發行前仍需確認 GitHub Actions、實機傳輸及安裝測試結果。見 [RELEASE-CHECKLIST-1.5.1.md](RELEASE-CHECKLIST-1.5.1.md)。

## 1.5.2.0 安全修補

針對 MS-026～MS-032 分階段修補，詳見 [安全修補與驗收](SECURITY-1.5.2.md)。
