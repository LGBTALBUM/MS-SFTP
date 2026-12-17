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
    internal static void MarkDownload(string path,TransferState state)
    {
        try {
            using var handle=OpenStream(path+":Zone.Identifier",0x40000000,0,IntPtr.Zero,2,0x80,IntPtr.Zero);
            if(handle.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());
            using var stream=new FileStream(handle,FileAccess.Write);
            stream.Write(Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n"));stream.Flush(true);
        } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or Win32Exception or NotSupportedException or ArgumentException) {
            state.Events.Enqueue(I18n.F("無法附加來源安全標記（MOTW）：{0}",ex.Message));
        }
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
