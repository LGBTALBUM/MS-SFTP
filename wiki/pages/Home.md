# MS SFTP 使用指南

**Multi-Stream File Transfer · Windows · .NET 10 · WebView2**

本 Wiki 以 **v1.8.2.1（Security Hotfix，含重新命名相容性修補）** 的原始碼行為為準。

MS SFTP 是 Windows 圖形化檔案傳輸工具，採用獨立工作視窗，支援 SFTP 多連線分塊傳輸、FTP／FTPS、WebDAV 與獨立 HTTP(S) 直連下載。它不是 VPN、網路代理伺服器或 WAN 路由管理器。

> [!IMPORTANT]
> 自 1.8.2.1 起，SMB 暫停支援；遠端 SFTP 重新命名與剪下貼上亦暫停。網路診斷永久屬於實驗性功能，舊 Hyper-V 建卡及提權清理入口已移除。請以本版說明為準，不要依舊版介面或舊教學操作。

## 快速導覽

| 章節 | 內容 |
| --- | --- |
| [開始使用](Getting-Started) | 安裝、協定、儲存連線、工作視窗及系統匣 |
| [檔案傳輸](File-Transfers) | 上下載、資料夾、覆寫、拖放、檔案管理及傳輸狀態 |
| [進階設定](Advanced-Settings) | Worker、Chunk、Proxy、雙端點與 SHA-256 策略 |
| [HTTP Direct Download](HTTP-Direct-Download) | URL 下載、Range、續傳及信任邊界 |
| [命令列工具](CLI) | CLI 參數、JSON、自動化及退出碼 |
| [Quick Look 快速預覽](Quick-Look) | 圖片、文字、影片、音訊及縮放 |
| [實驗性網路診斷](Network-Diagnostics) | IPv4／IPv6 來源位址、TCP 路徑及非干預承諾 |
| [安全與疑難排解](Security-and-Troubleshooting) | Host Key、MOTW、安全修補、已知限制及錯誤排查 |
| [建置與測試](Building-and-Testing) | 原始碼建置、Windows 相容性、測試及發行 |

## 專案連結

- [程式庫](https://github.com/SIACONE-ART/MS-SFTP)
- [Releases 與 SHA-256 校驗碼](https://github.com/SIACONE-ART/MS-SFTP/releases)
- [版本紀錄](https://github.com/SIACONE-ART/MS-SFTP/blob/main/CHANGELOG.md)
- [問題回報](https://github.com/SIACONE-ART/MS-SFTP/issues)

Wiki 說明的是指定版本功能及安全策略，不等於每種 Windows／服務端組合均已實機驗證。
