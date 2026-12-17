using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace MsSftp;

// SFTP uploads only, after explicit trust confirmation. The same kernel file object
// is used for all local reads and for deletion. Never reopen by pathname to delete.
internal static class SafeMove
{
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true, EntryPoint="CreateFileW")]
    static extern SafeFileHandle Open(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll", SetLastError=true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle,out FileInfoNative info);
    [StructLayout(LayoutKind.Sequential)]
    struct FileInfoNative { public uint Attributes; public System.Runtime.InteropServices.ComTypes.FILETIME Creation,Access,Write; public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow; }
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true, EntryPoint="GetFinalPathNameByHandleW")]
    static extern uint FinalPath(SafeFileHandle handle,StringBuilder path,uint capacity,uint flags);
    [DllImport("kernel32.dll", SetLastError=true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle handle,int kind,ref int info,uint size);

    public static FileStream OpenSource(string path)
    {
        string full=Path.GetFullPath(path);
        string root=Path.GetPathRoot(full)??"";
        // Exclude UNC, device paths, network drives, junctions and symlinks for destructive moves.
        if(root.Length!=3 || root[1]!=':' || full[3..].Contains(':') || new DriveInfo(root).DriveType!=DriveType.Fixed)
            throw new IOException(I18n.T("安全移動僅支援本機固定磁碟上的一般檔案。"));
        for(string? p=full;p!=null;p=Path.GetDirectoryName(p))
            if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)
                throw new IOException(I18n.T("安全移動拒絕重解析點及其子路徑。"));
        // GENERIC_READ | DELETE, share READ only, OPEN_EXISTING, OPEN_REPARSE_POINT.
        var handle=Open(full,0x80010000u,1,IntPtr.Zero,3,0x00200000u,IntPtr.Zero);
        if(handle.IsInvalid){int error=Marshal.GetLastWin32Error();handle.Dispose();throw new Win32Exception(error);}
        try
        {
            if(!GetFileInformationByHandle(handle,out var info))throw new Win32Exception(Marshal.GetLastWin32Error());
            if((info.Attributes&0x410u)!=0||info.Links!=1)
                throw new IOException(I18n.T("安全移動僅支援單一連結的一般檔案。"));
            var resolved=new StringBuilder(32768);
            uint n=FinalPath(handle,resolved,(uint)resolved.Capacity,0);
            if(n==0||n>=resolved.Capacity||!string.Equals(resolved.ToString(),@"\\?\"+full,StringComparison.OrdinalIgnoreCase))
                throw new IOException(I18n.T("安全移動拒絕重解析點及其子路徑。"));
            return new FileStream(handle,FileAccess.Read,4096,false);
        }
        catch {handle.Dispose();throw;}
    }
    public static void DeleteSource(FileStream source,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int delete=1; // FILE_DISPOSITION_INFO.DeleteFile (BOOL)
        if(!SetFileInformationByHandle(source.SafeFileHandle,4,ref delete,4))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        // No pathname-based fallback. Delete-pending is committed when the handle closes.
        source.Dispose();
    }
}
