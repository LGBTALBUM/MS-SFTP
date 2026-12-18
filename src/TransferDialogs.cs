using System.Text.Json;

namespace MsSftp;

internal sealed partial class MainForm
{
    IWin32Window TransferDialogOwner => windows.TryGetValue("remote",out var window) ? window.Form : this;

    async Task PickRemoteUpload()
    {
        if(!Connected || busy)return;
        var jobs=new List<Job>();
        SetBusy(true);
        try
        {
            using var dialog=new OpenFileDialog {
                Title=I18n.T("選擇要上傳的檔案"), Multiselect=true,
                CheckFileExists=true, CheckPathExists=true, RestoreDirectory=true,
                Filter=I18n.T("所有檔案")+" (*.*)|*.*"
            };
            if(Directory.Exists(localDir))dialog.InitialDirectory=localDir;
            if(dialog.ShowDialog(TransferDialogOwner)!=DialogResult.OK)return;
            if(dialog.FileNames.Length>4096)throw new IOException(I18n.T("選取檔案數超過安全限制。"));
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(string selected in dialog.FileNames)
            {
                string path=Path.GetFullPath(selected), name=Path.GetFileName(path);
                if(!Path.IsPathFullyQualified(path)||IsExportCachePath(path)||!SafeWindowsName(name)||SecurityHardening.Suspicious(name))
                    throw new IOException(I18n.T("不安全的拖放來源。"));
                FolderTransfer.CheckLocal(path,false);
                if(!names.Add(name))throw new IOException(I18n.T("遠端目的檔案已存在，不會覆寫。"));
                jobs.Add(new(path,TransferEngine.JoinRemote(remoteDir,name),Size:new FileInfo(path).Length));
            }
        }
        finally { SetBusy(false); }
        if(jobs.Count>0)await TransferJobs(jobs,true,currentOptions);
    }

    async Task SaveRemoteDownload(JsonElement e)
    {
        if(!Connected || busy)return;
        var entries=e.GetProperty("paths").EnumerateArray()
            .Select(p=>remotes.FirstOrDefault(x=>x.Path==p.GetString())??throw new IOException(I18n.T("檔案列表已變更，請重新選取。")))
            .Distinct().ToList();
        if(entries.Count==0)return;
        foreach(var entry in entries)
        {
            if(entry.Name==".."||(!entry.Directory&&!entry.Regular)||!SafeWindowsName(entry.Name))
                throw new IOException(I18n.T("不安全的 Windows 檔名：")+SecurityHardening.Visible(entry.Name));
            SecurityHardening.CheckDownloadName(entry.Name);
        }
        string? folder=null;
        var jobs=new List<Job>();
        SetBusy(true);
        try
        {
            if(entries.Any(x=>x.Directory))
            {
                using var dialog=new FolderBrowserDialog { Description=I18n.T("選擇下載資料夾"), UseDescriptionForTitle=true, ShowNewFolderButton=true };
                if(Directory.Exists(localDir))dialog.SelectedPath=localDir;
                if(dialog.ShowDialog(TransferDialogOwner)!=DialogResult.OK)return;
                folder=Path.GetFullPath(dialog.SelectedPath);
                if(IsExportCachePath(folder))throw new IOException(I18n.T("不安全的拖放來源。"));
                FolderTransfer.CheckLocal(folder,true);
            }
            else
            {
                var destinations=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var entry in entries)
                {
                    using var dialog=new SaveFileDialog {
                        Title=I18n.T("另存遠端檔案"), FileName=entry.Name, AddExtension=false,
                        CheckPathExists=true, ValidateNames=true, OverwritePrompt=false, RestoreDirectory=true,
                        Filter=I18n.T("所有檔案")+" (*.*)|*.*"
                    };
                    if(Directory.Exists(localDir))dialog.InitialDirectory=localDir;
                    while(true)
                    {
                        if(dialog.ShowDialog(TransferDialogOwner)!=DialogResult.OK)return;
                        string path=Path.GetFullPath(dialog.FileName);
                        if(!Path.IsPathFullyQualified(path)||IsExportCachePath(path)||!SafeWindowsName(Path.GetFileName(path)))
                            throw new IOException(I18n.T("不安全的 Windows 檔名：")+SecurityHardening.Visible(Path.GetFileName(path)));
                        SecurityHardening.CheckDownloadName(Path.GetFileName(path));
                        FolderTransfer.CheckLocal(Path.GetDirectoryName(path)!,true);
                        if(FolderTransfer.LocalExists(path)||destinations.Contains(path))
                        {
                            MessageBox.Show(TransferDialogOwner,I18n.T("目的檔案已存在，不會覆寫。"),"MS SFTP",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                            continue;
                        }
                        destinations.Add(path);
                        jobs.Add(new(path,entry.Path,Size:entry.Size));
                        break;
                    }
                }
            }
        }
        finally { SetBusy(false); }
        if(folder!=null)await TransferFolders(entries,false,false,localBaseOverride:folder);
        else if(jobs.Count>0)await TransferJobs(jobs,false,currentOptions);
    }
}
