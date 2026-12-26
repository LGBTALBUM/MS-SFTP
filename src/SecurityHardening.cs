using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace MsSftp;

internal static class SecurityHardening
{
    // Conservative Internet-zone mark for every remote download. No source URL or credentials.
    // Mark the uniquely named temporary file before its final rename. The main data is unchanged.
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true, EntryPoint="CreateFileW")]
    static extern SafeFileHandle OpenStream(string name,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    // Win32 APIs do not consistently inherit .NET's long-path handling.
    internal static string ExtendedPath(string path)
    {
        string full=Path.GetFullPath(path);
        if(full.StartsWith(@"\\.\",StringComparison.Ordinal)||full.StartsWith(@"\\?\",StringComparison.Ordinal))
            throw new IOException("Device paths are not accepted");
        return full.StartsWith(@"\\",StringComparison.Ordinal)?@"\\?\UNC\"+full[2..]:@"\\?\"+full;
    }
    internal static void CheckDownloadName(string name)
    {
        if(Suspicious(name))throw new IOException(I18n.F("檔名包含不可見或方向控制字元：{0}",Visible(name)));
    }
    internal static void MarkDownload(string path,TransferState state)
    {
        CheckDownloadName(Path.GetFileName(path));
        FolderTransfer.CheckLocal(path,false);
        try {
            using var handle=OpenStream(ExtendedPath(path)+":Zone.Identifier",0x40000000,0,IntPtr.Zero,2,0x00200080,IntPtr.Zero);
            if(handle.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());
            using var stream=new FileStream(handle,FileAccess.Write);
            stream.Write(Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n"));stream.Flush(true);
        } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or Win32Exception or NotSupportedException or ArgumentException) {
            // Includes filesystems without named streams. Never publish an unmarked download.
            throw new IOException("無法寫入來源安全標記（MOTW），已取消提交："+ex.Message,ex);
        }
    }
    // Keep both the verified default stream and the marked ADS pinned until
    // handle-based rename. ADS sharing is per stream; allow the owner's DELETE access.
    internal static FileStream MarkPinnedDownload(string path,FileStream data)
    {
        CheckDownloadName(Path.GetFileName(path));
        var identity=SafeMove.Identify(data.SafeFileHandle);
        var handle=OpenStream(ExtendedPath(path)+":Zone.Identifier",0x40000000,4,IntPtr.Zero,2,0x00200080,IntPtr.Zero);
        if(handle.IsInvalid){int error=Marshal.GetLastWin32Error();handle.Dispose();throw new IOException("Cannot mark pinned download",new Win32Exception(error));}
        try{
            var marked=SafeMove.Identify(handle);
            if(identity.Volume!=marked.Volume||identity.Index!=marked.Index)throw new IOException("Download security stream identity changed");
            var stream=new FileStream(handle,FileAccess.Write);
            try{stream.Write(Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n"));stream.Flush(true);return stream;}
            catch{stream.Dispose();throw;}
        }catch{handle.Dispose();throw;}
    }
    internal static void RequireInternetZone(string path)
    {
        FolderTransfer.CheckLocal(path,false);
        using var handle=OpenStream(ExtendedPath(path)+":Zone.Identifier",0x80000000,1,IntPtr.Zero,3,0x00200080,IntPtr.Zero);
        if(handle.IsInvalid)throw new IOException("Missing source security mark",new Win32Exception(Marshal.GetLastWin32Error()));
        using var stream=new FileStream(handle,FileAccess.Read);
        if(stream.Length>4096)throw new IOException("Invalid source security mark");
        using var reader=new StreamReader(stream,Encoding.ASCII);
        if(!ValidInternetZone(reader.ReadToEnd()))throw new IOException("Invalid source security mark");
    }
    internal static bool ValidInternetZone(string contents)
    {
        bool inZone=false,seenSection=false,seenId=false;
        foreach(string raw in contents.Split('\n')){
            string line=raw.Trim();
            if(line.Length==0||line.StartsWith(';'))continue;
            if(line.Any(char.IsControl))return false;
            if(line.StartsWith('[')){
                if(!line.EndsWith(']'))return false;
                inZone=line.Equals("[ZoneTransfer]",StringComparison.OrdinalIgnoreCase);
                if(inZone){if(seenSection)return false;seenSection=true;}
                continue;
            }
            int eq=line.IndexOf('=');
            if(eq<0)return false;
            if(!line[..eq].Trim().Equals("ZoneId",StringComparison.OrdinalIgnoreCase))continue;
            if(!inZone||seenId||line[(eq+1)..].Trim() is not ("3" or "4"))return false;
            seenId=true;
        }
        return seenSection&&seenId;
    }
    // Preserve the original Internet-zone stream exactly, including any source URL.
    // Refuse to publish a copy if the source stream cannot be read/written.
    internal static void PreserveZone(string source,string destination,CancellationToken ct)
    {
        using var input=SafeMove.OpenManagement(source,false,false,readData:true);
        using var output=SafeMove.OpenManagement(destination,false,false);
        using var zone=PreservePinnedZone(source,input,destination,output,ct);
    }
    internal static FileStream? PreservePinnedZone(string source,SafeFileHandle sourceHandle,string destination,SafeFileHandle destinationHandle,CancellationToken ct)
    {
        using var handle=OpenStream(ExtendedPath(source)+":Zone.Identifier",0x80000000,1,IntPtr.Zero,3,0x00200080,IntPtr.Zero);
        if(handle.IsInvalid){
            int error=Marshal.GetLastWin32Error();
            if(error is 2 or 38) return null; // no such named stream
            throw new Win32Exception(error);
        }
        var from=SafeMove.Identify(sourceHandle);var ads=SafeMove.Identify(handle);
        if(from.Volume!=ads.Volume||from.Index!=ads.Index)throw new IOException("Source security stream identity changed.");
        using var input=new FileStream(handle,FileAccess.Read);
        if(input.Length>65536)throw new IOException("Zone.Identifier exceeds limit");
        var target=OpenStream(ExtendedPath(destination)+":Zone.Identifier",0x40000000,4,IntPtr.Zero,1,0x00200080,IntPtr.Zero);
        try{
            if(target.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());
            var dest=SafeMove.Identify(destinationHandle);var marked=SafeMove.Identify(target);
            if(dest.Volume!=marked.Volume||dest.Index!=marked.Index)throw new IOException("Destination security stream identity changed.");
            var output=new FileStream(target,FileAccess.Write);
            try{FileOperationSecurity.CopyExact(input,output,input.Length,ct);output.Flush(true);return output;}
            catch{output.Dispose();throw;}
        }catch{target.Dispose();throw;}
    }
    // Keep real filenames and paths unchanged. Escape invisible formatting/control characters in display/logs.
    internal static string Visible(string value)
    {
        var result=new StringBuilder(value.Length);
        foreach(var rune in value.EnumerateRunes()) {
            var category=Rune.GetUnicodeCategory(rune);
            if(category is UnicodeCategory.Format or UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                result.Append("[U+").Append(rune.Value.ToString("X4",CultureInfo.InvariantCulture)).Append(']');
            else result.Append(rune.ToString());
        }
        return result.ToString();
    }
    internal static bool Suspicious(string value)=>!string.Equals(value,Visible(value),StringComparison.Ordinal);
}

// Snapshot of the Windows redirector; not a replacement for OS-enforced UNC hardening.
// The command is fixed and never includes a server name, password, path or other input.
internal static class SmbSecurity
{
    internal record Result(string Message,bool Protected);
    const string Script="$ErrorActionPreference='Stop'; [Console]::OutputEncoding=[System.Text.Encoding]::UTF8; $rows=@(SmbShare\\Get-SmbConnection | Select-Object -First 1025 -Property ServerName,ShareName,Dialect,Signed,Encrypted); ConvertTo-Json -InputObject $rows -Compress";
    internal static async Task<Result> InspectAsync(string host,string share)
    {
        try {
            var exe=Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe");
            using var p=new Process { StartInfo=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8} };
            foreach(string arg in new[]{"-NoLogo","-NoProfile","-NonInteractive","-EncodedCommand",Convert.ToBase64String(Encoding.Unicode.GetBytes(Script))})p.StartInfo.ArgumentList.Add(arg);
            if(!p.Start())return Unknown();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try {
                var output=p.StandardOutput.ReadToEndAsync(timeout.Token);var error=p.StandardError.ReadToEndAsync(timeout.Token);
                await p.WaitForExitAsync(timeout.Token);string raw=await output;await error;
                if(p.ExitCode!=0||raw.Length>1024*1024)return Unknown();
                using var doc=JsonDocument.Parse(raw);if(doc.RootElement.ValueKind!=JsonValueKind.Array||doc.RootElement.GetArrayLength()>1024)return Unknown();
                var rows=doc.RootElement.EnumerateArray().Where(x=>string.Equals(Text(x,"ServerName"),host,StringComparison.OrdinalIgnoreCase)&&string.Equals(Text(x,"ShareName"),share,StringComparison.OrdinalIgnoreCase)).ToArray();
                if(rows.Length==0)return Unknown();
                bool IsTrue(JsonElement e,string key)=>e.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.True;
                bool HasBool(JsonElement e,string key)=>e.TryGetProperty(key,out var v)&&v.ValueKind is JsonValueKind.True or JsonValueKind.False;
                bool encrypted=rows.All(x=>IsTrue(x,"Encrypted"));
                bool integrity=rows.All(x=>IsTrue(x,"Encrypted")||IsTrue(x,"Signed"));
                string dialect=string.Join(", ",rows.Select(x=>Text(x,"Dialect")).Distinct());
                if(encrypted)return new(I18n.F("SMB 工作階段快照：{0} · 已加密（含完整性保護）。",dialect),true);
                if(integrity)return new(I18n.F("SMB 工作階段快照：{0} · 具完整性保護，並非全部加密。",dialect),true);
                if(rows.Any(x=>HasBool(x,"Signed")&&HasBool(x,"Encrypted")&&!IsTrue(x,"Signed")&&!IsTrue(x,"Encrypted")))return new(I18n.F("SMB 工作階段快照：{0} · 發現未簽署且未加密的連線。",dialect),false);
                return Unknown();
            } finally {try{if(!p.HasExited)p.Kill(entireProcessTree:true);}catch{}}
        } catch(Exception ex) when(ex is not OutOfMemoryException){return Unknown();}
    }
    static string Text(JsonElement e,string key)=>e.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()??"":"";
    static Result Unknown()=>new(I18n.T("無法確認 SMB 簽署／加密狀態；請檢查 Windows SMB 安全策略。"),false);
}
