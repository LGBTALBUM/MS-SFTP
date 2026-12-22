using Microsoft.Win32;

namespace MsSftp;

// One host-owned preference for every native window and WebView. Cosmetic only:
// does not change connection state, permission checks or transfer options.
internal static class AppTheme
{
    internal sealed record Snapshot(string Mode,bool Dark,bool HighContrast);
    internal static Snapshot Current {get;private set;}=new("system",false,false);
    internal static bool IsMode(string? mode)=>mode is "system" or "light" or "dark";
    internal static Snapshot Resolve(string? mode,bool systemDark,bool highContrast)
    {
        string selected=IsMode(mode)?mode!:"system";
        return new(selected,!highContrast&&(selected=="dark"||(selected=="system"&&systemDark)),highContrast);
    }
    static bool WindowsDark()
    {
        try{return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is int value&&value==0;}
        catch{return false;}
    }
    static Snapshot ReadSystem(string mode)=>Resolve(mode,mode=="system"&&WindowsDark(),SystemInformation.HighContrast);
    internal static string ReadPreference(string directory)
    {
        try{
            string path=Path.Combine(directory,"theme.txt");
            if(new FileInfo(path).Length>32)return "system";
            string mode=File.ReadAllText(path).Trim();return IsMode(mode)?mode:"system";
        }catch(IOException){return "system";}catch(UnauthorizedAccessException){return "system";}
    }
    internal static void SavePreference(string directory,string mode)
    {
        if(!IsMode(mode))throw new ArgumentException("Invalid theme mode.");
        Directory.CreateDirectory(directory);
        string path=Path.Combine(directory,"theme.txt"),temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllText(temp,mode);File.Move(temp,path,true);}
        finally{try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    internal static void Load(string directory)=>Current=ReadSystem(ReadPreference(directory));
    internal static void Set(string directory,string mode){SavePreference(directory,mode);Current=ReadSystem(mode);}
    internal static bool Refresh()
    {
        var next=ReadSystem(Current.Mode);
        if(next==Current)return false;Current=next;return true;
    }
    internal static object Payload()=>new {mode=Current.Mode,dark=Current.Dark,highContrast=Current.HighContrast};
    internal static Color Shell=>Current.HighContrast?SystemColors.Window:Current.Dark?Color.FromArgb(43,33,49):Color.FromArgb(255,247,251);
    internal static Color Text=>Current.HighContrast?SystemColors.WindowText:Current.Dark?Color.FromArgb(240,219,235):Color.FromArgb(95,75,98);
    internal static Color Ink=>Current.HighContrast?SystemColors.WindowText:Current.Dark?Color.FromArgb(243,208,229):Color.FromArgb(115,77,103);
    internal static Color Strip=>Current.HighContrast?SystemColors.Control:Current.Dark?Color.FromArgb(52,39,54):Color.FromArgb(255,239,247);
    internal static Color AccentSurface=>Current.HighContrast?SystemColors.ControlLight:Current.Dark?Color.FromArgb(89,52,79):Color.FromArgb(255,226,240);
    internal static Color DropSurface=>Current.HighContrast?SystemColors.Highlight:Current.Dark?Color.FromArgb(112,66,94):Color.FromArgb(248,199,224);
    internal static Color Field=>Current.HighContrast?SystemColors.Window:Current.Dark?Color.FromArgb(40,34,46):Color.FromArgb(255,253,253);
    internal static Color Border=>Current.HighContrast?SystemColors.WindowText:Current.Dark?Color.FromArgb(100,70,92):Color.FromArgb(230,167,201);
    internal static Color ButtonSurface=>Current.HighContrast?SystemColors.Control:Current.Dark?Color.FromArgb(78,51,75):Color.FromArgb(255,241,247);
    internal static void ApplyButton(Button button)
    {
        button.UseVisualStyleBackColor=false;button.FlatStyle=FlatStyle.Flat;
        button.BackColor=ButtonSurface;button.ForeColor=Current.HighContrast?SystemColors.ControlText:Ink;
        button.FlatAppearance.BorderColor=Border;button.FlatAppearance.MouseOverBackColor=AccentSurface;
        button.FlatAppearance.MouseDownBackColor=DropSurface;
    }
}
