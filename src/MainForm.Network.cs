namespace MsSftp;

internal sealed partial class MainForm
{
    long lastNetworkRequest=long.MinValue;
    bool networkAdapterNoExternal;
    string networkAdapterBlockedSwitch="", networkAdapterBlockedMessage="";
    void BlockExternalSwitch(string name,string message,bool noExternal)
    {
        networkAdapterNoExternal=noExternal;
        networkAdapterBlockedSwitch=name;
        networkAdapterBlockedMessage=noExternal?"此電腦沒有 External Hyper-V vSwitch；一般傳輸仍可使用。掃描來源位址後可重新檢查。":SecurityHardening.Visible(message);
        To("advanced",Pack("networkAdapterStatus",new {message=networkAdapterBlockedMessage,active=false,stale=networkAdapter.StaleLeases().Length}));
        State();
    }
    async Task RefreshNetworkDiagnostics(bool probe)
    {
        if(busy||exitRequested||closing)return;
        long now=Environment.TickCount64;
        if(lastNetworkRequest!=long.MinValue&&now-lastNetworkRequest<1500){
            To("advanced",Pack("networkDiagnostics",new {error="請稍後再次診斷。"}));State();return;
        }
        lastNetworkRequest=now;
        if(!probe){
            networkAdapterNoExternal=false;networkAdapterBlockedSwitch="";networkAdapterBlockedMessage="";
            To("advanced",Pack("networkAdapterStatus",new {message="",active=networkAdapter.ActiveLease!=null,stale=networkAdapter.StaleLeases().Length}));
        }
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

internal sealed partial class MainForm
{
    async Task StartTemporaryNetworkAdapter(string switchName)
    {
        if(busy||exitRequested||closing||networkAdapterNoExternal||string.Equals(networkAdapterBlockedSwitch,switchName,StringComparison.Ordinal))return;
        SetBusy(true);
        try{
            var check=await Task.Run(()=>NetworkAdapterManager.CheckExternalSwitch(switchName));
            if(closing||exitRequested)return;
            if(check!=null){
                BlockExternalSwitch(switchName,check.Message,check.NoExternal);
                return;
            }
            if(MessageBox.Show(this,
                I18n.T("MS-SFTP 將在下方已存在的 Hyper-V External vSwitch 上新增一張臨時管理作業系統網路卡。Windows 可能透過該介面取得 IPv4／IPv6 位址並新增路由。程式會將介面 Metric 設為 4096，並停用此介面的 DNS 名稱註冊；不會修改既有 vSwitch 或實體網卡設定。要繼續嗎？"),
                I18n.T("臨時 Hyper-V 網路卡（實驗功能）"),MessageBoxButtons.OKCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
            var lease=await networkAdapter.CreateAsync(switchName,CancellationToken.None);
            To("advanced",Pack("networkAdapterStatus",new {message=I18n.F("已在 {0} 上建立臨時介面；等待 Windows IPv6 Router Advertisement／DHCPv6。",lease.SwitchName),active=true,stale=networkAdapter.StaleLeases().Length}));
            State();
            await Task.Delay(1500);
            if(!closing&&!exitRequested){
                var inventory=await Task.Run(SourceAddressPool.Discover);
                To("advanced",Pack("networkDiagnostics",new {inventory,report=(SourceAddressPool.Report?)null,capturedAt=DateTimeOffset.UtcNow}));
            }
        }catch(NetworkAdapterManager.SwitchUnavailableException ex){
            BlockExternalSwitch(switchName,ex.Message,ex.NoExternal);
        }catch(OperationCanceledException){
            To("advanced",Pack("networkAdapterStatus",new {message=I18n.T("UAC 已取消；未變更網路介面。"),active=false,stale=networkAdapter.StaleLeases().Length}));
        }catch(Exception ex){
            To("advanced",Pack("networkAdapterStatus",new {message=SecurityHardening.Visible(ex.Message),active=networkAdapter.ActiveLease!=null,stale=networkAdapter.StaleLeases().Length}));
        }finally{if(!closing)SetBusy(false);}
    }

    async Task StopTemporaryNetworkAdapter()
    {
        if(busy||networkAdapter.ActiveLease==null)return;
        SetBusy(true);
        try{
            await networkAdapter.StopAsync(CancellationToken.None);
            To("advanced",Pack("networkAdapterStatus",new {message=I18n.T("已移除臨時介面。"),active=false,stale=networkAdapter.StaleLeases().Length}));
        }catch(Exception ex){
            To("advanced",Pack("networkAdapterStatus",new {message=SecurityHardening.Visible(ex.Message),active=networkAdapter.ActiveLease!=null,stale=networkAdapter.StaleLeases().Length}));
        }finally{if(!closing)SetBusy(false);}
        State();
    }

    async Task CleanupStaleNetworkAdapter()
    {
        if(busy||networkAdapter.StaleLeases().Length==0)return;
        SetBusy(true);
        try{
            await networkAdapter.CleanupOneStaleAsync(CancellationToken.None);
            To("advanced",Pack("networkAdapterStatus",new {message=I18n.T("已檢查並清理一個先前留下的臨時介面。"),active=false,stale=networkAdapter.StaleLeases().Length}));
        }catch(OperationCanceledException){
            To("advanced",Pack("networkAdapterStatus",new {message=I18n.T("UAC 已取消；保留原有清理紀錄。"),active=false,stale=networkAdapter.StaleLeases().Length}));
        }catch(Exception ex){
            To("advanced",Pack("networkAdapterStatus",new {message=SecurityHardening.Visible(ex.Message),active=false,stale=networkAdapter.StaleLeases().Length}));
        }finally{if(!closing)SetBusy(false);}
        State();
    }
}
