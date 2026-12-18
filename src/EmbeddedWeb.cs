using Microsoft.Web.WebView2.Core;
namespace MsSftp;

internal static class EmbeddedWeb
{
    const string Prefix="MsSftp.Web.";
    internal static Stream Open(string name)=>typeof(EmbeddedWeb).Assembly.GetManifestResourceStream(Prefix+name)
        ??throw new IOException("Missing embedded web asset: "+name);
    // Only compiled-in assets are served; no mapping to mutable external files or disk paths.
    static readonly Dictionary<string,string> Types=new(StringComparer.Ordinal){
        ["index.html"]="text/html; charset=utf-8",["app.js"]="text/javascript; charset=utf-8",["app.css"]="text/css; charset=utf-8",
        ["favicon.svg"]="image/svg+xml",["icon.png"]="image/png"
    };
    internal static void Install(CoreWebView2 core,string page)
    {
        core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested+=(_,e)=>{
            string? name=null;
            if(e.Request.Method=="GET"&&Uri.TryCreate(e.Request.Uri,UriKind.Absolute,out var u)&&u.Scheme=="https"&&u.Host=="ms-sftp.local"&&u.IsDefaultPort&&u.UserInfo.Length==0){
                string candidate=u.AbsolutePath.TrimStart('/');
                if(Types.ContainsKey(candidate)&&(candidate=="index.html"?e.Request.Uri==page:u.Query.Length==0&&u.Fragment.Length==0))name=candidate;
            }
            if(name==null){e.Response=core.Environment.CreateWebResourceResponse(new MemoryStream(),403,"Forbidden","Cache-Control: no-store");return;}
            // The response owns the stream for the duration of the request; do not dispose it early.
            e.Response=core.Environment.CreateWebResourceResponse(Open(name),200,"OK","Content-Type: "+Types[name]+"\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff");
        };
    }
}
