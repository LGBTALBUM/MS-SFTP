using System.Buffers.Binary;
using System.Globalization;

namespace MsSftp;

// This is a container/signature allowlist, not a media decoder. All decoding
// stays inside the WebView2 media pipeline. No playlist, URL, DRM or external
// executable is accepted here.
internal static class QuickLookMedia
{
    internal static int AudioLimit=>Environment.Is64BitProcess?64*1024*1024:32*1024*1024;
    internal static int VideoLimit=>Environment.Is64BitProcess?128*1024*1024:64*1024*1024;
    internal static string DisplayKind(string kind)=>kind switch{
        "mp3" or "wav" or "flac" or "ogg" or "opus" or "aac" or "m4a"=>"audio",
        "mp4" or "mov" or "webm"=>"video",_=>""
    };
    internal static bool IsMedia(string kind)=>DisplayKind(kind)!="";
    internal static int Limit(string kind)=>DisplayKind(kind) switch{
        "audio"=>AudioLimit,"video"=>VideoLimit,_=>throw Bad()
    };
    static QuickLook.Rejected Bad()=>new("無法預覽此檔案的格式或內容。");
    internal static QuickLook.Content Decode(string kind,byte[] bytes)
    {
        QuickLook.CheckLength(bytes.Length,Limit(kind));
        ReadOnlySpan<byte> b=bytes;
        string mime=kind switch{
            "mp3"=>Mp3(b)?"audio/mpeg":"",
            "wav"=>Wav(b)?"audio/wav":"",
            "flac"=>Flac(b)?"audio/flac":"",
            "ogg"=>Ogg(b,false)?"audio/ogg":"",
            "opus"=>Ogg(b,true)?"audio/ogg":"",
            "aac"=>Aac(b)?"audio/aac":"",
            "m4a"=>IsoMedia(b,false)?"audio/mp4":"",
            "mp4"=>IsoMedia(b,false)?"video/mp4":"",
            "mov"=>IsoMedia(b,true)?"video/quicktime":"",
            "webm"=>Webm(b)?"video/webm":"",
            _=>""
        };
        if(mime.Length==0)throw Bad();
        return new(DisplayKind(kind),bytes.Length,Mime:mime,Media:bytes);
    }

    static uint Le32(ReadOnlySpan<byte> b)=>BinaryPrimitives.ReadUInt32LittleEndian(b);
    static uint Be32(ReadOnlySpan<byte> b)=>BinaryPrimitives.ReadUInt32BigEndian(b);
    static int Le16(ReadOnlySpan<byte> b)=>BinaryPrimitives.ReadUInt16LittleEndian(b);
    static int SkipId3(ReadOnlySpan<byte> b)
    {
        if(b.Length<3||!b[..3].SequenceEqual("ID3"u8))return 0;
        if(b.Length<10||b[3] is <2 or >4||b[4]==255||((b[6]|b[7]|b[8]|b[9])&128)!=0)return -1;
        int n=(b[6]<<21)|(b[7]<<14)|(b[8]<<7)|b[9];
        // ID3v2.4 footer, if present, is not included in tag size.
        long p=10L+n+(b[3]==4&&(b[5]&0x10)!=0?10:0);
        return p<=b.Length?(int)p:-1;
    }
    static bool Mp3(ReadOnlySpan<byte> b)
    {
        int p=SkipId3(b);if(p<0||p>b.Length-4)return false;
        // MPEG Layer III, valid version, bitrate and sample-rate indices.
        return b[p]==0xff&&(b[p+1]&0xe6)==0xe2&&(b[p+1]&0x18)!=0x08&&
            ((b[p+2]&0xf0) is not (0 or 0xf0))&&(b[p+2]&0x0c)!=0x0c;
    }
    static bool Aac(ReadOnlySpan<byte> b)
    {
        int p=SkipId3(b);if(p<0||p>b.Length-7)return false;
        if(b[p]!=0xff||(b[p+1]&0xf6)!=0xf0||((b[p+2]>>2)&15)>=13)return false;
        int frame=((b[p+3]&3)<<11)|(b[p+4]<<3)|(b[p+5]>>5);
        return frame>=((b[p+1]&1)!=0?7:9)&&frame<=b.Length-p;
    }
    static bool Wav(ReadOnlySpan<byte> b)
    {
        if(b.Length<20||!b[..4].SequenceEqual("RIFF"u8)||!b.Slice(8,4).SequenceEqual("WAVE"u8)||Le32(b[4..])!=(uint)(b.Length-8))return false;
        int p=12,align=0;bool fmt=false,data=false;
        while(p<=b.Length-8){
            var tag=b.Slice(p,4);uint size=Le32(b[(p+4)..]);long padded=(long)size+(size&1);
            if(padded>b.Length-p-8)return false;
            var chunk=b.Slice(p+8,(int)size);
            if(tag.SequenceEqual("fmt "u8)){
                if(fmt||chunk.Length<16)return false;
                int format=Le16(chunk),channels=Le16(chunk[2..]),bits=Le16(chunk[14..]);uint rate=Le32(chunk[4..]);
                // Accept ordinary PCM/IEEE float, including extensible PCM/float.
                if(format==0xfffe){
                    if(chunk.Length<40||Le16(chunk[16..])<22)return false;
                    if(chunk.Slice(24,16).SequenceEqual(new byte[]{1,0,0,0,0,0,16,0,128,0,0,170,0,56,155,113}))format=1;
                    else if(chunk.Slice(24,16).SequenceEqual(new byte[]{3,0,0,0,0,0,16,0,128,0,0,170,0,56,155,113}))format=3;
                    else return false;
                }
                if(channels is <1 or >8||rate is <1 or >384000||
                    (format==1?(bits is not (8 or 16 or 24 or 32)):format==3?(bits is not (32 or 64)):true))return false;
                align=channels*(bits/8);
                if(Le16(chunk[12..])!=align||Le32(chunk[8..])!=rate*(uint)align)return false;
                fmt=true;
            }else if(tag.SequenceEqual("data"u8)){
                if(!fmt||data||size==0||size%(uint)align!=0)return false;
                data=true;
            }
            p+=8+(int)padded;
        }
        return p==b.Length&&fmt&&data;
    }
    static bool Flac(ReadOnlySpan<byte> b)
    {
        if(b.Length<43||!b[..4].SequenceEqual("fLaC"u8)||(b[4]&0x7f)!=0||
            b[5]!=0||b[6]!=0||b[7]!=34)return false;
        int rate=(b[18]<<12)|(b[19]<<4)|(b[20]>>4);
        return rate is >0 and <=384000;
    }
    static bool Ogg(ReadOnlySpan<byte> b,bool onlyOpus)
    {
        if(b.Length<28||!b[..4].SequenceEqual("OggS"u8)||b[4]!=0||(b[5]&2)==0||(b[5]&1)!=0)return false;
        int segments=b[26],at=27+segments;if(segments==0||at>b.Length)return false;
        int first=0,body=0;
        for(int i=0;i<segments;i++)body+=b[27+i];
        if(body>b.Length-at)return false;
        for(int i=0;i<segments;i++){first+=b[27+i];if(b[27+i]<255)break;}
        var packet=b.Slice(at,first);
        if(packet.Length>=19&&packet[..8].SequenceEqual("OpusHead"u8)&&packet[9] is >=1 and <=8)return true;
        return !onlyOpus&&packet.Length>=30&&packet[0]==1&&packet.Slice(1,6).SequenceEqual("vorbis"u8)&&packet[11] is >=1 and <=8;
    }

    static bool IsoMedia(ReadOnlySpan<byte> b,bool allowQuickTime)
    {
        // Complete top-level box boundaries; no fragmented-only segment, external
        // manifest or arbitrary HTML served under an MP4 type.
        int p=0,count=0;bool ftyp=false,moov=false,mdat=false;
        while(p<=b.Length-8){
            if(++count>16384)return false;
            ulong size=Be32(b[p..]);var tag=b.Slice(p+4,4);int header=8;
            if(size==1){if(p>b.Length-16)return false;size=BinaryPrimitives.ReadUInt64BigEndian(b[(p+8)..]);header=16;}
            else if(size==0)size=(ulong)(b.Length-p);
            if(size<(ulong)header||size>(ulong)(b.Length-p))return false;
            var data=b.Slice(p+header,(int)size-header);
            if(tag.SequenceEqual("ftyp"u8)){
                if(ftyp||p!=0||data.Length<8||data.Length>4096||(data.Length-8)%4!=0)return false;
                bool known=Brand(data[..4],allowQuickTime);
                for(int i=8;i<data.Length;i+=4)known|=Brand(data.Slice(i,4),allowQuickTime);
                if(!known)return false;ftyp=true;
            }else if(tag.SequenceEqual("moov"u8)){if(moov||data.Length<8)return false;moov=true;}
            else if(tag.SequenceEqual("mdat"u8)){if(data.Length>0)mdat=true;}
            p+=(int)size;
        }
        return p==b.Length&&ftyp&&moov&&mdat;
    }
    static bool Brand(ReadOnlySpan<byte> b,bool allowQuickTime)=>
        b.SequenceEqual("isom"u8)||b.SequenceEqual("mp41"u8)||b.SequenceEqual("mp42"u8)||
        (b[..3].SequenceEqual("iso"u8)&&b[3]>=(byte)'2'&&b[3]<=(byte)'9')||
        b.SequenceEqual("M4A "u8)||b.SequenceEqual("M4V "u8)||b.SequenceEqual("avc1"u8)||
        b.SequenceEqual("dash"u8)||b.SequenceEqual("MSNV"u8)||(allowQuickTime&&b.SequenceEqual("qt  "u8));

    static bool Vint(ReadOnlySpan<byte> b,ref int p,bool id,out ulong value)
    {
        value=0;if(p>=b.Length||b[p]==0)return false;
        int n=1,mark=128;while((b[p]&mark)==0){n++;mark>>=1;}
        if(n>(id?4:8)||n>b.Length-p)return false;
        value=id?b[p]:(ulong)(b[p]&(mark-1));
        for(int i=1;i<n;i++)value=(value<<8)|b[p+i];
        p+=n;
        return id||value!=((1UL<<(7*n))-1);
    }
    static bool Webm(ReadOnlySpan<byte> b)
    {
        int p=0;
        if(!Vint(b,ref p,true,out ulong id)||id!=0x1a45dfa3||!Vint(b,ref p,false,out ulong size)||
            size>4096||size>(ulong)(b.Length-p))return false;
        int end=p+(int)size;bool known=false;
        var header=b[..end];
        while(p<end){
            if(!Vint(header,ref p,true,out id)||!Vint(header,ref p,false,out size)||size>(ulong)(end-p))return false;
            if(id==0x4282){if(known||!b.Slice(p,(int)size).SequenceEqual("webm"u8))return false;known=true;}
            p+=(int)size;
        }
        return known&&Vint(b,ref p,true,out id)&&id==0x18538067&&p<b.Length;
    }
}

// Single-range HTTP responses over the immutable snapshot. No filesystem
// seek and no further network request is initiated by the renderer.
internal static class PreviewHttp
{
    internal sealed record Response(Stream Body,int Status,string Reason,string Headers);
    internal static Response Create(byte[] bytes,string mime,string method,string? range,bool media)
    {
        if(method is not ("GET" or "HEAD"))throw new ArgumentException("Unsupported preview method.");
        int length=bytes.Length,start=0,end=length-1,status=200;
        string baseHeaders="Content-Type: "+mime+"\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n";
        if(media)baseHeaders+="Accept-Ranges: bytes\r\n";
        if(media&&method=="GET"&&range!=null){
            if(!TryRange(range,length,out start,out end))
                return new(new MemoryStream(),416,"Range Not Satisfiable",baseHeaders+"Content-Length: 0\r\nContent-Range: bytes */"+length.ToString(CultureInfo.InvariantCulture)+"\r\n");
            status=206;
            baseHeaders+=FormattableString.Invariant($"Content-Range: bytes {start}-{end}/{length}\r\n");
        }
        int count=end-start+1;
        var stream=method=="HEAD"?new MemoryStream():new MemoryStream(bytes,start,count,writable:false,publiclyVisible:false);
        return new(stream,status,status==206?"Partial Content":"OK",baseHeaders+"Content-Length: "+count.ToString(CultureInfo.InvariantCulture)+"\r\n");
    }
    internal static bool TryRange(string value,int length,out int start,out int end)
    {
        start=0;end=0;
        if(length<=0||value.Length>128||!value.StartsWith("bytes=",StringComparison.OrdinalIgnoreCase))return false;
        var span=value.AsSpan(6);int dash=span.IndexOf('-');
        if(dash<0||span[(dash+1)..].IndexOf('-')>=0)return false;
        var first=span[..dash];var last=span[(dash+1)..];
        static bool Number(ReadOnlySpan<char> x,out long n){
            n=0;if(x.IsEmpty)return false;
            foreach(char c in x)if(c is <'0' or >'9')return false;
            return long.TryParse(x,NumberStyles.None,CultureInfo.InvariantCulture,out n);
        }
        if(first.IsEmpty){
            if(!Number(last,out long suffix)||suffix<=0)return false;
            start=(int)Math.Max(0,length-suffix);end=length-1;return true;
        }
        if(!Number(first,out long from)||from>=length)return false;
        long to=length-1;
        if(!last.IsEmpty&&(!Number(last,out to)||to<from))return false;
        start=(int)from;end=(int)Math.Min(to,length-1);return true;
    }
}
