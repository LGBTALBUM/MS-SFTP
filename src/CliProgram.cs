using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MsSftp;

// A separate console apphost built from the same project and transfer core.
internal static class CliProgram
{
    static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        using var cancel = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_,e) => { e.Cancel = true; cancel.Cancel(); };
        Console.CancelKeyPress += handler;
        try { return await Run(args, Console.Out, Console.Error, cancel.Token); }
        finally { Console.CancelKeyPress -= handler; }
    }

    internal sealed class Usage(string message):Exception(message) { }
    internal sealed record Options(string Command, string Local, string Remote, string Url,
        string Host, int Port, string User, string Fingerprint, string Key,
        string SecondaryHost, int SecondaryPort, string SecondaryFingerprint,
        int Workers, long Chunk, bool Resume, bool Verify, bool Adaptive, bool ServerHash,bool AutoHash,
        byte[]? Digest, bool Quiet, string ProxyKind, string ProxyHost, int ProxyPort, string ProxyUser);

    static readonly string[] Commands = ["http", "get", "put", "ls"];
    static readonly string[] CommonFlags = ["--quiet"];
    static readonly string[] TransferFlags = ["--verify", "--resume", "--fixed"];
    static readonly string[] TransferValues = ["--workers", "--chunk"];
    static readonly string[] SftpValues = ["--host", "--port", "--user", "--host-key", "--key", "--remote"];
    static readonly string[] ProxyValues = ["--proxy-kind", "--proxy-host", "--proxy-port", "--proxy-user"];
    static readonly string[] DualValues = ["--secondary-host", "--secondary-port", "--secondary-host-key"];

    internal static string Help(string? command=null)
    {
        const string common = """
          -h, --help           Show this help (also after a command).
          --quiet              Suppress periodic progress on stderr; errors remain.
          --proxy-kind KIND    direct (default), http or socks5.
          --proxy-host HOST    Required with http/socks5.
          --proxy-port PORT    Required with http/socks5 (1..65535).
          --proxy-user USER    Optional proxy user; password from MS_SFTP_PROXY_PASSWORD.
        """;
        const string transfer = """
          --workers N          Concurrent streams, 1..64 (default 8).
          --chunk MIB          Chunk size, 1..256 MiB (default 16).
          --verify             Full SHA-256 verification by remote readback.
        """;
        const string resume = "  --resume             Resume download when supported; resumed data is verified.";
        const string sftp = """
          --host HOST          Server hostname or IPv4/IPv6 address.
          --port PORT          SSH port, 1..65535 (default 22).
          --user USER          SSH username.
          --host-key SHA256:…  Required trusted OpenSSH SHA-256 fingerprint.
          --key FILE           Optional local private key; password is its passphrase.
          --remote /PATH       Absolute remote file/directory path.
        Password/passphrase: MS_SFTP_PASSWORD environment variable; if absent,
        password authentication prompts without echo on an interactive console.
        For encrypted private keys set MS_SFTP_PASSWORD (unset for unencrypted keys).
        Host keys must be obtained from a trusted source; never auto-accepted.
        """;
        string body=command switch {
            "http" => """
                Usage: MS-SFTP-cli http --url URL --output FILE [options]
                       MS-SFTP-cli http --url-env --output FILE [options]
                  --url URL          Direct HTTP(S) file URL (no HTML).
                  --url-env          Read URL from MS_SFTP_URL instead of command line.
                  --output FILE      Exact new local file path (parent must exist).
                  --sha256 HEX       Expected SHA-256, 64 hex digits. Avoids readback.
                """+"\n"+transfer+"\n"+resume,
            "get" => "Usage: MS-SFTP-cli get --host HOST --user USER --host-key SHA256:… --remote /FILE --output FILE [options]\n"
                +"  --output FILE      Exact new local file path (parent must exist).\n"+sftp+"\n"+transfer+"\n"+resume+"\n"+SftpTransferHelp(),
            "put" => "Usage: MS-SFTP-cli put --host HOST --user USER --host-key SHA256:… --remote /FILE --input FILE [options]\n"
                +"  --input FILE       Existing regular local file.\n"+sftp+"\n"+transfer+"\n"+SftpTransferHelp(),
            "network" => """
                Usage: MS-SFTP-cli network [--host HOST [--port PORT]]
                  Without --host: local network inventory only (no external requests).
                  With --host: compare automatic Windows source selection with bounded source-bound TCP probes.
                  --port PORT          Destination TCP port (default 22).
                  No SSH authentication, proxy use, payload or network configuration changes.
                  TCP success is not proof of WAN identity or SSH host key.
                """,
            "ls" => "Usage: MS-SFTP-cli ls --host HOST --user USER --host-key SHA256:… --remote /DIR [options]\n"+sftp,
            _ => """
                MS-SFTP CLI — Multi-Stream SFTP for Windows

                Usage: MS-SFTP-cli <command> [options]
                  http    Download a direct HTTP(S) file.
                  get     Download one SFTP file.
                  put     Upload one SFTP file.
                  ls      List an SFTP directory (JSON).
                  network Discover source addresses; optionally test direct TCP paths.
                  --version, -V    Print the version.
                  --help, -h       Show help.
                Run MS-SFTP-cli <command> --help for command-specific options.

                Examples:
                  MS-SFTP-cli http --url https://example.org/file.zip --output file.zip --workers 12 --resume
                  MS-SFTP-cli get --host server.example --user me --host-key SHA256:TRUSTED_FINGERPRINT --remote /data/file.zip --output file.zip --verify
                """
        };
        return body+"\n"+(command==null||command=="network"?"":common+"\n")+"\n"
            +"Transfers do not overwrite existing files or delete sources. Ctrl+C requests cancellation.\n"
            +"stdout: JSON result (ls: JSON entries); stderr: progress and diagnostics.\n"
            +"Exit codes: 0 success, 2 invalid arguments, 3 authentication/host key,\n"
            +"            4 transfer failure, 5 incomplete (inspect destination/staging), 130 cancelled.\n";
    }
    static string SftpTransferHelp()=>"""

          --fixed                      Disable adaptive worker limiting.
          --server-hash                Use SSH exec SHA-256 instead of readback; requires --verify.
          --auto-hash                  Prefer server SHA-256; allow full readback on digest failure. Requires --verify.
          --secondary-host HOST        Optional second endpoint to same storage; forces SHA-256.
          --secondary-port PORT        Secondary SSH port (default 22).
          --secondary-host-key SHA256:… Independent trusted fingerprint (required for second endpoint).
        """;

    static bool ValidFingerprint(string value)
    {
        if(!value.StartsWith("SHA256:",StringComparison.Ordinal)||value.Length!=50)return false;
        try {
            byte[] bytes=Convert.FromBase64String(value[7..]+"=");
            return bytes.Length==32&&"SHA256:"+Convert.ToBase64String(bytes).TrimEnd('=')==value;
        }catch(FormatException){return false;}
    }

    internal static Options Parse(string[] args, Func<string,string?> environment)
    {
        if(args.Length==0||!Commands.Contains(args[0]))throw new Usage("Unknown or missing command. Use --help.");
        string command=args[0];bool http=command=="http",list=command=="ls",put=command=="put";
        var flags=new HashSet<string>(CommonFlags,StringComparer.Ordinal);
        var values=new HashSet<string>(ProxyValues,StringComparer.Ordinal);
        if(!list){
            flags.UnionWith(TransferFlags);values.UnionWith(TransferValues);
            if(put)flags.Remove("--resume");
        }
        if(http){
            flags.Remove("--fixed");flags.Add("--url-env");
            values.UnionWith(["--url","--output","--sha256"]);
        }else{
            values.UnionWith(SftpValues);
            if(!list){flags.Add("--server-hash");flags.Add("--auto-hash");values.UnionWith(DualValues);values.Add(put?"--input":"--output");}
        }
        Dictionary<string,string> opts=new(StringComparer.Ordinal);
        for(int i=1;i<args.Length;i++){
            string token=args[i];
            if(!flags.Contains(token)&&!values.Contains(token))throw new Usage("Unsupported option. Use command --help.");
            if(opts.ContainsKey(token))throw new Usage("Duplicate option.");
            if(flags.Contains(token)){opts.Add(token,"");continue;}
            if(i+1==args.Length||args[i+1].StartsWith("--",StringComparison.Ordinal)||(args[i+1] is "-h" or "-V"))
                throw new Usage("Missing option value.");
            opts.Add(token,args[++i]);
        }
        bool Has(string key)=>opts.ContainsKey(key);
        string Get(string key,string fallback="")=>opts.GetValueOrDefault(key,fallback);
        string Required(string key){
            string value=Get(key);if(string.IsNullOrWhiteSpace(value)||value.Any(char.IsControl))throw new Usage("Missing or invalid "+key+".");return value;
        }
        int Number(string key,int fallback,int min,int max){
            if(!Has(key))return fallback;
            if(!int.TryParse(Get(key),NumberStyles.None,CultureInfo.InvariantCulture,out int n)||n<min||n>max)
                throw new Usage(key+" is outside the allowed range.");
            return n;
        }
        string Host(string key){
            string h=Required(key);
            if(h.StartsWith('[')&&h.EndsWith(']'))h=h[1..^1];
            if(h.Length>253||h.Contains('%')||h.Any(char.IsWhiteSpace)||Uri.CheckHostName(h)==UriHostNameType.Unknown)throw new Usage("Invalid "+key+".");
            return h;
        }
        string Pin(string key){string pin=Required(key);if(!ValidFingerprint(pin))throw new Usage("Invalid "+key+"; expected SHA256: plus an unpadded base64 fingerprint.");return pin;}
        string local=list?"":Required(put?"--input":"--output");
        string remote="",url="",host="",user="",pin="",key="",secondary="",secondaryPin="";
        int port=22,secondaryPort=22;
        byte[]? digest=null;
        bool verify=Has("--verify"),autoHash=Has("--auto-hash"),serverHash=Has("--server-hash")||autoHash;
        if(http){
            if(Has("--url")==Has("--url-env"))throw new Usage("Specify exactly one of --url and --url-env.");
            url=Has("--url-env")?environment("MS_SFTP_URL")??"":Required("--url");
            try{HttpDirectDownload.ParseUrl(url);}catch(HttpDirectDownload.Rejected){throw new Usage("Invalid HTTP(S) URL.");}
            if(Has("--sha256")){
                string hex=Required("--sha256");
                if(hex.Length!=64||!hex.All(Uri.IsHexDigit))throw new Usage("Invalid --sha256 (expected 64 hex digits).");
                digest=Convert.FromHexString(hex);
            }
        }else{
            host=Host("--host");user=Required("--user");port=Number("--port",22,1,65535);pin=Pin("--host-key");
            if(Encoding.UTF8.GetByteCount(user)>255)throw new Usage("Invalid --user.");
            if(Has("--key"))key=Required("--key");
            remote=Required("--remote");
            if(remote.Length>4096||!remote.StartsWith('/')||remote.Contains('\\')||SecurityHardening.Suspicious(remote)||
                (remote=="/"?!list:remote[1..].Split('/').Any(x=>(x is "" or "." or "..")||x.Length>1024)))
                throw new Usage("Use a safe absolute remote path; no trailing slash except root for ls.");
            if(Has("--secondary-host")){
                secondary=Host("--secondary-host");secondaryPort=Number("--secondary-port",22,1,65535);secondaryPin=Pin("--secondary-host-key");
                // The engine forces full readback when a secondary endpoint is set.
            }else if(Has("--secondary-port")||Has("--secondary-host-key"))throw new Usage("Secondary endpoint requires --secondary-host.");
            if(autoHash&&Has("--server-hash"))throw new Usage("Choose --server-hash or --auto-hash, not both.");
            if(serverHash&&!verify)throw new Usage("--server-hash / --auto-hash requires --verify.");
        }
        string proxy=Get("--proxy-kind","direct"),proxyHost="",proxyUser="";
        int proxyPort=0;
        if(proxy is "http" or "socks5"){
            proxyHost=Host("--proxy-host");Required("--proxy-port");proxyPort=Number("--proxy-port",0,1,65535);
            proxyUser=Has("--proxy-user")?Required("--proxy-user"):"";
        }else if(proxy!="direct"||Has("--proxy-host")||Has("--proxy-port")||Has("--proxy-user"))throw new Usage("Invalid proxy configuration.");
        return new(command,local,remote,url,host,port,user,pin,key,secondary,secondaryPort,secondaryPin,
            Number("--workers",8,1,64),Number("--chunk",16,1,256)*1048576L,Has("--resume"),verify,!Has("--fixed"),serverHash,autoHash,
            digest,Has("--quiet"),proxy,proxyHost,proxyPort,proxyUser);
    }

    internal static string LocalFile(string value,string dataDir)
    {
        string path;
        try{path=Path.GetFullPath(value);}catch(Exception ex) when(ex is ArgumentException or NotSupportedException){throw new Usage("Invalid local path.");}
        // Only drive-letter paths: exclude device paths, alternate streams and cache files.
        if(path.Length<4||!char.IsAsciiLetter(path[0])||path[1]!=':'||path[2]!=Path.DirectorySeparatorChar||
            path[3..].Split(Path.DirectorySeparatorChar).Any(x=>!MainForm.SafeWindowsName(x)||SecurityHardening.Suspicious(x)))
            throw new Usage("Use a normal local file path with a safe name (no device paths, UNC or alternate streams).");
        string relative=Path.GetRelativePath(Path.Combine(dataDir,"drag-cache"),path);
        if(TransferBudget.IsDragCache(path)||(!Path.IsPathRooted(relative)&&relative!=".."&&!relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal)))
            throw new Usage("The drag cache cannot be used as a CLI source or destination.");
        return path;
    }

    static string Password(Options o,TextWriter err,CancellationToken ct)
    {
        string? secret=Environment.GetEnvironmentVariable("MS_SFTP_PASSWORD");
        if(secret!=null)return secret;
        if(o.Key.Length!=0)return "";
        if(Console.IsInputRedirected)throw new Usage("Set MS_SFTP_PASSWORD for non-interactive password authentication.");
        err.Write("SSH password: ");
        var value=new StringBuilder();
        try{
            while(true){
                ct.ThrowIfCancellationRequested();
                if(!Console.KeyAvailable){ct.WaitHandle.WaitOne(50);continue;}
                var k=Console.ReadKey(true);
                if(k.Key==ConsoleKey.Enter)return value.ToString();
                if(k.Key==ConsoleKey.Backspace){if(value.Length>0)value.Length--;continue;}
                if(!char.IsControl(k.KeyChar)&&value.Length<4096)value.Append(k.KeyChar);
            }
        }finally{value.Clear();err.WriteLine();}
    }

    static void Drain(TransferState state,TextWriter err,bool quiet)
    {
        while(state.TryReadEvent(out var item)){
            if(item==null)continue;
            // Only explicit engine cleanup/phase paths are emitted, never raw transport errors.
            if(item.Kind==TransferEventKind.Cleanup||item.Phase.Phase==TransferPhase.Incomplete||
                (!quiet&&(item.Kind is TransferEventKind.PhaseChanged or TransferEventKind.Verification or TransferEventKind.Resume or TransferEventKind.Adaptive)))
                err.WriteLine(SecurityHardening.Visible(item.Message));
        }
    }

    internal static SourceAddressPool.Target? ParseNetwork(string[] args)
    {
        string? host=null;int? port=null;
        for(int i=1;i<args.Length;i++){
            string flag=args[i];
            if(i+1>=args.Length)throw new Usage("Missing network option value.");
            string value=args[++i];
            if(flag=="--host"&&host==null){
                if(value.StartsWith('[')&&value.EndsWith(']'))value=value[1..^1];
                if(value.Length==0||value.Length>253||value.Contains('%')||value.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c))||Uri.CheckHostName(value)==UriHostNameType.Unknown)
                    throw new Usage("Invalid --host.");
                host=value;
            }else if(flag=="--port"&&port==null&&int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int n)&&n is >=1 and <=65535)port=n;
            else throw new Usage("Invalid or duplicate network option. Use network --help.");
        }
        if(host==null&&port!=null)throw new Usage("--port requires --host.");
        return host==null?null:new("P1",host,port??22);
    }
    static async Task<int> RunNetwork(string[] args,TextWriter output,TextWriter err,CancellationToken ct)
    {
        int code;
        try{
            var target=ParseNetwork(args);ct.ThrowIfCancellationRequested();
            var inventory=await Task.Run(SourceAddressPool.Discover,ct);
            ct.ThrowIfCancellationRequested();
            var report=target==null?null:await SourceAddressPool.ProbeAsync(inventory,[target],ct);
            code=report!=null&&!report.Results.Concat(report.DefaultRoutes).Any(r=>r.Status=="Connected")?4:0;
            output.WriteLine(JsonSerializer.Serialize(new {ok=code==0,command="network",inventory,report,capturedAt=DateTimeOffset.UtcNow},new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            return code;
        }catch(Usage ex){err.WriteLine(ex.Message);code=2;}
        catch(OperationCanceledException){err.WriteLine("Cancelled.");code=130;}
        catch(Exception){err.WriteLine("Network diagnostics failed.");code=4;}
        output.WriteLine(JsonSerializer.Serialize(new {ok=false,command="network",exitCode=code}));
        return code;
    }

    internal static async Task<int> Run(string[] args,TextWriter output,TextWriter err,CancellationToken cancel,string? dataDirOverride=null)
    {
        if(args.Length==0||args is ["--help" or "-h"]){output.WriteLine(Help());return 0;}
        if(args is ["--version" or "-V"]){output.WriteLine(typeof(CliProgram).Assembly.GetName().Version);return 0;}
        if(args.Length==2&&(Commands.Contains(args[0])||args[0]=="network")&&(args[1] is "--help" or "-h")){output.WriteLine(Help(args[0]));return 0;}
        if(args[0]=="network")return await RunNetwork(args,output,err,cancel);
        Options? o=null;TransferState? state=null;
        int code;
        try{
            o=Parse(args,Environment.GetEnvironmentVariable);
            string dataDir=dataDirOverride??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MS-SFTP");
            TransferBudget.Load(dataDir);
            string local=o.Command=="ls"?"":LocalFile(o.Local,dataDir);
            if(o.Command=="put")FolderTransfer.CheckLocal(local,false);
            else if(o.Command!="ls"){
                FolderTransfer.CheckLocal(Path.GetDirectoryName(local)!,true);
                if(FolderTransfer.LocalExists(local))throw new Usage("Destination already exists; no overwrite.");
            }
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            deadline.CancelAfter(TransferBudget.JobDeadline);
            var ct=deadline.Token;ct.ThrowIfCancellationRequested();
            string proxyPassword=o.ProxyUser.Length==0?"":Environment.GetEnvironmentVariable("MS_SFTP_PROXY_PASSWORD")??"";
            var proxy=ProxySettings.Create(o.Command=="http"?"https":"sftp",o.ProxyKind,o.ProxyHost,o.ProxyPort,o.ProxyUser,proxyPassword);
            ServerSettings? settings=null;
            if(o.Command!="http"){
                string key=o.Key.Length==0?"":LocalFile(o.Key,dataDir);
                settings=new(o.Host,o.Port,o.User,Password(o,err,ct),o.Fingerprint,proxy,o.SecondaryHost,o.SecondaryPort,key,o.SecondaryFingerprint);
            }
            if(o.Command=="ls"){
                var entries=await Task.Run(()=>{
                    ct.ThrowIfCancellationRequested();
                    using var client=settings!.Connect();
                    FolderTransfer.CheckRemote(client,o.Remote,true,ct);
                    return FolderTransfer.RemoteEntries(client,o.Remote,ct).Select(e=>new {name=e.Name,type=e.IsSymbolicLink?"symlink":e.IsDirectory?"directory":e.IsRegularFile?"file":"other",bytes=e.IsRegularFile?e.Length:0L,modifiedUtc=e.LastWriteTimeUtc}).ToArray();
                });
                output.WriteLine(JsonSerializer.Serialize(new {ok=true,command=o.Command,entries}));return 0;
            }
            state=new TransferState(o.Workers,o.Command=="put");
            var st=state;
            Task job=Task.Run(async ()=>{
                if(o.Command=="http"){
                    using var session=HttpDirectDownload.Open(o.Url,proxy,ct);
                    session.Run(local,o.Chunk,o.Resume,o.Verify,o.Digest,st,ct);
                }else{
                    await TransferEngine.RunAsync(settings!,local,o.Remote,o.Command=="put",o.Chunk,o.Verify,st,ct,
                        adaptive:o.Adaptive,serverHash:o.ServerHash,verifyWorkers:o.Workers,resumeDownload:o.Resume,autoHash:o.AutoHash);
                }
            });
            while(await Task.WhenAny(job,Task.Delay(1000))!=job){
                Drain(st,err,o.Quiet);
                if(!o.Quiet){var s=st.Snapshot();err.WriteLine($"{s.Phase.Phase}: {s.Completed} / {s.Total} bytes; verification {s.VerificationBytes} bytes");}
            }
            await job;
            code=0;
        }catch(Usage ex){err.WriteLine(ex.Message);code=2;}
        catch(HttpDirectDownload.Rejected ex){err.WriteLine(SecurityHardening.Visible(ex.Message));code=4;}
        catch(ServerDigestUnavailable ex){err.WriteLine(ex.Message);code=4;}
        catch(HostKeyException ex){
            err.WriteLine("SSH host key not trusted. Observed fingerprint: "+(ValidFingerprint(ex.Observed)?ex.Observed:"(invalid)"));code=3;
        }
        catch(Exception ex){
            var failure=TransferFailure.Classify(ex);
            code=failure switch{TransferFailureKind.Authentication=>3,TransferFailureKind.Cancelled when cancel.IsCancellationRequested=>130,_=>4};
            err.WriteLine(code==130?"Cancelled.":$"Operation failed ({failure}). Check connection, authentication, resource limits and destination.");
        }
        finally{if(state!=null)Drain(state,err,o?.Quiet??false);}
        if(state?.Phase.Phase==TransferPhase.Incomplete){
            err.WriteLine("Incomplete: inspect destination and staging file before retrying.");code=5;
        }
        var snapshot=state?.Snapshot();
        output.WriteLine(JsonSerializer.Serialize(new {ok=code==0,command=o?.Command,exitCode=code,phase=snapshot?.Phase.Phase.ToString(),bytes=snapshot?.Completed??0,total=snapshot?.Total??0,verificationBytes=snapshot?.VerificationBytes??0}));
        return code;
    }
}
