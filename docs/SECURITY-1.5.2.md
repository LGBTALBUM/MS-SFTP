# MS-SFTP 1.5.2.0 安全修補與驗收

基線：1.5.1.0。Windows C# / .NET 10；本版不改變並行 Worker 上限。

| 審計項目 | 實作 | 尚待驗證／限制 |
| --- | --- | --- |
| MS-026 | 程序內共享預留，已知大小先預留，未知大小寫入前逐段增加；包含一般 SFTP、首次續傳配置、非 SFTP、回讀、封裝及解包。 | 保守地跨磁碟共用額度，實際已寫入容量可能重複計算而提早拒絕；非 OS quota，不約束其他程序，未單獨預留續傳日誌／檔案系統 metadata。 |
| MS-027 | TarWriter 先釋放，再 Complete，最後才釋放 Output；新增實際 C# TAR fixture。 | Windows 實際封裝上傳待驗。 |
| MS-028 | 576 MiB 封裝硬上限傳至傳輸引擎，重新 stat 後、配置前檢查。 | 實際端點競態測試待驗。 |
| MS-029 | SFTP 及 FTP/FTPS、SMB、WebDAV 下載維持原始 data Handle，SHA-256、ADS 身分核對及 Handle rename 不再經由釋放 data Handle 的路徑；封裝單檔驗證亦在同一 Handle 上。 | NTFS/其他支援 ADS 的檔案系統及長路徑需驗證。資料夾提交與父目錄/遠端身分競態未完全消除。 |
| MS-030 | FTP 目錄使用帶總 deadline 的 async 操作，限制解析後原始項目數及名稱長度。 | FluentFTP 內部仍可能提前配置大量記憶體；需另做解析前 byte limit 或程序隔離。 |
| MS-031 | 遠端 mkdir/delete/rename/copy 提交不明記錄，失敗保留遠端暫存；封裝失敗保留 staging。 | 遠端 metadata 不等於唯一身分；成功後清理仍是路徑操作。 |
| MS-032 | Windows CI 先行 framework locked restore，確認 lock 未改動。 | RID 鎖定、Actions 完整 SHA、強制發行簽章、SBOM、provenance 待後續。 |

## Windows 測試

```powershell
dotnet build MS-SFTP.csproj -c Release
./tests/Run-SecurityTests.ps1
```

- 測試新加入的共享預留/釋放、TAR Writer 實際生成、同 Handle 提交與不覆寫。
- 用實際 SFTP 服務測試 128 個以上小檔雙向封裝、目標已存在、傳輸中斷、斷點續傳、雙端點及 SHA-256。
- 用 FTP、FTPS、WebDAV、SMB 測試下載 commit；以 NTFS 長路徑測試安全標記及不覆寫。
- 低空間情境請使用測試磁碟或虛擬磁碟，勿填滿系統磁碟。
- 模擬遠端操作結果不明，確認 Log 提示並保留 staging；勿直接重試或刪除。
- 本次 Linux 環境無 .NET 10 SDK 和 Windows Runtime，新增 C# fixture 尚未執行；CI 及實機驗收前不視為正式安全驗證完成。
