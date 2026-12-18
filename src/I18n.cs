using System.Globalization;
using System.Text.Json;

namespace MsSftp;

// One catalogue for the C# host and all WebView2 windows. Locale is process-wide,
// not thread culture: COM callbacks and worker threads use the same language.
internal static class I18n
{
    static readonly Dictionary<string,Dictionary<string,string>> Catalog =
        JsonSerializer.Deserialize<Dictionary<string,Dictionary<string,string>>>(
            ReadCatalog())!;
    static string ReadCatalog(){using var stream=EmbeddedWeb.Open("i18n.json");using var reader=new StreamReader(stream);return reader.ReadToEnd();}
    static volatile string locale="zh-TW";
    public static void Load(string dir)
    {
        try { var value=File.ReadAllText(Path.Combine(dir,"language.txt")).Trim(); if(Catalog.ContainsKey(value))locale=value; }
        catch(IOException) {} catch(UnauthorizedAccessException) {}
    }
    public static void Set(string dir,string value)
    {
        if(!Catalog.ContainsKey(value))throw new ArgumentException("Unsupported locale.");
        Directory.CreateDirectory(dir);
        string file=Path.Combine(dir,"language.txt"), tmp=file+".tmp";
        File.WriteAllText(tmp,value);File.Move(tmp,file,true);locale=value;
    }
    public static object Payload(){var l=locale;return new {locale=l,strings=Catalog[l]};}
    public static string T(string key)=>Catalog[locale].GetValueOrDefault(key,key);
    public static string F(string key,params object[] values)=>string.Format(CultureInfo.InvariantCulture,T(key),values);
    // Status identifiers remain unchanged inside the transfer state machine.
    public static string Status(string value)
    {
        const string incomplete="Incomplete; temporary file may remain: ";
        if(value.StartsWith(incomplete,StringComparison.Ordinal))return T(incomplete)+value[incomplete.Length..];
        if(value.StartsWith("Chunk ",StringComparison.Ordinal))return F("Chunk {0}",value[6..]);
        if(value.StartsWith("Retry ",StringComparison.Ordinal))return F("Retry {0}",value[6..]);
        if(value.EndsWith(" stream",StringComparison.Ordinal))return F("{0} stream",value[..^7]);
        return T(value);
    }
}
