using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace MsSftp;

// Shell virtual files: one FILEGROUPDESCRIPTORW, indexed FILECONTENTS (native IStream).
// COPY only. No CF_HDROP or source deletion for virtual files.
// shldisp.h: BOOL is a 32-bit Win32 BOOL, not VARIANT_BOOL.
[ComVisible(true), Guid("3D8B0590-F691-11D2-8EA9-006097DF5BD4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IShellAsyncCapability
{
    [PreserveSig] int SetAsyncMode([MarshalAs(UnmanagedType.Bool)] bool enabled);
    [PreserveSig] int GetAsyncMode([MarshalAs(UnmanagedType.Bool)] out bool enabled);
    [PreserveSig] int StartOperation(IntPtr reserved);
    [PreserveSig] int InOperation([MarshalAs(UnmanagedType.Bool)] out bool active);
    [PreserveSig] int EndOperation(int result, IntPtr reserved, uint effect);
}
[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
internal sealed class VirtualFileDrop : ComDataObject, IShellAsyncCapability
{
    internal record Item(string Name, long Size);
    const int BadFormat = unchecked((int)0x80040064), BadIndex = unchecked((int)0x80040068),
        BadMedium = unchecked((int)0x80040069), NotImpl = unchecked((int)0x80004001),
        BadAspect = unchecked((int)0x8004006B), NoAdvise = unchecked((int)0x80040003);
    static readonly short Descriptor = Register("FileGroupDescriptorW"), Contents = Register("FileContents"),
        Preferred = Register("Preferred DropEffect"), InLoop = Register("InShellDragLoop");
    readonly Item[] items;
    readonly Func<int, string> materialize;
    readonly Func<int,IntPtr>? openStream;
    readonly Func<bool> released;
    readonly Action<string> report;
    readonly Action<string> diagnostic;
    readonly object lifecycle = new();
    bool asyncMode, asyncStarted, asyncEnded, dragReturned, expired;
    long lastIdle=System.Diagnostics.Stopwatch.GetTimestamp();
    int activeContents;
    IntPtr asyncReference;
    internal bool Expired { get { lock(lifecycle) return expired; } }
    internal bool AsyncStarted { get { lock(lifecycle) return asyncStarted; } }
    internal bool HasOutstandingWork { get { lock(lifecycle) return (asyncStarted&&!asyncEnded&&!expired)||activeContents>0; } }
    // Expiry rejects future contents but does not release streams held by the target.
    // Active materialisation must actually return before the shared backend can be reused.
    internal bool ExpireIfNeeded(bool cancelled,TimeSpan wait)
    {
        lock(lifecycle){
            if(expired||asyncEnded||!dragReturned)return false;
            if(!cancelled&&(!asyncStarted||activeContents!=0||System.Diagnostics.Stopwatch.GetElapsedTime(lastIdle)<wait))return false;
            expired=true;
            // Release only our own extra AddRef. COM clients retain their own references.
            ReleaseAsyncReference();return true;
        }
    }
    public int SetAsyncMode(bool enabled)
    {
        lock(lifecycle) {
            if(dragReturned||asyncStarted)return unchecked((int)0x80004005);
            if(enabled&&!asyncMode)asyncReference=Marshal.GetComInterfaceForObject(this,typeof(IShellAsyncCapability));
            if(!enabled&&asyncMode)ReleaseAsyncReference();
            asyncMode=enabled;return 0;
        }
    }
    public int GetAsyncMode(out bool enabled){lock(lifecycle)enabled=asyncMode;return 0;}
    public int StartOperation(IntPtr reserved)
    {
        lock(lifecycle){if(!asyncMode||dragReturned||asyncEnded||asyncStarted||expired)return unchecked((int)0x80004005);asyncStarted=true;}
        diagnostic(I18n.T("OLE Async StartOperation：目標開始非同步擷取。"));return 0;
    }
    public int InOperation(out bool active){lock(lifecycle)active=asyncStarted&&!asyncEnded&&!expired;return 0;}
    public int EndOperation(int result,IntPtr reserved,uint effect)
    {
        lock(lifecycle){if(!asyncStarted||asyncEnded)return unchecked((int)0x80004005);asyncEnded=true;ReleaseAsyncReference();}
        string msg=I18n.F("OLE Async EndOperation：HRESULT=0x{0:X8}，Effect=0x{1:X8}；遠端原檔保留。", result, effect);
        if(result!=0)report(msg);else diagnostic(msg);return 0;
    }
    internal void FinishDrag(bool accepted)
    {
        lock(lifecycle){dragReturned=true;lastIdle=System.Diagnostics.Stopwatch.GetTimestamp();if(!accepted)expired=true;if(expired||!asyncStarted||asyncEnded)ReleaseAsyncReference();}
    }
    void ReleaseAsyncReference(){if(asyncReference!=IntPtr.Zero){var ptr=asyncReference;asyncReference=IntPtr.Zero;Marshal.Release(ptr);}}

    int descriptorRequests, contentRequests, earlyContentRequests, streamsProvided;
    internal int DescriptorRequests => Volatile.Read(ref descriptorRequests);
    internal int ContentRequests => Volatile.Read(ref contentRequests);
    internal int EarlyContentRequests => Volatile.Read(ref earlyContentRequests);
    internal int StreamsProvided => Volatile.Read(ref streamsProvided);
    public VirtualFileDrop(Item[] items, Func<int,string> materialize, Func<bool> released, Action<string> report, Action<string> diagnostic, Func<int,IntPtr>? openStream=null)
    { this.openStream=openStream; this.items=items; this.materialize=materialize; this.released=released; this.report=report; this.diagnostic=diagnostic; }
    static short Register(string name) { uint id=RegisterClipboardFormat(name); if(id==0)throw new System.ComponentModel.Win32Exception();return unchecked((short)id); }
    static FORMATETC Format(short id, TYMED medium, int index=-1)=>new(){cfFormat=id,dwAspect=DVASPECT.DVASPECT_CONTENT,lindex=index,ptd=IntPtr.Zero,tymed=medium};
    FORMATETC[] Formats()=>[Format(Descriptor,TYMED.TYMED_HGLOBAL), .. Enumerable.Range(0,items.Length).Select(i=>Format(Contents,TYMED.TYMED_ISTREAM,i)),Format(Preferred,TYMED.TYMED_HGLOBAL),Format(InLoop,TYMED.TYMED_HGLOBAL)];
    public int QueryGetData(ref FORMATETC f)
    {
        if(f.dwAspect!=DVASPECT.DVASPECT_CONTENT)return BadAspect;
        if(f.cfFormat==Contents){if((f.lindex<0&&!(f.lindex==-1&&items.Length==1))||f.lindex>=items.Length)return BadIndex;return (f.tymed&TYMED.TYMED_ISTREAM)!=0?0:BadMedium;}
        if(f.cfFormat!=Descriptor&&f.cfFormat!=Preferred&&f.cfFormat!=InLoop)return BadFormat;
        return (f.tymed&TYMED.TYMED_HGLOBAL)!=0?0:BadMedium;
    }
    internal bool TryBeginStreamRead(){lock(lifecycle){if(expired||asyncEnded||(dragReturned&&!asyncStarted))return false;activeContents++;return true;}}
    internal void EndStreamRead(){lock(lifecycle){activeContents--;lastIdle=System.Diagnostics.Stopwatch.GetTimestamp();}}
    public void GetData(ref FORMATETC f,out STGMEDIUM medium)
    {
        medium=default;int hr=QueryGetData(ref f);if(hr!=0)throw new COMException(I18n.T("Unsupported clipboard format"),hr);
        if(f.cfFormat==Contents)
        {
            Interlocked.Increment(ref contentRequests);
            // Shell is told not to render while still dragging; do not download on hover.
            if(!released())
            {
                Interlocked.Increment(ref earlyContentRequests);
                throw new COMException(I18n.T("File contents are available after drop"),unchecked((int)0x8000000A));
            }
            lock(lifecycle){if(expired||asyncEnded||(dragReturned&&!asyncStarted))throw new COMException(I18n.T("File extraction has ended"),unchecked((int)0x8003001E));activeContents++;}
            try {
                IntPtr stream;
                if(openStream!=null)stream=openStream(Math.Max(0,f.lindex));
                else {
                    string path=materialize(Math.Max(0,f.lindex));
                    hr=SHCreateStreamOnFileEx(path,0x20,0,false,IntPtr.Zero,out stream);
                    Marshal.ThrowExceptionForHR(hr);
                }
                if(stream==IntPtr.Zero)throw new IOException(I18n.T("IStream unavailable"));
                medium=new STGMEDIUM{tymed=TYMED.TYMED_ISTREAM,unionmember=stream,pUnkForRelease=null};
                Interlocked.Increment(ref streamsProvided);
            }catch(Exception ex){report(I18n.F("Virtual FileContents 失敗：{0} (0x{1:X8})：{2}", ex.GetType().Name, ex.HResult, ex.Message));throw new COMException(ex.Message,unchecked((int)0x8003001E));}
            finally{lock(lifecycle){activeContents--;lastIdle=System.Diagnostics.Stopwatch.GetTimestamp();}}
            return;
        }
        if(f.cfFormat==Descriptor)Interlocked.Increment(ref descriptorRequests);
        byte[] bytes=f.cfFormat==Descriptor?BuildDescriptor(items):BitConverter.GetBytes(f.cfFormat==Preferred?1:released()?0:1);
        IntPtr h=GlobalAlloc(0x42,(UIntPtr)(uint)bytes.Length); // GMEM_MOVEABLE | GMEM_ZEROINIT
        if(h==IntPtr.Zero)throw new OutOfMemoryException();
        IntPtr ptr=GlobalLock(h);
        if(ptr==IntPtr.Zero){GlobalFree(h);throw new System.ComponentModel.Win32Exception();}
        try {Marshal.Copy(bytes,0,ptr,bytes.Length);}catch{GlobalUnlock(h);GlobalFree(h);throw;}
        GlobalUnlock(h);
        medium=new STGMEDIUM{tymed=TYMED.TYMED_HGLOBAL,unionmember=h,pUnkForRelease=null};
    }
    internal static byte[] BuildDescriptor(Item[] items)
    {
        // FILEDESCRIPTORW is 592 bytes: flags at 0, attributes 36, size high/low 64/68, WCHAR[260] at 72.
        byte[] bytes=new byte[checked(4+592*items.Length)];
        void Put(int offset,uint value)=>System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset,4),value);
        Put(0,(uint)items.Length);
        for(int i=0;i<items.Length;i++){
            var item=items[i];int o=4+i*592;
            if(item.Name.Length>259)throw new IOException(I18n.T("檔名超出 FILEDESCRIPTORW 限制。"));
            Put(o,0x80000004u|(item.Size>=0?0x40u:0)); // FD_UNICODE | FD_ATTRIBUTES | optional FD_FILESIZE
            Put(o+36,0x80); // FILE_ATTRIBUTE_NORMAL
            if(item.Size>=0){Put(o+64,(uint)((ulong)item.Size>>32));Put(o+68,(uint)item.Size);}
            Encoding.Unicode.GetBytes(item.Name).CopyTo(bytes,o+72);
        }
        return bytes;
    }
    public void GetDataHere(ref FORMATETC f,ref STGMEDIUM m)=>throw new COMException("GetDataHere",NotImpl);
    public int GetCanonicalFormatEtc(ref FORMATETC input,out FORMATETC output){output=input;output.ptd=IntPtr.Zero;return 0x00040130;}
    public void SetData(ref FORMATETC f,ref STGMEDIUM m,bool release)
    { // Shell may report the performed effect; accept only these notifications, never delete a source.
        string name=ClipboardName(f.cfFormat);
        if(name is not ("Performed DropEffect" or "Logical Performed DropEffect" or "Paste Succeeded"))throw new COMException("SetData",NotImpl);
        if(release){ReleaseStgMedium(ref m);m=default;}
    }
    static string ClipboardName(short id){var b=new StringBuilder(128);GetClipboardFormatName(unchecked((ushort)id),b,b.Capacity);return b.ToString();}
    public IEnumFORMATETC EnumFormatEtc(DATADIR direction)=>direction==DATADIR.DATADIR_GET?new FormatEnum(Formats()):throw new COMException("EnumFormatEtc",NotImpl);
    public int DAdvise(ref FORMATETC f,ADVF flags,IAdviseSink sink,out int connection){connection=0;return NoAdvise;}
    public void DUnadvise(int connection)=>throw new COMException("DUnadvise",NoAdvise);
    public int EnumDAdvise(out IEnumSTATDATA e){e=null!;return NoAdvise;}
    [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
    sealed class FormatEnum(FORMATETC[] formats,int position=0):IEnumFORMATETC
    {
        const int InvalidArg=unchecked((int)0x80070057);
        readonly object gate=new();
        int cursor=position;
        public int Next(int celt,FORMATETC[] rgelt,int[]? fetched)
        {
            if(fetched is {Length:>0})fetched[0]=0;
            if(celt<0||rgelt==null||celt>rgelt.Length||(celt>1&&fetched is not {Length:>0}))return InvalidArg;
            lock(gate){int n=0;while(n<celt&&cursor<formats.Length)rgelt[n++]=formats[cursor++];if(fetched is {Length:>0})fetched[0]=n;return n==celt?0:1;}
        }
        public int Skip(int celt){if(celt<0)return InvalidArg;lock(gate){int n=Math.Min(celt,formats.Length-cursor);cursor+=n;return n==celt?0:1;}}
        public int Reset(){lock(gate)cursor=0;return 0;}
        public void Clone(out IEnumFORMATETC e){lock(gate)e=new FormatEnum(formats,cursor);}
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClipboardFormatName(uint id,StringBuilder name,int max);
    [DllImport("kernel32.dll",SetLastError=true)] static extern IntPtr GlobalAlloc(uint flags,UIntPtr bytes);
    [DllImport("kernel32.dll",SetLastError=true)] static extern IntPtr GlobalLock(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr h);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr h);
    [DllImport("ole32.dll")] static extern void ReleaseStgMedium(ref STGMEDIUM medium);
    [DllImport("shlwapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] static extern int SHCreateStreamOnFileEx(string path,uint mode,uint attributes,[MarshalAs(UnmanagedType.Bool)]bool create,IntPtr template,out IntPtr stream);
}

[ComVisible(true),Guid("00000121-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IVirtualDropSource
{
    [PreserveSig] int QueryContinueDrag([MarshalAs(UnmanagedType.Bool)]bool escape,uint keyState);
    [PreserveSig] int GiveFeedback(uint effect);
}
[ComVisible(true),ClassInterface(ClassInterfaceType.None)]
internal sealed class VirtualDropSource : IVirtualDropSource
{
    volatile bool released;
    public bool Released => released;
    public int LastHResult {get;private set;} = unchecked((int)0x80004005);
    public uint LastEffect {get;private set;}
    public int QueryContinueDrag(bool escape,uint keys){if(escape)return 0x00040101;if((keys&1)==0){released=true;return 0x00040100;}return 0;}
    public int GiveFeedback(uint effect)=>0x00040102; // use system cursors
    [DllImport("ole32.dll")] static extern int DoDragDrop(IntPtr data,IntPtr source,uint allowed,out uint effect);
    public uint Run(VirtualFileDrop data)
    {
        IntPtr d=IntPtr.Zero,s=IntPtr.Zero;
        try{d=Marshal.GetComInterfaceForObject(data,typeof(ComDataObject));s=Marshal.GetComInterfaceForObject(this,typeof(IVirtualDropSource));int hr=DoDragDrop(d,s,1,out uint effect);LastHResult=hr;LastEffect=effect;Marshal.ThrowExceptionForHR(hr);return hr==0x00040100?effect:0;}
        finally{if(s!=IntPtr.Zero)Marshal.Release(s);if(d!=IntPtr.Zero)Marshal.Release(d);GC.KeepAlive(data);GC.KeepAlive(this);}
    }
}
