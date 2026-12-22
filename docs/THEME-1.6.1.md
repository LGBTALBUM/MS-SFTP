# 1.6.1.0 — Theme and URL WebView

主頁「主題」可選跟隨系統、淺色、深色。主題保存於 %LOCALAPPDATA%/MS-SFTP/theme.txt，預設跟隨系統；無效值回退至系統。設定由 C# host 管理，不使用 WebView2 localStorage。

- 已開啟（含隱藏的）與後開啟的視窗使用同一份主題狀態。WebView2 使用 explicit CSS palette 以及 PreferredColorScheme（支援時）。
- 系統模式每約 1.5 秒檢查一次 Windows 主題及高對比狀態。OLE 拖曳期間延後重繪，不中斷傳輸。
- 本機、遠端、傳輸狀態、進階設定、Log、URL 下載及主視窗共用主題；原生自繪外框、拖放區及拖出工具列亦同步。
- 高對比優先；已開啟的自繪外框改用系統配色，但切換至完全原生外框須重新啟動。Windows 檔案選取、另存及 MessageBox 仍由 OS 管理，不強制改色。
- HTTP URL 輸入不再為原生 WinForms 對話框，而是以既有 EmbeddedWeb、來源及 action allowlist 提供獨立 URL 視窗。URL 及 SHA-256 欄位不保存至快照或 Log；正式開始後清空。使用 Windows 另存對話框挑選目的地。HTTP 引擎不變。
- URL 視窗可取消自身正在進行的 probe / download，不得取消其他任務。傳輸時仍可切換主題。

## 驗收

1. 開啟所有視窗，主題循環 System → Light → Dark → System，檢查包括原生拖放區、檔案列選取、進度條、狀態與 Log。
2. 改變 Windows app theme，在 System 下確認同步；手動 Dark/Light 應不受 OS 普通主題切換影響。
3. 隱藏視窗後切換主題，再打開；重新啟動確認設定持久化。
4. 開啟 URL WebView，檢查四語系、Proxy 狀態、驗證、開始、取消及另存。測試連線中的 SFTP/WebDAV 下載不被主題切換影響。
5. 在 Windows 執行 .NET build 與 SecurityTests，包括 theme preference、bridge 及 HTTP fixtures。

Linux 環境無 .NET 10 SDK 或可用 Chromium executable，Node 測試可執行；真實 Windows WebView2 及 WinForms 視覺驗收待使用者測試。
