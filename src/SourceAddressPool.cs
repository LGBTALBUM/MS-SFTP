using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Diagnostics;

namespace MsSftp;

// Read-only inventory. A candidate is not proof of reachability, WAN identity,
// delegated prefix ownership, or eligibility for Windows automatic source selection.
internal static class SourceAddressPool
{
    internal const int MaxAddresses=256, MaxProbes=24;
    internal sealed record Address(string InterfaceName,int InterfaceIndex,string IP,int Family,int PrefixLength,
        string PrefixGroup,string Kind,string State,string Origin,string SuffixOrigin,bool InterfaceUp,bool Candidate,string[] Gateways);
    internal sealed record Snapshot(Address[] Addresses,bool Truncated,int UnreadableInterfaces);
    internal sealed record Target(string Name,string Host,int Port);
    internal sealed record Destination(Target Target,IPAddress IP);
    internal sealed record Probe(Address Source,Destination Destination);
    internal sealed record ProbeResult(string Source,string Target,string Destination,int Port,string Status,double? Milliseconds,string? LocalAddress=null);
    internal sealed record Report(ProbeResult[] Results,string[] Unresolved,bool Truncated,ProbeResult[] DefaultRoutes);

    internal static string Kind(IPAddress ip)
    {
        if(IPAddress.IsLoopback(ip)||ip.Equals(IPAddress.Any)||ip.Equals(IPAddress.IPv6Any)||ip.IsIPv4MappedToIPv6)return "excluded";
        var b=ip.GetAddressBytes();
        if(ip.AddressFamily==AddressFamily.InterNetwork){
            if(b[0]==0||b[0]>=224||b[0]==169&&b[1]==254)return "excluded";
            return "ipv4";
        }
        if(ip.AddressFamily!=AddressFamily.InterNetworkV6||ip.IsIPv6LinkLocal||ip.IsIPv6Multicast||ip.IsIPv6SiteLocal||ip.ScopeId!=0)return "excluded";
        if((b[0]&0xe0)==0x20)return "ipv6-global";
        if((b[0]&0xfe)==0xfc)return "ipv6-ula";
        return "excluded";
    }
    internal static bool Candidate(IPAddress ip,DuplicateAddressDetectionState state,bool up)=>
        up&&state==DuplicateAddressDetectionState.Preferred&&Kind(ip)!="excluded";
    // /64 is a grouping heuristic for IPv6, even when Windows reports /128.
    // It is not an ISP delegation or WAN identifier.
    internal static string PrefixGroup(IPAddress ip,int prefix)
    {
        byte[] b=ip.GetAddressBytes();
        int bits=ip.AddressFamily==AddressFamily.InterNetworkV6?64:Math.Clamp(prefix,0,b.Length*8);
        for(int i=0;i<b.Length;i++){
            int keep=Math.Clamp(bits-i*8,0,8);
            b[i]=(byte)(b[i]&(0xff<<(8-keep)));
        }
        return new IPAddress(b)+"/"+bits;
    }
    internal static Snapshot Discover()
    {
        var rows=new List<Address>();
        int unreadable=0;bool truncated=false;
        foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()){
            if(nic.NetworkInterfaceType==NetworkInterfaceType.Loopback)continue;
            try{
                var props=nic.GetIPProperties();
                bool up=nic.OperationalStatus==OperationalStatus.Up;
                int v4=nic.Supports(NetworkInterfaceComponent.IPv4)?props.GetIPv4Properties()?.Index??0:0;
                int v6=nic.Supports(NetworkInterfaceComponent.IPv6)?props.GetIPv6Properties()?.Index??0:0;
                var gateways=props.GatewayAddresses.Select(g=>g.Address).Where(g=>!g.Equals(IPAddress.Any)&&!g.Equals(IPAddress.IPv6Any)).Distinct().Take(16).ToArray();
                foreach(var a in props.UnicastAddresses){
                    if(rows.Count>=MaxAddresses){truncated=true;break;}
                    var ip=a.Address;int family=ip.AddressFamily==AddressFamily.InterNetworkV6?6:4;
                    var state=a.DuplicateAddressDetectionState;
                    rows.Add(new(SecurityHardening.Visible(nic.Name),family==6?v6:v4,ip.ToString(),family,a.PrefixLength,PrefixGroup(ip,a.PrefixLength),
                        Kind(ip),state.ToString(),a.PrefixOrigin.ToString(),a.SuffixOrigin.ToString(),
                        up,Candidate(ip,state,up),gateways.Where(g=>g.AddressFamily==ip.AddressFamily).Select(g=>g.ToString()).ToArray()));
                }
            }catch(NetworkInformationException){unreadable++;}
            catch(PlatformNotSupportedException){unreadable++;}
            if(truncated)break;
        }
        return new(rows.OrderByDescending(a=>a.Candidate).ThenByDescending(a=>a.Family).ThenBy(a=>a.InterfaceIndex).ThenBy(a=>a.IP,StringComparer.Ordinal).ToArray(),truncated,unreadable);
    }

    // The GUI only probes authenticated, explicitly configured direct SFTP
    // destinations. Never silently bypass a proxy or send passwords/SSH data.
    internal static Target[] Targets(ServerSettings? settings)
    {
        if(settings==null||settings.Proxy!=null||string.IsNullOrEmpty(settings.Fingerprint))return [];
        if(settings.Multi&&!string.IsNullOrEmpty(settings.SecondaryFingerprint))
            return [new("P1",settings.Host,settings.Port),new("P2",settings.SecondaryHost,settings.SecondaryPort)];
        return [new("P1",settings.Host,settings.Port)];
    }

    internal static (Probe[] Probes,bool Truncated) Plan(Snapshot inventory,Destination[] destinations,int limit=MaxProbes)
    {
        // Sample different interface/prefix groups before another address of
        // the same group. Alternate families to avoid exhausting the cap on IPv6.
        var grouped=inventory.Addresses.Where(a=>a.Candidate)
            .DistinctBy(a=>a.IP).GroupBy(a=>(a.Family,a.InterfaceIndex,a.PrefixGroup))
            .OrderByDescending(g=>g.Key.Family).ToArray();
        var v6=new Queue<Queue<Address>>(grouped.Where(g=>g.Key.Family==6).Select(g=>new Queue<Address>(g)));
        var v4=new Queue<Queue<Address>>(grouped.Where(g=>g.Key.Family==4).Select(g=>new Queue<Address>(g)));
        var groups=new List<Queue<Address>>();
        while(v6.Count+v4.Count>0){if(v6.TryDequeue(out var a))groups.Add(a);if(v4.TryDequeue(out var b))groups.Add(b);}
        var rows=new List<Probe>();
        bool truncated=false;
        while(groups.Any(g=>g.Count>0)){
            foreach(var group in groups){
                if(group.Count==0)continue;
                var source=group.Dequeue();
                foreach(var destination in destinations){
                    if((destination.IP.AddressFamily==AddressFamily.InterNetworkV6?6:4)!=source.Family)continue;
                    if(rows.Count>=Math.Clamp(limit,0,MaxProbes)){truncated=true;break;}
                    rows.Add(new(source,destination));
                }
                if(truncated)break;
            }
            if(truncated)break;
        }
        return (rows.ToArray(),truncated);
    }

    internal static Task<ProbeResult> ProbeOne(Probe probe,CancellationToken ct)=>
        ProbeSocket(probe.Destination,IPAddress.Parse(probe.Source.IP),ct);

    // Compare the exact same target IP/port with Windows' automatic source
    // selection. The socket only exists for this explicitly requested probe.
    internal static Task<ProbeResult> ProbeDefault(Destination destination,CancellationToken ct)=>
        ProbeSocket(destination,null,ct);

    static async Task<ProbeResult> ProbeSocket(Destination dst,IPAddress? source,CancellationToken ct)
    {
        string status;double? milliseconds=null;string? localAddress=null;
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        try{
            using var socket=new Socket(dst.IP.AddressFamily,SocketType.Stream,ProtocolType.Tcp);
            if(dst.IP.AddressFamily==AddressFamily.InterNetworkV6)socket.DualMode=false;
            if(source!=null)socket.Bind(new IPEndPoint(source,0));
            var watch=Stopwatch.StartNew();
            await socket.ConnectAsync(new IPEndPoint(dst.IP,dst.Target.Port),deadline.Token).ConfigureAwait(false);
            milliseconds=Math.Round(watch.Elapsed.TotalMilliseconds,1);
            localAddress=(socket.LocalEndPoint as IPEndPoint)?.Address.ToString();
            status="Connected";
        }catch(OperationCanceledException) when(!ct.IsCancellationRequested){status="Timeout";}
        catch(SocketException ex){ct.ThrowIfCancellationRequested();status=ex.SocketErrorCode.ToString();}
        ct.ThrowIfCancellationRequested();
        return new(source?.ToString()??"",dst.Target.Name,dst.IP.ToString(),dst.Target.Port,status,milliseconds,localAddress);
    }

    internal static async Task<Report> ProbeAsync(Snapshot inventory,Target[] targets,CancellationToken ct)
    {
        var destinations=new List<Destination>();var unresolved=new List<string>();bool truncated=false;
        foreach(var target in targets.Take(2)){
            ct.ThrowIfCancellationRequested();
            using var dnsDeadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
            dnsDeadline.CancelAfter(TimeSpan.FromSeconds(4));
            try{
                var ips=await Dns.GetHostAddressesAsync(target.Host,dnsDeadline.Token).ConfigureAwait(false);
                // No scanning: at most two DNS results per family per explicit target.
                var usable=ips.Where(ip=>!ip.IsIPv4MappedToIPv6&&!ip.IsIPv6Multicast&&
                    !ip.Equals(IPAddress.Any)&&!ip.Equals(IPAddress.IPv6Any)).Distinct().ToArray();
                foreach(var family in usable.GroupBy(ip=>ip.AddressFamily)){
                    if(family.Count()>2)truncated=true;
                    destinations.AddRange(family.Take(2).Select(ip=>new Destination(target,ip)));
                }
                if(usable.Length==0)unresolved.Add(target.Name);
            }catch(SocketException){unresolved.Add(target.Name);}
            catch(OperationCanceledException) when(!ct.IsCancellationRequested){unresolved.Add(target.Name);}
        }
        var unique=destinations.Distinct().ToArray();
        // The baseline and bound probes share one strict total connection cap.
        var defaults=new ProbeResult[unique.Length];
        for(int start=0;start<defaults.Length;start+=4){
            ct.ThrowIfCancellationRequested();
            var batch=await Task.WhenAll(unique.Skip(start).Take(4).Select(p=>ProbeDefault(p,ct))).ConfigureAwait(false);
            Array.Copy(batch,0,defaults,start,batch.Length);
        }
        var plan=Plan(inventory,unique,MaxProbes-defaults.Length);truncated|=plan.Truncated;
        var results=new ProbeResult[plan.Probes.Length];
        // At most four simultaneous connections. No SSH handshake, payload, or auth.
        for(int start=0;start<results.Length;start+=4){
            ct.ThrowIfCancellationRequested();
            var batch=await Task.WhenAll(plan.Probes.Skip(start).Take(4).Select(p=>ProbeOne(p,ct))).ConfigureAwait(false);
            Array.Copy(batch,0,results,start,batch.Length);
        }
        return new(results,unresolved.ToArray(),truncated||inventory.Truncated,defaults);
    }
}
