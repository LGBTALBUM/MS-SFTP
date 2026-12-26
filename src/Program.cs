namespace MsSftp;
internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if(args.Length!=0)return 2;
        ApplicationConfiguration.Initialize();
        using var identity=System.Security.Principal.WindowsIdentity.GetCurrent();
        if(new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator)){
            MessageBox.Show("MS-SFTP must run without administrator privileges.");return 2;
        }
        AppTheme.Load(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MS-SFTP"));
        Application.Run(new MainForm());
        return 0;
    }
}
