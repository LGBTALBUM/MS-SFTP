namespace MsSftp;

internal sealed partial class MainForm
{
    long lastNetworkRequest=long.MinValue;
    async Task RefreshNetworkDiagnostics(bool probe)
    {
        if(busy||exitRequested||closing)return;
        long now=Environment.TickCount64;
        if(lastNetworkRequest!=long.MinValue&&now-lastNetworkRequest<1500){
            To("advanced",Pack("networkDiagnostics",new {error="請稍後再次診斷。"}));State();return;
        }
        lastNetworkRequest=now;
        var targets=SourceAddressPool.Targets(settings);
        if(probe&&targets.Length==0){
            To("advanced",Pack("networkDiagnostics",new {error="TCP 探測需要已連線的直連 SFTP。"}));State();return;
        }
        using var stop=new CancellationTokenSource();
        cancellation=stop;SetBusy(true);
        try{
            var inventory=await Task.Run(SourceAddressPool.Discover,stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            var report=probe?await SourceAddressPool.ProbeAsync(inventory,targets,stop.Token):null;
            if(!closing&&!exitRequested)To("advanced",Pack("networkDiagnostics",new {inventory,report,capturedAt=DateTimeOffset.UtcNow}));
        }catch(OperationCanceledException){
            if(!closing&&!exitRequested)To("advanced",Pack("networkDiagnostics",new {error="已取消網路診斷。"}));
        }catch(Exception){
            if(!closing&&!exitRequested)To("advanced",Pack("networkDiagnostics",new {error="無法完成網路診斷。"}));
        }finally{
            cancellation=null;
            if(!closing)SetBusy(false);
        }
    }
}
