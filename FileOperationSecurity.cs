namespace MsSftp;

internal static class FileOperationSecurity
{
    internal static void CopyExact(Stream source,Stream dest,long length,CancellationToken ct)
    {
        TransferBudget.CheckStreamingSelection([length]);
        byte[] buffer=new byte[128*1024];long remaining=length;
        while(remaining>0){
            ct.ThrowIfCancellationRequested();
            int n=TransferBudget.ReadWithIdleTimeout(source,buffer.AsMemory(0,(int)Math.Min(buffer.Length,remaining)),ct);
            if(n<=0)throw new IOException("Source length changed");
            TransferBudget.WriteWithIdleTimeout(dest,buffer.AsMemory(0,n),ct);
            remaining-=n;
        }
        if(TransferBudget.ReadWithIdleTimeout(source,buffer.AsMemory(0,1),ct)!=0)throw new IOException("Source length changed");
        ct.ThrowIfCancellationRequested();
    }
}
