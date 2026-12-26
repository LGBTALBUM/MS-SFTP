using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace MsSftp;

// A preview is a bounded, read-only memory snapshot, never a file or browser navigation.
internal static class QuickLook
{
    internal const int TextLimit=512*1024, ImageLimit=8*1024*1024;
    const int MaxDimension=8192;
    const long MaxPixels=24_000_000;
    internal sealed class Rejected(string key):IOException(key) { internal string Key=>Message; }
    internal sealed record Content(string Kind,int Bytes,string Text="",string Mime="",byte[]? Image=null,int Width=0,int Height=0,byte[]? Media=null);
    static Rejected Bad()=>new("無法預覽此檔案的格式或內容。");
    static Rejected Large()=>new("檔案超過快速預覽大小限制。");
    static readonly HashSet<string> TextExtensions=new(StringComparer.OrdinalIgnoreCase){
        ".txt",".md",".markdown",".log",".csv",".tsv",".json",".jsonl",".xml",".html",".htm",".svg",".css",
        ".yaml",".yml",".toml",".ini",".cfg",".conf",".properties",".cs",".csproj",".sln",".slnx",".props",".targets",
        ".js",".mjs",".cjs",".ts",".tsx",".jsx",".py",".rb",".go",".rs",".java",".kt",".swift",".c",".h",".cpp",".hpp",
        ".sh",".zsh",".bash",".ps1",".bat",".cmd",".sql",".lua",".php",".vue",".svelte",".rst",".tex",".srt",".vtt",".lrc"
    };
    static readonly HashSet<string> TextNames=new(StringComparer.OrdinalIgnoreCase){"README","LICENSE","LICENCE","COPYING","CHANGELOG","Makefile","Dockerfile",".gitignore",".gitattributes",".editorconfig"};
    internal static string Kind(string name)
    {
        string ext=Path.GetExtension(name).ToLowerInvariant();
        return ext switch{
            ".png"=>"png", ".jpg" or ".jpeg"=>"jpeg", ".gif"=>"gif", ".webp"=>"webp",
            ".mp3"=>"mp3", ".wav"=>"wav", ".flac"=>"flac", ".ogg" or ".oga"=>"ogg", ".opus"=>"opus",
            ".aac"=>"aac", ".m4a"=>"m4a", ".mp4" or ".m4v"=>"mp4", ".mov"=>"mov", ".webm"=>"webm",
            _ when TextExtensions.Contains(ext)||TextNames.Contains(name)=>"text", _=>""
        };
    }
    internal static int Limit(string kind)=>kind=="text"?TextLimit:kind is "png" or "jpeg" or "gif" or "webp"?ImageLimit:QuickLookMedia.IsMedia(kind)?QuickLookMedia.Limit(kind):throw Bad();
    internal static void CheckLength(long length,int limit)
    {
        if(length>limit)throw Large();
        if(length>=0)TransferBudget.CheckStreamingSelection([length]);
    }
    internal static byte[] Read(Stream source,long expected,int limit,CancellationToken ct)
    {
        CheckLength(expected,limit);
        // Known lengths need just one allocation, including large media.
        if(expected>=0){
            var bytes=new byte[(int)expected];int offset=0;
            while(offset<bytes.Length){
                ct.ThrowIfCancellationRequested();
                int n=TransferBudget.ReadWithIdleTimeout(source,bytes.AsMemory(offset,Math.Min(64*1024,bytes.Length-offset)),ct);
                if(n==0)throw new IOException("Preview source ended early.");
                offset+=n;
            }
            ct.ThrowIfCancellationRequested();
            if(TransferBudget.ReadWithIdleTimeout(source,new byte[1],ct)!=0)throw new IOException("Preview source grew during read.");
            ct.ThrowIfCancellationRequested();return bytes;
        }
        using var output=new BoundedOutput(limit);
        byte[] block=new byte[64*1024];
        while(true){
            ct.ThrowIfCancellationRequested();
            int count=(int)Math.Min(block.Length,limit-output.Length+1);
            int n=TransferBudget.ReadWithIdleTimeout(source,block.AsMemory(0,count),ct);
            if(n==0)break;
            output.Write(block,0,n);
        }
        ct.ThrowIfCancellationRequested();
        TransferBudget.ValidateLength(expected,output.Length);
        return output.Bytes();
    }
    // FluentFTP DownloadStream may seek or write asynchronously. Bound every
    // write and resize before allocating; the sink is not a filesystem object.
    internal sealed class BoundedOutput(int limit):Stream
    {
        readonly MemoryStream inner=new();
        internal byte[] Bytes()=>inner.ToArray();
        void Bound(long end){if(end<0||end>limit)throw Large();CheckLength(end,limit);}
        public override bool CanRead=>true;
        public override bool CanSeek=>true;
        public override bool CanWrite=>true;
        public override long Length=>inner.Length;
        public override long Position{get=>inner.Position;set{Bound(value);inner.Position=value;}}
        public override void Flush(){}
        public override int Read(byte[] buffer,int offset,int count)=>inner.Read(buffer,offset,count);
        public override long Seek(long offset,SeekOrigin origin){
            long start=origin switch{SeekOrigin.Begin=>0,SeekOrigin.Current=>Position,SeekOrigin.End=>Length,_=>throw new ArgumentOutOfRangeException(nameof(origin))};
            Position=checked(start+offset);return Position;
        }
        public override void SetLength(long value){Bound(value);inner.SetLength(value);}
        public override void Write(byte[] buffer,int offset,int count)=>Write(buffer.AsSpan(offset,count));
        public override void Write(ReadOnlySpan<byte> buffer){Bound(checked(Position+buffer.Length));inner.Write(buffer);}
        public override void WriteByte(byte value){Bound(checked(Position+1));inner.WriteByte(value);}
        public override Task WriteAsync(byte[] buffer,int offset,int count,CancellationToken ct){ct.ThrowIfCancellationRequested();Write(buffer,offset,count);return Task.CompletedTask;}
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken ct=default){ct.ThrowIfCancellationRequested();Write(buffer.Span);return ValueTask.CompletedTask;}
        protected override void Dispose(bool disposing){if(disposing)inner.Dispose();base.Dispose(disposing);}
    }
    internal static byte[] Local(string path,int limit,CancellationToken ct){
        using var handle=SafeMove.OpenManagement(path,false,false,readData:true);
        using var stream=new FileStream(handle,FileAccess.Read);
        return Read(stream,stream.Length,limit,ct);
    }
    internal static byte[] Sftp(ServerSettings settings,string path,int limit,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        using var client=settings.Connect();
        FolderTransfer.CheckRemote(client,path,false,ct);
        var before=client.GetAttributes(path);
        if(!before.IsRegularFile)throw Bad();
        CheckLength(before.Size,limit);
        byte[] bytes;
        using(var source=client.OpenRead(path))bytes=Read(source,before.Size,limit,ct);
        ct.ThrowIfCancellationRequested();
        var after=client.GetAttributes(path);
        if(!after.IsRegularFile||after.Size!=before.Size||after.LastWriteTimeUtc!=before.LastWriteTimeUtc)throw Bad();
        return bytes;
    }
    internal static Content Decode(string kind,byte[] bytes)
    {
        CheckLength(bytes.Length,Limit(kind));
        if(kind=="text")return new("text",bytes.Length,Text(bytes));
        if(QuickLookMedia.IsMedia(kind))return QuickLookMedia.Decode(kind,bytes);
        (int w,int h)=kind switch{
            "png"=>Png(bytes), "jpeg"=>Jpeg(bytes), "gif"=>Gif(bytes), "webp"=>Webp(bytes), _=>throw Bad()
        };
        Dimensions(w,h);
        return new("image",bytes.Length,Mime:"image/"+kind,Image:bytes,Width:w,Height:h);
    }
    static string Text(byte[] bytes)
    {
        ReadOnlySpan<byte> span=bytes;Encoding encoding=new UTF8Encoding(false,true);
        if(span.StartsWith(new byte[]{0xff,0xfe,0,0})){encoding=new UTF32Encoding(false,true,true);span=span[4..];}
        else if(span.StartsWith(new byte[]{0,0,0xfe,0xff})){encoding=new UTF32Encoding(true,true,true);span=span[4..];}
        else if(span.StartsWith(new byte[]{0xff,0xfe})){encoding=new UnicodeEncoding(false,true,true);span=span[2..];}
        else if(span.StartsWith(new byte[]{0xfe,0xff})){encoding=new UnicodeEncoding(true,true,true);span=span[2..];}
        else if(span.StartsWith(new byte[]{0xef,0xbb,0xbf}))span=span[3..];
        string text;
        try{text=encoding.GetString(span);}catch(DecoderFallbackException){throw Bad();}
        var output=new StringBuilder(text.Length);
        foreach(var r in text.EnumerateRunes()){
            var c=Rune.GetUnicodeCategory(r);
            if(c==UnicodeCategory.Control&&r.Value is not (9 or 10 or 13))throw Bad();
            if(c is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                output.Append("[U+").Append(r.Value.ToString("X4",CultureInfo.InvariantCulture)).Append(']');
            else output.Append(r.ToString());
        }
        return output.ToString();
    }
    static void Dimensions(int w,int h)
    {
        if(w<=0||h<=0||w>MaxDimension||h>MaxDimension||(long)w*h>MaxPixels)throw new Rejected("圖片尺寸超過快速預覽限制。");
    }
    static int Be16(ReadOnlySpan<byte> b)=>BinaryPrimitives.ReadUInt16BigEndian(b);
    static int Le16(ReadOnlySpan<byte> b)=>BinaryPrimitives.ReadUInt16LittleEndian(b);
    static uint Be32(ReadOnlySpan<byte> b)=>BinaryPrimitives.ReadUInt32BigEndian(b);
    static uint Le32(ReadOnlySpan<byte> b)=>BinaryPrimitives.ReadUInt32LittleEndian(b);
    static int Le24(ReadOnlySpan<byte> b)=>b[0]|(b[1]<<8)|(b[2]<<16);
    static (int,int) Png(ReadOnlySpan<byte> b)
    {
        if(b.Length<33||!b[..8].SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})||Be32(b[8..])!=13||!b.Slice(12,4).SequenceEqual("IHDR"u8))throw Bad();
        uint width=Be32(b[16..]),height=Be32(b[20..]);
        if(width>MaxDimension||height>MaxDimension)throw new Rejected("圖片尺寸超過快速預覽限制。");
        int w=(int)width,h=(int)height;Dimensions(w,h);
        int p=8;bool data=false;
        while(p<=b.Length-12){
            uint n=Be32(b[p..]);if(n>(uint)(b.Length-p-12))throw Bad();
            var tag=b.Slice(p+4,4);
            // Animated PNG is deferred until the media preview phase.
            if(tag.SequenceEqual("acTL"u8)||tag.SequenceEqual("fcTL"u8)||tag.SequenceEqual("fdAT"u8))throw Bad();
            if(tag.SequenceEqual("IHDR"u8)&&p!=8)throw Bad();
            if(tag.SequenceEqual("IDAT"u8))data=true;
            p+=12+(int)n;
            if(tag.SequenceEqual("IEND"u8)){if(n!=0||!data||p!=b.Length)throw Bad();return(w,h);}
        }
        throw Bad();
    }
    static (int,int) Jpeg(ReadOnlySpan<byte> b)
    {
        if(b.Length<4||b[0]!=0xff||b[1]!=0xd8||b[^2]!=0xff||b[^1]!=0xd9)throw Bad();
        int p=2,w=0,h=0;bool scan=false,sawScan=false;
        while(p<b.Length){
            if(scan){
                // Skip entropy bytes, byte-stuffing and restart markers, but
                // process later scans/markers so a second SOF/DNL cannot relax dimensions.
                while(p<b.Length&&b[p]!=0xff)p++;
                if(p==b.Length)throw Bad();
            }else if(b[p]!=0xff)throw Bad();
            p++;
            while(p<b.Length&&b[p]==0xff)p++;
            if(p>=b.Length)throw Bad();
            byte marker=b[p++];
            if(scan&&(marker==0x00||(marker is >=0xd0 and <=0xd7)))continue;
            scan=false;
            if(marker==0xd9){if(!sawScan||w==0||p!=b.Length)throw Bad();return(w,h);}
            if(marker is not (0xc0 or 0xc1 or 0xc2 or 0xc4 or 0xdb or 0xdd or 0xda or >=0xe0 and <=0xef or 0xfe)||p>b.Length-2)throw Bad();
            int n=Be16(b[p..]);if(n<2||n>b.Length-p)throw Bad();
            if(marker is >=0xc0 and <=0xcf and not (0xc4 or 0xc8 or 0xcc)){
                if(marker is not (0xc0 or 0xc1 or 0xc2)||w!=0||n<8)throw Bad();
                h=Be16(b[(p+3)..]);w=Be16(b[(p+5)..]);Dimensions(w,h);
            }
            if(marker==0xda){if(w==0)throw Bad();scan=true;sawScan=true;}
            p+=n;
        }
        throw Bad();
    }
    static (int,int) Gif(ReadOnlySpan<byte> b)
    {
        if(b.Length<14||!(b[..6].SequenceEqual("GIF87a"u8)||b[..6].SequenceEqual("GIF89a"u8)))throw Bad();
        int w=Le16(b[6..]),h=Le16(b[8..]);Dimensions(w,h);
        int p=13+((b[10]&0x80)!=0?3*(2<<(b[10]&7)):0);bool frame=false;
        while(p<b.Length){
            byte type=b[p++];
            if(type==0x3b){if(!frame||p!=b.Length)throw Bad();return(w,h);}
            if(type==0x21){if(p>=b.Length)throw Bad();p++;p=GifBlocks(b,p);continue;}
            if(type!=0x2c||frame||p>b.Length-9)throw Bad();
            frame=true;
            int x=Le16(b[p..]),y=Le16(b[(p+2)..]),fw=Le16(b[(p+4)..]),fh=Le16(b[(p+6)..]);Dimensions(fw,fh);
            if(x+fw>w||y+fh>h)throw Bad();
            byte packed=b[p+8];p+=9+((packed&0x80)!=0?3*(2<<(packed&7)):0);
            if(p>=b.Length||b[p] is <2 or >8)throw Bad();
            p=GifBlocks(b,p+1);
        }
        throw Bad();
    }
    static int GifBlocks(ReadOnlySpan<byte> b,int p)
    {
        while(p<b.Length){int n=b[p++];if(n==0)return p;if(n>b.Length-p)throw Bad();p+=n;}
        throw Bad();
    }
    static (int,int) Webp(ReadOnlySpan<byte> b)
    {
        if(b.Length<20||!b[..4].SequenceEqual("RIFF"u8)||Le32(b[4..])!=(uint)(b.Length-8)||!b.Slice(8,4).SequenceEqual("WEBP"u8))throw Bad();
        int p=12,w=0,h=0,cw=0,ch=0;
        while(p<=b.Length-8){
            var tag=b.Slice(p,4);uint size=Le32(b[(p+4)..]);long padded=(long)size+(size&1);
            if(padded>b.Length-p-8)throw Bad();
            var data=b.Slice(p+8,(int)size);
            if(tag.SequenceEqual("ANIM"u8)||tag.SequenceEqual("ANMF"u8))throw Bad();
            if(tag.SequenceEqual("VP8X"u8)){
                if(p!=12||data.Length!=10||(data[0]&2)!=0)throw Bad();
                cw=1+Le24(data[4..]);ch=1+Le24(data[7..]);Dimensions(cw,ch);
            }else if(tag.SequenceEqual("VP8 "u8)){
                if(w!=0||data.Length<10||(data[0]&1)!=0||!data.Slice(3,3).SequenceEqual(new byte[]{0x9d,0x01,0x2a}))throw Bad();
                w=Le16(data[6..])&0x3fff;h=Le16(data[8..])&0x3fff;Dimensions(w,h);
            }else if(tag.SequenceEqual("VP8L"u8)){
                if(w!=0||data.Length<5||data[0]!=0x2f)throw Bad();
                uint bits=Le32(data[1..]);if((bits>>29)!=0)throw Bad();
                w=1+(int)(bits&0x3fff);h=1+(int)((bits>>14)&0x3fff);Dimensions(w,h);
            }
            p+=8+(int)padded;
        }
        if(p!=b.Length||w==0||(cw!=0&&(cw!=w||ch!=h)))throw Bad();
        return(w,h);
    }
}
