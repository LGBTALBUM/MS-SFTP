# Windows 相容性

MS-SFTP 以 .NET 10 WinForms 和 WebView2 執行。專案使用 `net10.0-windows10.0.17763.0`，以 Windows 10 build 17763（1809）為 Windows API 編譯目標；安裝程式也使用相同 build 門檻。GUI、CLI 與三種 CPU 架構使用自包含發行；使用者不必另外安裝 .NET Runtime。GUI 仍需要 Microsoft Edge WebView2 Evergreen Runtime，安裝程式可在缺少時提供安裝流程。

## 目前相容性目標

| 系統 | 目標狀態 | 備註 |
|---|---|---|
| Windows 10 1809 / build 17763 | 最低技術門檻 | 安裝包會拒絕更舊的 Windows build。此版本是否受 Microsoft 支援，依 Windows Edition 和生命周期而定。 |
| Windows 10 21H2 Enterprise / LTSC 2021 | .NET 10 正式支援範圍 | 需要 WebView2 Evergreen Runtime。 |
| Windows 11 | 主要目標 | x64 與 ARM64 原生包；x86 包可供相容的 32 位元 Windows 使用。 |
| Windows 10 Home / Pro 22H2 | 最佳努力相容目標，尚待實機驗收 | .NET 10 的 Microsoft 正式支援矩陣限於 Windows 10 Enterprise / LTSC；即使程式可運行，也不標示為 Microsoft 正式支援組合。 |
| Windows 10 1709 / 1803、Windows 8.1 及更舊版本 | 不支援 | 不符合目前 .NET 10 相容性目標；WebView2 的 OS 支援不能替代 .NET Runtime 的 OS 支援。 |

## CPU 架構

Releases 產生 `win-x64`、`win-x86` 和 `win-arm64` 自包含安裝包。ARM Windows 優先使用 ARM64 包；x64 包可由 Windows on Arm 相容層執行，但需另外驗收 WebView2、Explorer 拖放、系統匣與檔案對話框行為。

## 網路功能的可用範圍

一般 SFTP、FTP、WebDAV、SMB、HTTP(S) 下載及 CLI 不依賴 Hyper-V。進階設定中的「臨時 Hyper-V 介面」仍是實驗功能，只能在已安裝 Hyper-V 並且已有 External vSwitch 的系統使用，需要 UAC。它不是 MS-SFTP 的啟動條件，也不會替電腦取得另一個 ISP 公網 IP。

多出口來源位址綁定仍需獨立實作與驗收。僅有來源位址清單或 TCP 探測成功，不能證明傳輸 Worker 已綁定該來源位址，也不能保證上級路由器會將流量分配到不同 WAN。

## 發行前驗收清單

- [ ] Windows 10 1809 LTSC / Enterprise x64：安裝、首次啟動、WebView2 安裝、解除安裝。
- [ ] Windows 10 21H2 LTSC / Enterprise x64：GUI、CLI、檔案傳輸、系統匣、拖放。
- [ ] Windows 10 22H2 Home / Pro x64：最佳努力相容驗收，記錄 Windows build 與 WebView2 Runtime 版本。
- [ ] Windows 11 x64 與 ARM64：安裝、升級、解除安裝、GUI、CLI、拖放及系統匣。
- [ ] 標準使用者安裝與執行；拒絕 UAC 時，確認一般傳輸仍可工作，只有 Hyper-V 實驗功能不可用。
- [ ] WebView2 缺失、離線安裝、Runtime 已存在、受政策限制的環境都顯示可理解結果。
- [ ] 確認每個安裝包只能安裝到相符架構；在乾淨 Windows VM 中啟動，不依賴開發機已安裝的 .NET SDK。

GitHub Actions 現有建置會驗證 x64、x86 與 ARM64 的 GUI / CLI PE 架構，但 hosted runner 不是 Windows 10 多版本矩陣。上述 OS 版本驗收仍需在相應 Windows VM 或實機完成。
