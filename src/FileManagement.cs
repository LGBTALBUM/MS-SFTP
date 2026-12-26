using System.Text.Json;
using Renci.SshNet;
namespace MsSftp;
internal sealed partial class MainForm
{
    sealed record PaneClipboard(List<Entry> Entries,bool Cut,Dictionary<string,SafeMove.Identity>? Identities);
    PaneClipboard? localClipboard,remoteClipboard;
    async Task ManageFiles(string side,JsonElement e)
    {
        bool local=side=="local"; if(!local&&settings==null)throw new IOException(I18n.T("遠端檔案管理目前僅支援 SFTP。"));
        string op=Str(e,"op"), parent=local?localDir:remoteDir;
        var list=local?locals:remotes;
        var selected=e.GetProperty("paths").EnumerateArray().Select(p=>list.FirstOrDefault(x=>x.Path==p.GetString())??throw new IOException(I18n.T("檔案列表已變更，請重新選取。"))).Distinct().ToList();
        if(selected.Any(x=>!SafeWindowsName(x.Name)||SecurityHardening.Suspicious(x.Name)||(!x.Directory&&!x.Regular)))throw new IOException(I18n.T("不安全的拖放來源。"));
        var clipboard=local?localClipboard:remoteClipboard;
        if(op=="paste"){if(clipboard==null)return;selected=clipboard.Entries;}
        if(op is "copy" or "cut"){
            if(selected.Count==0)return;
            if(op=="copy"&&selected.Any(x=>x.Directory))throw new IOException(I18n.T("目前複製僅支援一般檔案。"));
        }
        if(op=="rename"&&selected.Count!=1)return;
        if(op=="delete"&&selected.Count==0)return;
        if(op is not ("copy" or "cut" or "paste" or "rename" or "delete" or "mkdir"))return;
        string name=op is "rename" or "mkdir"?Str(e,"name"):"";
        if((op is "rename" or "mkdir")&&(!SafeWindowsName(name)||SecurityHardening.Suspicious(name)))throw new IOException(I18n.T("不安全的拖放來源。"));
        using var cts=new CancellationTokenSource(TransferBudget.JobDeadline);cancellation=cts;SetBusy(true);
        try{
            // Capture identities before a confirmation dialog or a deferred paste.
            Dictionary<string,SafeMove.Identity>? identities=null;
            if(local){
                identities=op=="paste"?clipboard!.Identities:await Task.Run(()=>{
                    var result=new Dictionary<string,SafeMove.Identity>(StringComparer.OrdinalIgnoreCase);
                    foreach(var x in selected){cts.Token.ThrowIfCancellationRequested();if(IsExportCachePath(x.Path))throw new IOException("Unsafe source");using var h=SafeMove.OpenManagement(x.Path,x.Directory,false);result.Add(x.Path,SafeMove.Identify(h));}
                    return result;
                });
            }
            if(op is "copy" or "cut"){
                var clip=new PaneClipboard(selected,op=="cut",identities);if(local)localClipboard=clip;else remoteClipboard=clip;
                Log(I18n.T("已加入程式剪貼簿。"));return;
            }
            if(op=="delete"&&MessageBox.Show(this,I18n.T("永久刪除所選項目？僅允許空資料夾。")+"\n"+string.Join("\n",selected.Take(10).Select(x=>SecurityHardening.Visible(x.Path))),"MS SFTP",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            await Task.Run(()=>{
                using var c=local?null:settings!.Connect();var ct=cts.Token;
                string Join(string n)=>local?Path.Combine(parent,n):TransferEngine.JoinRemote(parent,n);
                void Check(string p,bool d){ct.ThrowIfCancellationRequested();if(local){if(IsExportCachePath(p))throw new IOException(I18n.T("不安全的拖放來源。"));FolderTransfer.CheckLocal(p,d);}else FolderTransfer.CheckRemote(c!,p,d,ct);}
                void Absent(string p){if(local?FolderTransfer.LocalExists(p):FolderTransfer.RemoteExists(c!,p,ct))throw new IOException(I18n.T("資料夾傳輸的目的項目已存在，不會合併或覆寫。"));}
                void VerifyIdentity(Entry x,SafeMove.Identity actual){if(identities==null||!identities.TryGetValue(x.Path,out var expected)||expected!=actual)throw new IOException("Source identity changed; select again");}
                Renci.SshNet.Sftp.ISftpFile VerifyRemote(Entry x){
                    Check(x.Path,x.Directory);
                    var sourceParent=x.Path[..Math.Max(1,x.Path.LastIndexOf('/'))];
                    var entries=FolderTransfer.RemoteEntries(c!,sourceParent,ct).Where(e=>e.FullName==x.Path).ToArray();
                    if(entries.Length!=1)throw new IOException("Remote source changed; select again");
                    var a=entries[0];
                    if(a.IsSymbolicLink||(x.Directory?!a.IsDirectory:!a.IsRegularFile)||x.Modified is not {} time||a.LastWriteTimeUtc!=time.UtcDateTime||(!x.Directory&&a.Length!=x.Size))
                        throw new IOException("Remote source metadata changed; select again");
                    return a;
                }
                void MutateRemote(string source,string destination,Action operation)
                {
                    var boundary=new CommitBoundary();boundary.Begin(ct);
                    try{operation();boundary.Confirm();}
                    catch(Exception ex){
                        Log(I18n.F("提交結果不明，請先檢查目的與暫存檔。目的：{0}；暫存：{1}",destination,source),"warn");
                        throw new IOException("Remote operation outcome uncertain; refresh before retrying.",ex);
                    }
                }
                Check(parent,true);
                using var parentHandle=local?SafeMove.OpenManagement(parent,true,false):null;
                if(op=="mkdir"){var p=Join(name);Absent(p);if(local)FolderTransfer.MakeLocalDirectory(p);else MutateRemote(p,p,()=>c!.CreateDirectory(p));return;}
                foreach(var x in selected){Check(x.Path,x.Directory);if(op!="delete")Absent(Join(op=="rename"?name:x.Name));}
                foreach(var x in selected){
                    ct.ThrowIfCancellationRequested();
                    bool destructive=op is "delete" or "rename" || (op=="paste"&&clipboard!.Cut);
                    if(local&&destructive){
                        using var h=SafeMove.OpenManagement(x.Path,x.Directory,true);
                        VerifyIdentity(x,SafeMove.Identify(h));ct.ThrowIfCancellationRequested();
                        if(op=="delete")SafeMove.DeleteManagement(h);
                        else{var dest=Join(op=="rename"?name:x.Name);Absent(dest);Check(parent,true);SafeMove.RenameManagement(h,dest);}
                        continue;
                    }
                    if(!local)VerifyRemote(x);
                    if(op=="delete"){var entry=VerifyRemote(x);MutateRemote(x.Path,x.Path,()=>entry.Delete());continue;}
                    var destination=Join(op=="rename"?name:x.Name);Absent(destination);
                    if(destructive)throw new IOException("Remote rename and cut/paste are temporarily disabled pending safe SFTP path handling.");
                    string tmp=Join(".ms-sftp-copy-"+Guid.NewGuid().ToString("N"));bool created=false;
                    try{
                        if(local){
                            using var pin=SafeMove.OpenManagement(x.Path,false,false,readData:true);
                            VerifyIdentity(x,SafeMove.Identify(pin));
                            using var input=new FileStream(pin,FileAccess.Read);
                            using var output=new TransferBudget.Output(tmp,input.Length);
                            FileOperationSecurity.CopyExact(input,output,input.Length,ct);output.Complete();
                            using var data=output.DetachCompleted();
                            try{
                                using var zone=SecurityHardening.PreservePinnedZone(x.Path,pin,tmp,data.SafeFileHandle,ct);
                                TransferBudget.CheckFloor(tmp);ct.ThrowIfCancellationRequested();Absent(destination);
                                SafeMove.RenameManagement(data.SafeFileHandle,destination);
                            }catch{try{SafeMove.DeleteManagement(data.SafeFileHandle);}catch{Log("Copy temporary file retained: "+tmp,"warn");}throw;}
                        }else{
                            TransferBudget.CheckStreamingSelection([x.Size]);
                            created=true; // CREATE_NEW may have been applied even when its response is lost
                            using(var input=c!.OpenRead(x.Path))using(var output=c.Open(tmp,FileMode.CreateNew,FileAccess.Write)){FileOperationSecurity.CopyExact(input,output,x.Size,ct);}
                            VerifyRemote(x);ct.ThrowIfCancellationRequested();Absent(destination);MutateRemote(tmp,destination,()=>c!.RenameFile(tmp,destination));created=false;
                        }
                    }finally{if(created)try{if(local){using var h=SafeMove.OpenManagement(tmp,false,true);SafeMove.DeleteManagement(h);}else Log("Copy temporary file retained: "+tmp,"warn");}catch{Log("Copy temporary file retained: "+tmp,"warn");}}
                }
            });
            if(op=="paste"&&clipboard?.Cut==true){if(local)localClipboard=null;else remoteClipboard=null;}
        }finally{try{if(op is not ("copy" or "cut")){if(local)LoadLocal(localDir);else SetRemote(await Task.Run(()=>ReadCurrent(remoteDir)));}}finally{cancellation=null;SetBusy(false);}}
    }
}
