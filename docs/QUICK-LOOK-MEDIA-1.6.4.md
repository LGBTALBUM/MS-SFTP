# 1.6.4.0 — Quick Look 影音預覽

在本機或遠端列表中選中單一一般影音檔案，按 Space 或眼睛圖示。沿用既有 WebView2 Quick Look 視窗及主題，完成讀取後出現瀏覽器原生播放控制列。按播放才開始播放，可暫停、拖動進度及調整音量。Space、Esc 或關閉按鈕結束預覽。

## 格式及限制

| 類型 | 容器／副檔名 | 64-bit 程序 | 32-bit 程序 |
|---|---|---:|---:|
| 音訊 | MP3、WAV（PCM/float）、FLAC、Ogg/Vorbis、Opus、AAC（ADTS）、M4A | 64 MiB | 32 MiB |
| 影片 | MP4/M4V、MOV（有 ftyp 的 ISO BMFF）、WebM | 128 MiB | 64 MiB |

實際 codec、profile、解碼能力仍由已安裝的 WebView2 Runtime 與 Windows 媒體支援決定。不是所有 MP4、MOV 或 WAV 都能播放；不相容會在視窗內提示。MKV/AVI/WMV/WMA、外部字幕、DRM、HLS/DASH playlist、動畫圖片與外部播放程式暫不支援。未引入 FFmpeg、VLC 或其他 codec 套件作為應用程式依賴（FFmpeg 僅用來產生測試 fixture）。

影片在 metadata 載入後限制每邊 4096 px、總計 8,847,360 像素（包含 DCI 4K）。這是 metadata 顯示限制，並非在解碼器配置記憶體之前的絕對安全保證。一般圖片及文字仍遵守 1.6.3.0 的上限。保持 WebView2 Runtime 更新。

## 讀取與播放

- 本機（既有固定磁碟 pinned handle 限制）及 SFTP、FTP/FTPS、WebDAV、SMB 共用前一版本的只讀預覽供應者及安全檢查，沿用 Host Key、TLS、Proxy、MaximumFileBytes。
- 完整讀取至受限記憶體後才播放；本版**不是**遠端即時串流，也不會在拖動進度時重新向伺服器請求。超過容量上限須正式下載，日後再規劃大型媒體的遠端區段串流。
- 已知檔案長度使用單一陣列，實讀必須符合長度（包含 EOF 檢查）；未知長度及 FTP sink 仍由 BoundedOutput 限制寫入及 seek。當前程序一次只載入一個預覽。記憶體快照、FTP 結果複製及 WebView2 解碼配置可能使總記憶體高於檔案上限，並非程序整體 RAM 配額。
- 影音載入使用最多 180 秒取消 token；其他預覽 45 秒。關閉立即取消及撤銷權杖，函式庫同步 I/O 仍可能需等待原有 timeout。
- 檔名只用於選擇允許類型，檢查容器標頭與部分結構（MP4 頂層 boxes、RIFF 格式、WebM DocType 等），不執行內容、不信任 URL，不把不符格式的資料作為影音。這些檢查不是完整 codec 驗證，不是資料完整性校驗。
- 單一 GET Range 由記憶體快照提供 206（含 Content-Range / Content-Length）；無 Range 為 200，無法滿足或多區段 Range 為 416；HEAD 不回傳內容。皆使用 no-store 及 nosniff。
- 資源只在專屬 Quick Look WebView2 啟用，URL 必須精確符合此次隨機權杖。CSP media-src 僅同源，既有外部導航與下載禁止；瀏覽器不直接取得遠端 URL、連線密碼或本機路徑。
- 關閉預覽時宿主立即將預覽 WebView2 靜音、移除資料參考及權杖，前端 pause/remove src/load 以拆卸播放器。只有目前可見且 metadata 已載入的有效新權杖可解除靜音；不自動播放、PiP 或遠端播放。無故意落地的預覽檔案，不承諾消除 OS paging 或瀏覽器內部記憶體。預覽網路用量不計作正式傳輸統計。

## Windows 實機驗收

1. 在本機選取 MP3、WAV、FLAC、AAC/M4A、Opus，按 Space，確認手動播放、暫停、時間顯示、進度拖動、音量。
2. MP4（H.264/AAC）、WebM（VP8/VP9/Opus）、MOV（相容 codec）確認縮放及影音同步；不相容容器/codec 顯示提示。
3. 實際播放中按 Space、Esc、X，確認立刻無聲；反覆切換不同影音、圖片及文字，無舊資料或音訊殘留。
4. 遠端各協定測試容量與超額、斷線、取消；確認未產生正式下載或 Drag Cache 檔案。
5. Light/Dark/System、x64/x86/ARM64 及各 WebView2 Runtime 實機確認播放和 Range 拖動。Linux 上的前端 VM 模擬並非真實 WebView2 播放測試。


## 1.6.4.1 — 縮放

- 圖片／影片以適合視窗為 100%，25–400%；文字以 13 CSS px 為 100%，50–300%。按 −／+／還原，或 Ctrl+滾輪、Ctrl+加減、Ctrl+0。放大後可捲動至其他區域；影片原生控制列可能需向下捲動或還原後操作。
- 只變更內容尺寸，不重新請求、解碼檔案來源或啟動新傳輸。新檔案／關閉／格式錯誤清除倍率；音訊不顯示縮放。
- 待 Windows 驗收：視窗大小調整、捲動、DPI、WebView2 快捷鍵與播放不中斷。
