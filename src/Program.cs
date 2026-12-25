namespace MsSftp;
internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if(args.Length==2&&args[0]=="--internal-network-adapter")return NetworkAdapterManager.RunBroker(args[1]);
        ApplicationConfiguration.Initialize();
        AppTheme.Load(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MS-SFTP"));
        Application.Run(new MainForm());
        return 0;
    }
}
