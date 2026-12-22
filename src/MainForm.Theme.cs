using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MsSftp;

internal sealed partial class MainForm
{
    long nextThemePoll;
    void PollTheme()
    {
        // Called by the existing UI timer. No registry notifications on a
        // background thread and no WebView calls inside the native OLE drag loop.
        long now=Environment.TickCount64;
        if(now<nextThemePoll)return;
        nextThemePoll=now+1500;
        if(AppTheme.Refresh())ApplyTheme();
    }
    static void ApplyWebTheme(WebView2 web)
    {
        if(web.IsDisposed)return;
        try{web.DefaultBackgroundColor=AppTheme.Shell;}catch(System.Runtime.InteropServices.COMException){}catch(InvalidOperationException){}
        if(web.CoreWebView2 is not {} core)return;
        // PreferredColorScheme also covers WebView-owned menus. The embedded
        // page gets its own explicit host theme message even on older runtimes.
        try{core.Profile.PreferredColorScheme=AppTheme.Current.HighContrast?CoreWebView2PreferredColorScheme.Auto:
            AppTheme.Current.Dark?CoreWebView2PreferredColorScheme.Dark:CoreWebView2PreferredColorScheme.Light;}
        catch(System.Runtime.InteropServices.COMException){}
        catch(NotImplementedException){}
        catch(InvalidOperationException){}
    }
    void ApplyTheme()
    {
        RefreshPalette();ApplyWebTheme(view);
        foreach(var (_,w) in windows){
            if(w.Form.IsDisposed)continue;
            if(w.Form is GlassForm shell)shell.RefreshPalette();
            ApplyWebTheme(w.View);
        }
        foreach(var label in dropStrips.Values){
            if(label.IsDisposed)continue;
            label.BackColor=AppTheme.Strip;label.ForeColor=AppTheme.Ink;
        }
        foreach(var (_,bar) in exportBars){
            if(bar.Handle.IsDisposed)continue;
            if(bar.Handle.Parent is {} panel)panel.BackColor=AppTheme.Strip;
            bar.Handle.BackColor=AppTheme.AccentSurface;bar.Handle.ForeColor=AppTheme.Ink;
            if(bar.Prepare is {} p)AppTheme.ApplyButton(p);
            if(bar.Clear is {} c)AppTheme.ApplyButton(c);
        }
        Send("theme",AppTheme.Payload());
    }
}
