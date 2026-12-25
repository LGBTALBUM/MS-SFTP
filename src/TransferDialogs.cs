using System.Text.Json;

namespace MsSftp;

internal sealed partial class MainForm
{
    string? lastDownloadDirectory,lastUploadDirectory;
    // A previous selection is only a hint to the native dialog, not permission
    // to write there. Revalidate selections at the original transfer boundary.
    internal static string? UsableDialogDirectory(string? path,Func<string,bool> excluded,bool remembered)
    {
        if(string.IsNullOrWhiteSpace(path)||path.Length>32767)return null;
        try{
            if(!Path.IsPathFullyQualified(path))return null;
            string full=Path.GetFullPath(path);
            if(remembered){
                // Avoid reconnecting to an old UNC/network mapping or opening a
                // device namespace solely because it was persisted previously.
                string root=Path.GetPathRoot(full)??"";
                if(root.Length!=3||!char.IsAsciiLetter(root[0])||root[1]!=':'||root[2]!=Path.DirectorySeparatorChar||
                    new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.CDRom))return null;
            }
            if(excluded(full)||!Directory.Exists(full))return null;
            FolderTransfer.CheckLocal(full,true);
            return full;
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException){return null;}
    }
    internal static string? PreferredDialogDirectory(string? remembered,string current,Func<string,bool> excluded) =>
        UsableDialogDirectory(remembered,excluded,true)??UsableDialogDirectory(current,excluded,false);
    string? DialogDirectory(bool upload)=>PreferredDialogDirectory(upload?lastUploadDirectory:lastDownloadDirectory,localDir,IsExportCachePath);
    void RememberDialogDirectory(string directory,bool upload)
    {
        var path=UsableDialogDirectory(directory,IsExportCachePath,true);
        if(path==null)return;
        if(upload)lastUploadDirectory=path;else lastDownloadDirectory=path;
        try{UserSettingsStore.SaveDialogDirectory(dataDir,path,upload);}
        catch(Exception){Log(I18n.T("無法儲存上次選擇的資料夾。"),"warn");}
    }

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
            if(DialogDirectory(true) is {} initial)dialog.InitialDirectory=initial;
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
            if(jobs.Count>0)RememberDialogDirectory(Path.GetDirectoryName(jobs[0].Local)!,true);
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
        string? folder=null,chosenDirectory=null;
        var jobs=new List<Job>();
        SetBusy(true);
        try
        {
            if(entries.Any(x=>x.Directory))
            {
                using var dialog=new FolderBrowserDialog { Description=I18n.T("選擇下載資料夾"), UseDescriptionForTitle=true, ShowNewFolderButton=true };
                if(DialogDirectory(false) is {} initial)dialog.SelectedPath=initial;
                if(dialog.ShowDialog(TransferDialogOwner)!=DialogResult.OK)return;
                folder=Path.GetFullPath(dialog.SelectedPath);
                if(IsExportCachePath(folder))throw new IOException(I18n.T("不安全的拖放來源。"));
                FolderTransfer.CheckLocal(folder,true);chosenDirectory=folder;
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
                    if((chosenDirectory??DialogDirectory(false)) is {} initial)dialog.InitialDirectory=initial;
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
                        chosenDirectory=Path.GetDirectoryName(path)!;
                        break;
                    }
                }
            }
            if(chosenDirectory!=null)RememberDialogDirectory(chosenDirectory,false);
        }
        finally { SetBusy(false); }
        if(folder!=null)await TransferFolders(entries,false,false,localBaseOverride:folder);
        else if(jobs.Count>0)await TransferJobs(jobs,false,currentOptions);
    }
}
