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

    internal readonly record struct Identity(uint Volume,ulong Index,long Size,long LastWrite,long Created);
    static long Time(System.Runtime.InteropServices.ComTypes.FILETIME t)=>(long)(uint)t.dwLowDateTime|((long)t.dwHighDateTime<<32);
    internal static Identity Identify(SafeFileHandle handle)
    {
        if(!GetFileInformationByHandle(handle,out var info))throw new Win32Exception(Marshal.GetLastWin32Error());
        return new(info.Volume,((ulong)info.IndexHigh<<32)|info.IndexLow,((long)info.SizeHigh<<32)|info.SizeLow,Time(info.Write),Time(info.Creation));
    }
    internal static string RequireLocalDisk(string path)
    {
        if(path.Length<3||!char.IsAsciiLetter(path[0])||path[1]!=':'||path[2] is not ('\\' or '/')||path[3..].Contains(':'))
            throw new IOException("Only local drive paths are accepted.");
        string full=Path.GetFullPath(path);
        if(new DriveInfo(Path.GetPathRoot(full)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("Only fixed or removable local disks are accepted.");
        return full;
    }
    internal static SafeFileHandle OpenManagement(string path,bool directory,bool destructive,bool readData=false)
    {
        if(readData&&(directory||destructive))throw new ArgumentException("Read-only file handle required");
        FolderTransfer.CheckLocal(path,directory);
        string full=Path.GetFullPath(path),root=Path.GetPathRoot(full)??"";
        if(root.Length!=3||new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable)||full[3..].Contains(':'))
            throw new IOException("Stable file identity requires a local disk");
        // Open the actual object without following a final-component reparse point.
        // Pin against deletion/rename. Read-only directory handles must permit
        // the native rename operation's separate destination-directory write open.
        uint share=directory&&!destructive?3u:1u;
        var h=Open(SecurityHardening.ExtendedPath(full),0x80u|(directory?0x20u:0u)|(destructive?0x10000u:0u)|(readData?0x80000000u:0u),share,IntPtr.Zero,3,0x02200000u,IntPtr.Zero);
        if(h.IsInvalid){int error=Marshal.GetLastWin32Error();h.Dispose();throw new Win32Exception(error);}
        try{
            if(!GetFileInformationByHandle(h,out var info))throw new Win32Exception(Marshal.GetLastWin32Error());
            if((info.Attributes&0x400u)!=0||((info.Attributes&0x10u)!=0)!=directory||(!directory&&info.Links!=1))throw new IOException("Unsafe file identity");
            var resolved=new StringBuilder(32768);uint n=FinalPath(h,resolved,(uint)resolved.Capacity,0);
            if(n==0||n>=resolved.Capacity||!string.Equals(resolved.ToString(),SecurityHardening.ExtendedPath(full),StringComparison.OrdinalIgnoreCase))throw new IOException("File path changed");
            return h;
        }catch{h.Dispose();throw;}
    }
    // Native FILE_INFORMATION_CLASS.FileRenameInformation (10), not the
    // Win32 FILE_INFO_BY_HANDLE_CLASS.FileRenameInfo (3). The Win32 wrapper
    // can reject relative names with ERROR_INVALID_PARAMETER.
    [StructLayout(LayoutKind.Sequential)]
    struct IoStatusBlock { public IntPtr Status; public UIntPtr Information; }
    [DllImport("ntdll.dll",ExactSpelling=true)]
    static extern int NtSetInformationFile(SafeFileHandle handle,out IoStatusBlock io,IntPtr info,uint size,int kind);
    [DllImport("ntdll.dll",ExactSpelling=true)]
    static extern uint RtlNtStatusToDosError(int status);
    static string ResolvedPath(SafeFileHandle handle)
    {
        var resolved=new StringBuilder(32768);
        uint n=FinalPath(handle,resolved,(uint)resolved.Capacity,0);
        if(n==0)throw new Win32Exception(Marshal.GetLastWin32Error());
        if(n>=resolved.Capacity)throw new IOException("Resolved file path exceeds limit");
        return resolved.ToString();
    }
    internal static void DeleteManagement(SafeFileHandle handle)
    {
        int delete=1;
        if(!SetFileInformationByHandle(handle,4,ref delete,4))throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    internal static void RenameManagement(SafeFileHandle handle,string destination,bool replaceExisting=false)
    {
        string full=RequireLocalDisk(destination);
        string name=Path.GetFileName(full);
        if(!MainForm.SafeWindowsName(name))throw new IOException("Unsafe rename destination name");
        using var parent=OpenManagement(Path.GetDirectoryName(full)!,true,false);
        if(Identify(handle).Volume!=Identify(parent).Volume)throw new IOException("Rename must stay on the same volume");
        // NtSetInformationFile supports a simple name with RootDirectory=NULL
        // for a rename within the source directory. For a cross-directory
        // move, use the verified and pinned destination-directory handle.
        // Compare the actual handle paths, not caller-supplied path strings.
        string? sourceParent=Path.GetDirectoryName(ResolvedPath(handle));
        bool sameParent=sourceParent!=null&&string.Equals(Path.TrimEndingDirectorySeparator(sourceParent),
            Path.TrimEndingDirectorySeparator(ResolvedPath(parent)),StringComparison.Ordinal);
        byte[] bytes=Encoding.Unicode.GetBytes(name);
        int rootOffset=IntPtr.Size==8?8:4, lengthOffset=rootOffset+IntPtr.Size, nameOffset=lengthOffset+4;
        int size=checked(nameOffset+bytes.Length+2);
        IntPtr native=Marshal.AllocHGlobal(size);
        try{
            Marshal.Copy(new byte[size],0,native,size);
            Marshal.WriteByte(native,0,replaceExisting?(byte)1:(byte)0);
            Marshal.WriteIntPtr(native,rootOffset,sameParent?IntPtr.Zero:parent.DangerousGetHandle());
            Marshal.WriteInt32(native,lengthOffset,bytes.Length);
            Marshal.Copy(bytes,0,native+nameOffset,bytes.Length);
            // All source handles are opened synchronously (no OVERLAPPED).
            // No pathname-based retry or fallback if the native rename fails.
            int status=NtSetInformationFile(handle,out _,native,(uint)size,10);
            GC.KeepAlive(parent);
            if(status!=0)throw new Win32Exception(unchecked((int)RtlNtStatusToDosError(status)));
        }finally{Marshal.FreeHGlobal(native);}
    }
    // Pin and verify a cache object before deleting it. No path-based delete fallback.
    internal static SafeFileHandle OpenCacheDelete(string path,string root,bool directory)
    {
        string full=RequireLocalDisk(path),basePath=Path.TrimEndingDirectorySeparator(RequireLocalDisk(root));
        string relative=Path.GetRelativePath(basePath,full);
        if(relative=="."||Path.IsPathRooted(relative)||relative==".."||relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal))
            throw new IOException("Cache path outside root");
        string drive=Path.GetPathRoot(full)??"";
        if(drive.Length!=3||new DriveInfo(drive).DriveType is not (DriveType.Fixed or DriveType.Removable)||full[3..].Contains(':'))
            throw new IOException("Cache deletion requires a local disk");
        FolderTransfer.CheckLocal(full,directory);
        var h=Open(SecurityHardening.ExtendedPath(full),directory?0x10080u:0x80010000u,1,IntPtr.Zero,3,0x02200000u,IntPtr.Zero);
        if(h.IsInvalid){int error=Marshal.GetLastWin32Error();h.Dispose();throw new Win32Exception(error);}
        try{
            if(!GetFileInformationByHandle(h,out var info))throw new Win32Exception(Marshal.GetLastWin32Error());
            if((info.Attributes&0x400u)!=0||((info.Attributes&0x10u)!=0)!=directory||(!directory&&info.Links!=1))
                throw new IOException("Unsafe cache object");
            var resolved=new StringBuilder(32768);uint n=FinalPath(h,resolved,(uint)resolved.Capacity,0);
            if(n==0||n>=resolved.Capacity||!string.Equals(resolved.ToString(),SecurityHardening.ExtendedPath(full),StringComparison.OrdinalIgnoreCase))
                throw new IOException("Cache object path changed");
            return h;
        }catch{h.Dispose();throw;}
    }
    internal static void DeleteLocalObject(string path,bool directory)
    {
        using var handle=OpenCacheDelete(path,Path.GetDirectoryName(path)!,directory);
        DeleteManagement(handle);
    }
    internal static byte[] HashAndDeleteTemp(string path,CancellationToken ct)
    {
        using var handle=OpenCacheDelete(path,Path.GetDirectoryName(path)!,false);
        using var stream=new FileStream(handle,FileAccess.Read);
        try{
            using var hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            byte[] buffer=new byte[256*1024];int n;
            while((n=stream.Read(buffer))>0){ct.ThrowIfCancellationRequested();hash.AppendData(buffer,0,n);}
            return hash.GetHashAndReset();
        }finally{DeleteManagement(handle);}
    }
    public static FileStream OpenSource(string path)
    {
        string full=RequireLocalDisk(path);
        string root=Path.GetPathRoot(full)??"";
        // Exclude UNC, device paths, network drives, junctions and symlinks for destructive moves.
        if(root.Length!=3 || root[1]!=':' || full[3..].Contains(':') || new DriveInfo(root).DriveType!=DriveType.Fixed)
            throw new IOException(I18n.T("安全移動僅支援本機固定磁碟上的一般檔案。"));
        for(string? p=full;p!=null;p=Path.GetDirectoryName(p))
            if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)
                throw new IOException(I18n.T("安全移動拒絕重解析點及其子路徑。"));
        // GENERIC_READ | DELETE, share READ only, OPEN_EXISTING, OPEN_REPARSE_POINT.
        var handle=Open(SecurityHardening.ExtendedPath(full),0x80010000u,1,IntPtr.Zero,3,0x00200000u,IntPtr.Zero);
        if(handle.IsInvalid){int error=Marshal.GetLastWin32Error();handle.Dispose();throw new Win32Exception(error);}
        try
        {
            if(!GetFileInformationByHandle(handle,out var info))throw new Win32Exception(Marshal.GetLastWin32Error());
            if((info.Attributes&0x410u)!=0||info.Links!=1)
                throw new IOException(I18n.T("安全移動僅支援單一連結的一般檔案。"));
            var resolved=new StringBuilder(32768);
            uint n=FinalPath(handle,resolved,(uint)resolved.Capacity,0);
            if(n==0||n>=resolved.Capacity||!string.Equals(resolved.ToString(),SecurityHardening.ExtendedPath(full),StringComparison.OrdinalIgnoreCase))
                throw new IOException(I18n.T("安全移動拒絕重解析點及其子路徑。"));
            return new FileStream(handle,FileAccess.Read,4096,false);
        }
        catch {handle.Dispose();throw;}
    }
    internal static FileStream OpenResumeFile(string path,bool create)
    {
        string full=RequireLocalDisk(path);
        FolderTransfer.CheckLocal(Path.GetDirectoryName(full)!,true);
        // GENERIC_READ | GENERIC_WRITE | DELETE, no sharing, CREATE_NEW / OPEN_EXISTING,
        // OPEN_REPARSE_POINT. Never follow an existing final-component symlink.
        var handle=Open(SecurityHardening.ExtendedPath(full),0xc0010000u,0,IntPtr.Zero,create?1u:3u,0x10200000u,IntPtr.Zero);
        if(handle.IsInvalid){int error=Marshal.GetLastWin32Error();handle.Dispose();throw new Win32Exception(error);}
        try{
            if(!GetFileInformationByHandle(handle,out var info))throw new Win32Exception(Marshal.GetLastWin32Error());
            if((info.Attributes&0x610u)!=0||info.Links!=1)throw new IOException(I18n.T("續傳暫存無效或不完整；請檢查暫存檔後再重試。"));
            var resolved=new StringBuilder(32768);
            uint n=FinalPath(handle,resolved,(uint)resolved.Capacity,0);
            if(n==0||n>=resolved.Capacity||!string.Equals(resolved.ToString(),SecurityHardening.ExtendedPath(full),StringComparison.OrdinalIgnoreCase))throw new IOException(I18n.T("續傳暫存無效或不完整；請檢查暫存檔後再重試。"));
            return new FileStream(handle,FileAccess.ReadWrite,4096,false);
        }catch{handle.Dispose();throw;}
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
