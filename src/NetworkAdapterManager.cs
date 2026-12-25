using System.Diagnostics;
using System.Security;
using System.Text;
using System.Text.Json;

namespace MsSftp;

// Creates one temporary Hyper-V ManagementOS vNIC on a pre-existing External
// vSwitch. The elevated broker owns it and removes only the exact name/switch/MAC
// tuple it created. It stays alive while the GUI is hidden in the tray.
internal sealed class NetworkAdapterManager(string dataDir)
{
    internal sealed record Lease(string Id,string AdapterName,string SwitchName,string MacAddress,
        int OwnerPid,long OwnerStartUtcTicks,DateTimeOffset CreatedAt);
    sealed record Request(string Operation,string SwitchName="",Lease? Lease=null,
        int OwnerPid=0,long OwnerStartUtcTicks=0);
    sealed record Response(bool Ok,string Message,Lease? Lease=null,bool SwitchUnavailable=false,bool NoExternal=false);
    internal sealed class SwitchUnavailableException(string message,bool noExternal):InvalidOperationException(message)
    {
        internal bool NoExternal { get; }=noExternal;
    }
    internal sealed record SwitchCheck(string Message,bool NoExternal);
    readonly JsonSerializerOptions json=new(JsonSerializerDefaults.Web);
    readonly string directory=Path.Combine(dataDir,"network-adapters");
    Process? broker;
    internal Lease? ActiveLease { get; private set; }

    internal Lease[] Leases()
    {
        try{
            if(!Directory.Exists(directory))return [];
            return Directory.EnumerateFiles(directory,"lease-*.json").Take(16)
                .Select(ReadLease).Where(x=>x!=null).Cast<Lease>().ToArray();
        }catch(IOException){return [];}catch(UnauthorizedAccessException){return [];}catch(SecurityException){return [];}
    }
    internal Lease[] StaleLeases()=>Leases().Where(x=>!OwnerAlive(x)).ToArray();
    internal Lease[] ForeignActiveLeases()=>Leases().Where(x=>OwnerAlive(x)&&x.OwnerPid!=Environment.ProcessId).ToArray();

    internal async Task<Lease> CreateAsync(string switchName,CancellationToken ct)
    {
        ValidateSwitchName(switchName);
        if(ActiveLease!=null)throw new InvalidOperationException("A temporary MS-SFTP network adapter is already active.");
        if(ForeignActiveLeases().Length>0)throw new InvalidOperationException("Another MS-SFTP process currently owns a temporary network adapter.");
        if(StaleLeases().Length>0)throw new InvalidOperationException("A previous temporary network adapter needs cleanup first.");
        Directory.CreateDirectory(directory);
        string token=Guid.NewGuid().ToString("N");
        string adapter="MS-SFTP-"+token;
        using var owner=Process.GetCurrentProcess();
        long start=owner.StartTime.ToUniversalTime().Ticks;
        var request=new Request("create",switchName,null,Environment.ProcessId,start);
        WriteRequest(token,request);
        Process child=LaunchElevated(token);
        try{
            Response response=await WaitResponse(token,child,ct).ConfigureAwait(false);
            if(response.SwitchUnavailable)throw new SwitchUnavailableException(response.Message,response.NoExternal);
            if(!response.Ok||response.Lease==null)throw new InvalidOperationException(response.Message);
            if(response.Lease.AdapterName!=adapter)throw new InvalidOperationException("Elevated helper returned an unexpected adapter identity.");
            ActiveLease=response.Lease;broker=child;
            return ActiveLease;
        }catch{
            // If the caller timed out or was cancelled while UAC/helper startup
            // was pending, the broker must not leave a vNIC without a GUI lease.
            try{
                if(!child.HasExited){
                    try{WriteNew(StopPath(token),"cancel");}catch(IOException){}catch(UnauthorizedAccessException){}
                }else TryDelete(StopPath(token));
            }finally{child.Dispose();}
            throw;
        }
    }

    internal async Task StopAsync(CancellationToken ct)
    {
        var lease=ActiveLease??throw new InvalidOperationException("No temporary adapter is owned by this process.");
        Directory.CreateDirectory(directory);
        string stopPath=StopPath(lease.Id), closedPath=ClosedPath(lease.Id);
        TryDelete(stopPath);TryDelete(closedPath);
        WriteNew(stopPath,lease.Id);
        var until=DateTimeOffset.UtcNow+TimeSpan.FromSeconds(20);
        while(DateTimeOffset.UtcNow<until){
            ct.ThrowIfCancellationRequested();
            if(File.Exists(closedPath)){
                var response=ReadResponse(closedPath);
                TryDelete(closedPath);
                if(!response.Ok)throw new InvalidOperationException(response.Message);
                ActiveLease=null;
                if(broker is {HasExited:true}){broker.Dispose();broker=null;}
                return;
            }
            if(broker is {HasExited:true}){
                if(!File.Exists(LeasePath(lease.Id))){
                    ActiveLease=null;broker.Dispose();broker=null;return;
                }
                break;
            }
            await Task.Delay(150,ct).ConfigureAwait(false);
        }
        throw new TimeoutException("The elevated helper did not confirm adapter cleanup. The exact adapter lease was retained for recovery.");
    }

    internal async Task CleanupOneStaleAsync(CancellationToken ct)
    {
        var lease=StaleLeases().FirstOrDefault()??throw new InvalidOperationException("No stale MS-SFTP adapter lease was found.");
        string token=Guid.NewGuid().ToString("N");
        WriteRequest(token,new Request("delete",Lease:lease));
        using Process child=LaunchElevated(token);
        Response response=await WaitResponse(token,child,ct).ConfigureAwait(false);
        if(!response.Ok)throw new InvalidOperationException(response.Message);
    }

    internal static bool OwnerAlive(Lease lease)
        =>OwnerAlive(lease.OwnerPid,lease.OwnerStartUtcTicks);
    static bool OwnerAlive(int pid,long startUtcTicks)
    {
        try{
            using var p=Process.GetProcessById(pid);
            return p.StartTime.ToUniversalTime().Ticks==startUtcTicks;
        }catch(ArgumentException){return false;}catch(InvalidOperationException){return false;}
        catch(System.ComponentModel.Win32Exception){return false;}
    }
    static void ValidateSwitchName(string name)
    {
        if(string.IsNullOrWhiteSpace(name)||name.Length>128||name.Any(char.IsControl))
            throw new ArgumentException("Enter an existing Hyper-V External switch name (1–128 characters).");
    }
    string LeasePath(string id)=>Path.Combine(directory,"lease-"+id+".json");
    string RequestPath(string id)=>Path.Combine(directory,"request-"+id+".json");
    string ResultPath(string id)=>Path.Combine(directory,"result-"+id+".json");
    string StopPath(string id)=>Path.Combine(directory,"stop-"+id+".signal");
    string ClosedPath(string id)=>Path.Combine(directory,"closed-"+id+".json");
    void WriteRequest(string id,Request request)
    {
        Directory.CreateDirectory(directory);
        WriteNew(RequestPath(id),JsonSerializer.Serialize(request,json));
    }
    static void WriteNew(string path,string value)
    {
        using var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        using var w=new StreamWriter(f,new UTF8Encoding(false));w.Write(value);w.Flush();f.Flush(true);
    }
    Lease? ReadLease(string path)
    {
        try{
            string raw=File.ReadAllText(path);
            if(raw.Length>4096)return null;
            var lease=JsonSerializer.Deserialize<Lease>(raw,json);
            return lease!=null&&Guid.TryParseExact(lease.Id,"N",out _)&&
                lease.AdapterName=="MS-SFTP-"+lease.Id&&!string.IsNullOrWhiteSpace(lease.SwitchName)&&lease.SwitchName.Length<=128&&
                lease.MacAddress is {Length:12}&&lease.OwnerPid>0?lease:null;
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or SecurityException){return null;}
    }
    Response ReadResponse(string path)
    {
        string raw=File.ReadAllText(path);
        if(raw.Length>8192)throw new IOException("Invalid network adapter helper response.");
        return JsonSerializer.Deserialize<Response>(raw,json)??throw new IOException("Invalid network adapter helper response.");
    }
    static void TryDelete(string path){try{File.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}}

    static Process LaunchElevated(string id)
    {
        string exe=Environment.ProcessPath??throw new InvalidOperationException("Cannot locate MS-SFTP executable.");
        var start=new ProcessStartInfo(exe,"--internal-network-adapter "+id){UseShellExecute=true,Verb="runas",WindowStyle=ProcessWindowStyle.Hidden};
        try{return Process.Start(start)??throw new InvalidOperationException("Could not start the elevated network adapter helper.");}
        catch(System.ComponentModel.Win32Exception ex) when(ex.NativeErrorCode==1223)
        {throw new OperationCanceledException("Windows elevation was cancelled; no network adapter was changed.",ex);}
    }
    async Task<Response> WaitResponse(string id,Process child,CancellationToken ct)
    {
        string path=ResultPath(id);var until=DateTimeOffset.UtcNow+TimeSpan.FromSeconds(35);
        while(DateTimeOffset.UtcNow<until){
            ct.ThrowIfCancellationRequested();
            if(File.Exists(path)){
                var response=ReadResponse(path);TryDelete(path);TryDelete(RequestPath(id));
                return response;
            }
            if(child.HasExited)throw new InvalidOperationException("The elevated helper exited before reporting a result. Check Hyper-V availability.");
            await Task.Delay(150,ct).ConfigureAwait(false);
        }
        throw new TimeoutException("Timed out waiting for the elevated network adapter helper.");
    }

    static string Quote(string value)=>"'"+value.Replace("'","''")+"'";
    static string PowerShellPath()
    {
        if(Environment.Is64BitOperatingSystem&&!Environment.Is64BitProcess){
            string windir=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string native=Path.Combine(windir,"Sysnative","WindowsPowerShell","v1.0","powershell.exe");
            if(File.Exists(native))return native;
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"WindowsPowerShell","v1.0","powershell.exe");
    }
    // A non-elevated check is opportunistic: Hyper-V may require an elevated
    // token even for enumeration. The broker always repeats the check.
    internal static SwitchCheck? CheckExternalSwitch(string name)
    {
        ValidateSwitchName(name);
        try{
            string script="$ErrorActionPreference='Stop'; Import-Module Hyper-V -ErrorAction Stop; "+SwitchCheckScript(name)+
                "[pscustomobject]@{found=($s.Count -eq 1);noExternal=($external.Count -eq 0);message=$switchMessage}|ConvertTo-Json -Compress";
            using var doc=JsonDocument.Parse(RunPowerShell(script,5000));
            return doc.RootElement.GetProperty("found").GetBoolean()?null:new SwitchCheck(SafeError(doc.RootElement.GetProperty("message").GetString()??""),doc.RootElement.GetProperty("noExternal").GetBoolean());
        }catch(InvalidOperationException){return null;}catch(TimeoutException){return null;}
        catch(System.ComponentModel.Win32Exception){return null;}catch(JsonException){return null;}
    }
    static string SwitchCheckScript(string name)=>
        "$external=@(Get-VMSwitch -SwitchType External -ErrorAction Stop); "+
        "$s=@($external | Where-Object { $_.Name -ceq "+Quote(name)+" }); "+
        "$switchMessage=''; if($external.Count -eq 0){ $switchMessage='No External Hyper-V switch exists on this computer. Temporary adapter creation is unavailable; normal transfers still work.' } "+
        "elseif($s.Count -ne 1){ $switchMessage='The selected External Hyper-V switch was not found. Available: '+(($external | Select-Object -First 8 -ExpandProperty Name) -join ', ') }; ";
    static string RunPowerShell(string script,int timeoutMs=30000)
    {
        // EncodedCommand can emit CLIXML on stderr. Return a bounded, explicit
        // UTF-8 error record instead of displaying serialized PowerShell objects.
        string wrapped="$ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[System.Text.UTF8Encoding]::new($false); "+
            "try { "+script+" } catch { $msg=$_.Exception.Message; Write-Output ('MS-SFTP-ERROR:'+ [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($msg))); exit 1 }";
        string encoded=Convert.ToBase64String(Encoding.Unicode.GetBytes(wrapped));
        var psi=new ProcessStartInfo(PowerShellPath(),"-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand "+encoded){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8
        };
        using var p=Process.Start(psi)??throw new InvalidOperationException("Could not start Windows PowerShell.");
        Task<string> stdout=p.StandardOutput.ReadToEndAsync();
        Task<string> stderr=p.StandardError.ReadToEndAsync();
        if(!p.WaitForExit(timeoutMs)){try{p.Kill(true);}catch{}throw new TimeoutException($"Hyper-V did not complete the operation within {timeoutMs/1000} seconds.");}
        Task.WaitAll(stdout,stderr);
        if(p.ExitCode!=0){
            const string prefix="MS-SFTP-ERROR:";
            string? record=stdout.Result.Split('\n').Select(line=>line.Trim()).LastOrDefault(line=>line.StartsWith(prefix,StringComparison.Ordinal));
            string detail="";
            if(record!=null&&record.Length<=16384){try{detail=Encoding.UTF8.GetString(Convert.FromBase64String(record[prefix.Length..]));}catch(FormatException){}}
            if(detail.Length==0&&!stderr.Result.Contains("CLIXML",StringComparison.OrdinalIgnoreCase))detail=stderr.Result;
            throw new InvalidOperationException("Hyper-V operation failed: "+SafeError(detail));
        }
        return stdout.Result.Trim();
    }
    static string SafeError(string value)
    {
        string text=new(value.Where(c=>!char.IsControl(c)||c==' ').Take(700).ToArray());
        return text.Length==0?"check that Hyper-V is installed and the selected External switch exists.":text;
    }
    static void WriteResponse(string path,Response response)
    {
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{WriteNew(tmp,JsonSerializer.Serialize(response,new JsonSerializerOptions(JsonSerializerDefaults.Web)));File.Move(tmp,path,true);}
        finally{TryDelete(tmp);}
    }
    internal static int RunBroker(string token)
    {
        if(!Guid.TryParseExact(token,"N",out _))return 2;
        string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MS-SFTP","network-adapters");
        string reqPath=Path.Combine(root,"request-"+token+".json"),resultPath=Path.Combine(root,"result-"+token+".json");
        try{
            string raw=File.ReadAllText(reqPath);if(raw.Length>8192)throw new IOException("Invalid helper request.");
            var req=JsonSerializer.Deserialize<Request>(raw,new JsonSerializerOptions(JsonSerializerDefaults.Web))??throw new IOException("Invalid helper request.");
            TryDeleteStatic(reqPath);
            if(req.Operation=="create")return CreateAndWatch(token,req,root,resultPath);
            if(req.Operation=="delete"&&req.Lease!=null){
                if(OwnerAlive(req.Lease))throw new IOException("The adapter owner is still running; no cleanup was performed.");
                var message=RemoveExact(req.Lease);
                TryDeleteStatic(Path.Combine(root,"lease-"+req.Lease.Id+".json"));
                WriteResponse(resultPath,new(true,message));
                return 0;
            }
            throw new IOException("Unsupported helper operation.");
        }catch(Exception ex){
            WriteResponse(resultPath,new(false,SafeError(ex.Message)));
            return 1;
        }
    }
    static int CreateAndWatch(string token,Request req,string root,string resultPath)
    {
        if(req.OwnerPid<=0||req.OwnerStartUtcTicks<=0)throw new IOException("Invalid owner process identity.");
        ValidateSwitchName(req.SwitchName);
        if(!OwnerAlive(req.OwnerPid,req.OwnerStartUtcTicks))throw new IOException("The requesting MS-SFTP process has already exited; no adapter was created.");
        string id=token,name="MS-SFTP-"+id;
        string script="$ErrorActionPreference='Stop'; try { Import-Module Hyper-V -ErrorAction Stop; "+
            SwitchCheckScript(req.SwitchName)+
            "} catch { [pscustomobject]@{unavailable=('Cannot query External Hyper-V switches: '+$_.Exception.Message)}|ConvertTo-Json -Compress; return }; "+
            "if($s.Count -ne 1){ [pscustomobject]@{unavailable=$switchMessage;noExternal=($external.Count -eq 0)}|ConvertTo-Json -Compress; return }; "+
            "$old=@(Get-VMNetworkAdapter -ManagementOS | Where-Object { $_.Name -ceq "+Quote(name)+" }); "+
            "if($old.Count -ne 0){ throw 'An adapter with the generated MS-SFTP name already exists.' }; "+
            "try { "+
            "Add-VMNetworkAdapter -ManagementOS -Name "+Quote(name)+" -SwitchName $s[0].Name -StaticMacAddress "+Quote("02"+token[..10].ToUpperInvariant())+" -ErrorAction Stop; "+
            "$a=@(Get-VMNetworkAdapter -ManagementOS | Where-Object { $_.Name -ceq "+Quote(name)+" -and $_.SwitchName -ceq $s[0].Name }); "+
            "if($a.Count -ne 1){ throw 'Could not verify the newly created adapter.' }; "+
            "$mac=$a[0].MacAddress -replace '[:-]',''; if($mac -ine "+Quote("02"+token[..10].ToUpperInvariant())+"){ throw 'The new adapter MAC did not match its lease.' }; "+
            "$n=@(); for($i=0;$i -lt 20 -and $n.Count -ne 1;$i++){ $n=@(Get-NetAdapter | Where-Object { ($_.MacAddress -replace '-','') -ceq $mac }); if($n.Count -ne 1){ Start-Sleep -Milliseconds 250 } }; "+
            "if($n.Count -ne 1){ throw 'Could not identify the new network interface.' }; "+
            // Supplying InterfaceMetric disables AutomaticMetric for that family.
            "foreach($family in @('IPv4','IPv6')) { Set-NetIPInterface -InterfaceIndex $n[0].ifIndex -AddressFamily $family -InterfaceMetric 4096 -ErrorAction Stop }; "+
            "Set-DnsClient -InterfaceIndex $n[0].ifIndex -RegisterThisConnectionsAddress $false -ErrorAction Stop; "+
            "[pscustomobject]@{name=$a[0].Name;switch=$a[0].SwitchName;mac=$a[0].MacAddress}|ConvertTo-Json -Compress "+
            "} catch { "+
            "$rollback=@(Get-VMNetworkAdapter -ManagementOS | Where-Object { $_.Name -ceq "+Quote(name)+" -and $_.SwitchName -ceq "+Quote(req.SwitchName)+" }); "+
            "if($rollback.Count -eq 1){ $rollback[0] | Remove-VMNetworkAdapter -Confirm:$false -ErrorAction SilentlyContinue }; throw "+
            "}";
        string leasePath=Path.Combine(root,"lease-"+id+".json");
        string expectedMac="02"+token[..10].ToUpperInvariant();
        var lease=new Lease(id,name,req.SwitchName,expectedMac,req.OwnerPid,req.OwnerStartUtcTicks,DateTimeOffset.UtcNow);
        try{
            // Persist the identity before the adapter is created. If the helper
            // crashes at any later point, stale cleanup can still find it.
            WriteNew(leasePath,JsonSerializer.Serialize(lease,new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            string output=RunPowerShell(script);
            using var doc=JsonDocument.Parse(output);var e=doc.RootElement;
            if(e.TryGetProperty("unavailable",out var unavailable)){
                TryDeleteStatic(leasePath);
                bool known=e.TryGetProperty("noExternal",out var noExternal);
                WriteResponse(resultPath,new(false,SafeError(unavailable.GetString()??""),SwitchUnavailable:known,NoExternal:known&&noExternal.GetBoolean()));
                return 1;
            }
            string adapter=e.GetProperty("name").GetString()??"",sw=e.GetProperty("switch").GetString()??"",mac=(e.GetProperty("mac").GetString()??"").Replace(":","");
            if(adapter!=name||sw!=req.SwitchName||mac.Length!=12||!mac.All(Uri.IsHexDigit)||!string.Equals(mac,expectedMac,StringComparison.OrdinalIgnoreCase))throw new IOException("The created adapter identity did not match the request.");
            if(!OwnerAlive(lease))throw new IOException("The requesting MS-SFTP process exited during adapter creation.");
            string stopPath=Path.Combine(root,"stop-"+id+".signal");
            if(File.Exists(stopPath)){
                TryDeleteStatic(stopPath);
                string cancelled=RemoveExact(lease);
                TryDeleteStatic(leasePath);
                WriteResponse(resultPath,new(false,"Adapter creation was cancelled; "+cancelled));
                return 1;
            }
            WriteResponse(resultPath,new(true,"Temporary Hyper-V adapter created; waiting for IPv6 Router Advertisement or DHCPv6.",lease));
            while(OwnerAlive(lease)&&!File.Exists(stopPath))Thread.Sleep(400);
            bool explicitStop=File.Exists(Path.Combine(root,"stop-"+id+".signal"));
            TryDeleteStatic(Path.Combine(root,"stop-"+id+".signal"));
            string cleanup=RemoveExact(lease);
            TryDeleteStatic(leasePath);
            string closedPath=Path.Combine(root,"closed-"+id+".json");
            if(explicitStop)WriteResponse(closedPath,new(true,cleanup));
            else TryDeleteStatic(closedPath);
            return 0;
        }catch{
            try{RemoveExact(lease);TryDeleteStatic(leasePath);}catch{}
            throw;
        }
    }
    static string RemoveExact(Lease lease)
    {
        if(lease==null||!Guid.TryParseExact(lease.Id,"N",out _)||lease.AdapterName!="MS-SFTP-"+lease.Id||
            string.IsNullOrWhiteSpace(lease.SwitchName)||lease.SwitchName.Length>128||lease.MacAddress is not {Length:12}||!lease.MacAddress.All(Uri.IsHexDigit))
            throw new IOException("Invalid adapter lease identity; it was left untouched.");
        string script="$ErrorActionPreference='Stop'; Import-Module Hyper-V -ErrorAction Stop; "+
            "$a=@(Get-VMNetworkAdapter -ManagementOS | Where-Object { $_.Name -ceq "+Quote(lease.AdapterName)+" -and $_.SwitchName -ceq "+Quote(lease.SwitchName)+" -and ($_.MacAddress -replace ':','') -ceq "+Quote(lease.MacAddress)+" }); "+
            "if($a.Count -eq 0){ [pscustomobject]@{status='absent'}|ConvertTo-Json -Compress } "+
            "elseif($a.Count -eq 1){ $a[0] | Remove-VMNetworkAdapter -Confirm:$false -ErrorAction Stop; [pscustomobject]@{status='removed'}|ConvertTo-Json -Compress } "+
            "else{ throw 'More than one matching adapter was found; nothing was removed.' }";
        string output=RunPowerShell(script);
        using var doc=JsonDocument.Parse(output);
        return doc.RootElement.GetProperty("status").GetString()=="removed"?"Temporary adapter removed.":"Temporary adapter was already absent.";
    }
    static void TryDeleteStatic(string path){try{File.Delete(path);}catch{}}
}
