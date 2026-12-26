# 將 Wiki 原稿同步至 GitHub Wiki

這一組 Markdown 只更新 **MS-SFTP v1.8.2.1 的 Wiki**；不更動主專案版本、README、原始碼、安裝器或 Actions。一般 PR 只能更新主儲存庫中的 Wiki 原稿，本 Wiki 的顯示內容仍必須由維護者另行同步至獨立 Git 倉庫。

1. 若 Wiki 尚未初始化，至 Repository Settings → General → Features 啟用 Wikis，再在 Wiki 建立 Home。
2. 解壓 ZIP，在含 `pages` 的目錄開啟 PowerShell。先備份既有 Wiki，避免取代其他人的更新。
3. Clone 至新的資料夾，複製本次同名頁面；不刪除其他 Wiki 檔案。先檢查差異再 commit/push。

```powershell
git clone https://github.com/SIACONE-ART/MS-SFTP.wiki.git MS-SFTP.wiki
Copy-Item .\pages\*.md .\MS-SFTP.wiki\ -Force
git -C .\MS-SFTP.wiki status --short
git -C .\MS-SFTP.wiki diff
git -C .\MS-SFTP.wiki add Home.md Getting-Started.md File-Transfers.md Advanced-Settings.md HTTP-Direct-Download.md CLI.md Quick-Look.md Network-Diagnostics.md Security-and-Troubleshooting.md Building-and-Testing.md _Sidebar.md
git -C .\MS-SFTP.wiki diff --cached
git -C .\MS-SFTP.wiki commit -m "Update Wiki for MS-SFTP v1.8.2.1"
git -C .\MS-SFTP.wiki push
```

若已有本機 Wiki clone，請先確認工作樹乾淨並更新該 clone，勿覆蓋未提交修改。若同名頁面已另行更新，請先人工合併。PR 合併不會自動發布 Wiki，本次亦不加入同步工作流程。
