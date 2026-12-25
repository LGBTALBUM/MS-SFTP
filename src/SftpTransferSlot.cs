using Renci.SshNet;
namespace MsSftp;

// A slot belongs to one queue worker. Connections never cross workers.
internal sealed class SftpTransferSlot(ServerSettings settings) : IDisposable
{
    SftpClient? control,data;
    ServerSettings? dataSettings;
    internal int PreferredRoute { get; set; }=-1;
    internal SftpClient Control()
    {
        if(control is { IsConnected:true })return control;
        DropControl();
        return control=settings.Connect();
    }
    internal void DropControl(){try{control?.Dispose();}catch{}control=null;}
    internal T ReadControl<T>(Func<SftpClient,T> read,TransferState state,CancellationToken ct) =>
        TransferRecovery.ReadOnly(()=>read(Control()),DropControl,state,ct);
    internal SftpClient Data(ServerSettings endpoint)
    {
        if(data is { IsConnected:true } && endpoint==dataSettings)return data;
        DropData();
        data=endpoint.Connect();dataSettings=endpoint;
        return data;
    }
    internal void DropData(){try{data?.Dispose();}catch{}data=null;dataSettings=null;}
    public void Dispose(){DropData();DropControl();}
}
