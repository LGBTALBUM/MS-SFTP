using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace MsSftp;

// Custom client-drawn caption; retain the real sizeable HWND, system menu,
// taskbar identity and OLE child HWNDs. Never use a layered/transparent form.
internal class GlassForm : Form
{
    const int WM_NCCALCSIZE=0x83, WM_NCHITTEST=0x84, WM_SETTINGCHANGE=0x1A,
        WM_THEMECHANGED=0x31A, WM_DPICHANGED=0x2E0,
        WM_ENTERSIZEMOVE=0x231, WM_EXITSIZEMOVE=0x232, WM_MOVING=0x216, WM_SIZING=0x214;
    const int HTCLIENT=1, HTCAPTION=2, HTLEFT=10, HTRIGHT=11, HTTOP=12,
        HTTOPLEFT=13, HTTOPRIGHT=14, HTBOTTOM=15, HTBOTTOMLEFT=16, HTBOTTOMRIGHT=17;
    readonly bool custom=!SystemInformation.HighContrast;
    readonly CaptionButton? minimise, maximise, close;
    bool dark;
    bool nativeMove, nativeResize, nativeSizingLoop;
    Rectangle nativeStart;
    internal event Action<GlassForm,Rectangle>? UserMoveCompleted;
    internal event Action<GlassForm,Rectangle>? UserResizeCompleted;
    Color Shell=>AppTheme.Shell;
    Color Ink=>AppTheme.Ink;
    int D(int n)=>Math.Max(1,(int)Math.Round(n*DeviceDpi/96.0));
    int Edge=>WindowState==FormWindowState.Maximized?0:D(6);
    int Caption=>D(34);
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left,Top,Right,Bottom; }
    [DllImport("dwmapi.dll",ExactSpelling=true)] static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int cx,int cy,uint flags);
    public GlassForm()
    {
        if(!custom)return;
        SetStyle(ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint|ControlStyles.ResizeRedraw,true);
        minimise=ButtonFor(CaptionAction.Minimise,"最小化",1000,()=>WindowState=FormWindowState.Minimized);
        maximise=ButtonFor(CaptionAction.Maximise,"最大化",1001,()=>WindowState=WindowState==FormWindowState.Maximized?FormWindowState.Normal:FormWindowState.Maximized);
        close=ButtonFor(CaptionAction.Close,"關閉",1002,Close);
        RefreshPalette();
    }
    enum CaptionAction { Minimise, Maximise, Close }
    // Paint the three glyphs on the same optical grid. Native Button still
    // supplies keyboard invocation and accessibility, without its themed border.
    sealed class CaptionButton : Button
    {
        readonly CaptionAction action;
        bool hover, pressed, restored;
        internal void SetRestoreGlyph(bool value) { if(restored!=value){restored=value;Invalidate();} }
        internal CaptionButton(CaptionAction action)
        {
            this.action=action;
            FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;
            UseVisualStyleBackColor=false;TabStop=true;AccessibleRole=AccessibleRole.PushButton;
            Margin=System.Windows.Forms.Padding.Empty;
            SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
        }
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hover=true;Invalidate();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hover=false;Invalidate();}
        protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);if(e.Button==MouseButtons.Left){pressed=true;Invalidate();}}
        protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);pressed=false;Invalidate();}
        protected override void OnMouseCaptureChanged(EventArgs e){base.OnMouseCaptureChanged(e);if(!Capture){pressed=false;Invalidate();}}
        protected override void OnGotFocus(EventArgs e){base.OnGotFocus(e);Invalidate();}
        protected override void OnLostFocus(EventArgs e){base.OnLostFocus(e);pressed=false;Invalidate();}
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;g.Clear(BackColor);
            if(Width<1||Height<1)return;
            float scale=DeviceDpi/96f;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            var fill=pressed&&hover?FlatAppearance.MouseDownBackColor:hover?FlatAppearance.MouseOverBackColor:BackColor;
            if(fill!=BackColor){using var brush=new SolidBrush(fill);g.FillRectangle(brush,ClientRectangle);}
            using var pen=new Pen(AppTheme.Current.HighContrast&&hover?SystemColors.HighlightText:ForeColor,Math.Max(1f,1.25f*scale)){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
            float x=Width/2f,y=Height/2f,r=5f*scale;
            switch(action){
                case CaptionAction.Minimise:g.DrawLine(pen,x-r,y,x+r,y);break;
                case CaptionAction.Close:g.DrawLine(pen,x-r,y-r,x+r,y+r);g.DrawLine(pen,x-r,y+r,x+r,y-r);break;
                default:
                    if(!restored)g.DrawRectangle(pen,x-r,y-r,2*r,2*r);
                    else{
                        float d=2f*scale;
                        g.DrawRectangle(pen,x-r,y-r+d,2*r-d,2*r-d);
                        g.DrawLines(pen,[new PointF(x-r+d,y-r+d),new PointF(x-r+d,y-r),new PointF(x+r,y-r),new PointF(x+r,y+r-d),new PointF(x+r-d,y+r-d)]);
                    }
                    break;
            }
            // Only show a focus cue during real keyboard navigation, and never
            // leave a default-button rectangle on an inactive window.
            if(Focused&&ShowFocusCues&&FindForm()==Form.ActiveForm){var focus=ClientRectangle;focus.Inflate(-3,-3);if(focus.Width>0&&focus.Height>0)ControlPaint.DrawFocusRectangle(g,focus,ForeColor,fill);}
        }
    }
    CaptionButton ButtonFor(CaptionAction glyph,string label,int tabIndex,Action click)
    {
        var b=new CaptionButton(glyph){AccessibleName=I18n.T(label),TabIndex=tabIndex};
        b.Click+=(_,_)=>click();Controls.Add(b);return b;
    }
    internal void RefreshPalette()
    {
        if(!custom||minimise==null||maximise==null||close==null||Disposing||IsDisposed)return;
        dark=AppTheme.Current.Dark;
        BackColor=Shell;
        foreach(var b in new[]{minimise!,maximise!,close!}){b.BackColor=Shell;b.ForeColor=Ink;b.FlatAppearance.MouseOverBackColor=dark?Color.FromArgb(79,52,75):Color.FromArgb(250,224,237);b.FlatAppearance.MouseDownBackColor=dark?Color.FromArgb(102,61,91):Color.FromArgb(243,197,220);}
        close!.FlatAppearance.MouseOverBackColor=dark?Color.FromArgb(119,51,69):Color.FromArgb(255,210,218);
        if(AppTheme.Current.HighContrast)foreach(var b in new[]{minimise!,maximise!,close!}){b.FlatAppearance.MouseOverBackColor=SystemColors.Highlight;b.FlatAppearance.MouseDownBackColor=SystemColors.Highlight;}
        if(IsHandleCreated&&OperatingSystem.IsWindowsVersionAtLeast(10,0,22000)){
            int corner=3;DwmSetWindowAttribute(Handle,33,ref corner,sizeof(int));
            int border=AppTheme.Current.HighContrast?unchecked((int)0xffffffff):dark?0x005c4664:0x00e3d4f5;DwmSetWindowAttribute(Handle,34,ref border,sizeof(int));
        }
        LayoutShell();Invalidate();
    }
    internal void RefreshCaptionLanguage(){if(!custom)return;minimise!.AccessibleName=I18n.T("最小化");maximise!.AccessibleName=I18n.T(WindowState==FormWindowState.Maximized?"還原":"最大化");close!.AccessibleName=I18n.T("關閉");}
    void LayoutShell()
    {
        if(!custom||minimise==null||maximise==null||close==null)return;
        int e=Edge,h=Caption,w=D(42),top=e,bh=Math.Max(1,h-top-D(2));
        var p=new Padding(e,h,e,e);if(Padding!=p)Padding=p;
        close.SetBounds(Math.Max(e,ClientSize.Width-e-w),top,w,bh);
        maximise.SetBounds(Math.Max(e,close.Left-w),top,w,bh);
        minimise.SetBounds(Math.Max(e,maximise.Left-w),top,w,bh);
        maximise.SetRestoreGlyph(WindowState==FormWindowState.Maximized);RefreshCaptionLanguage();
        // Docked content never covers the caption; buttons sit outside the display rectangle.
        minimise.BringToFront();maximise.BringToFront();close.BringToFront();
    }
    protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);if(!custom)return;RefreshPalette();SetWindowPos(Handle,IntPtr.Zero,0,0,0,0,0x37);}
    protected override void OnResize(EventArgs e){base.OnResize(e);LayoutShell();Invalidate();}
    protected override void OnTextChanged(EventArgs e){base.OnTextChanged(e);Invalidate();}
    protected override void OnActivated(EventArgs e){base.OnActivated(e);Invalidate(true);}
    protected override void OnDeactivate(EventArgs e){base.OnDeactivate(e);Invalidate(true);}
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);if(!custom||ClientSize.Width<1||ClientSize.Height<1)return;
        var area=new Rectangle(0,0,ClientSize.Width,Caption);
        Color left=AppTheme.Current.HighContrast?Shell:dark?Color.FromArgb(57,38,55):Color.FromArgb(255,236,246);
        using var brush=new LinearGradientBrush(area,left,Shell,LinearGradientMode.Horizontal);
        // Keep the caption controls on a uniform section of the same surface.
        float stop=Math.Clamp((minimise?.Left??area.Width)/(float)area.Width,0.01f,0.76f);
        brush.InterpolationColors=new ColorBlend{Colors=[left,Shell,Shell],Positions=[0f,stop,1f]};
        e.Graphics.FillRectangle(brush,area);
        using var line=new Pen(AppTheme.Current.HighContrast?SystemColors.WindowText:dark?Color.FromArgb(79,55,75):Color.FromArgb(249,217,233));
        if(Edge>0)e.Graphics.DrawRectangle(line,0,0,ClientSize.Width-1,ClientSize.Height-1);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);if(!custom||minimise==null)return;
        int size=D(19),x=Edge+D(10);if(Icon is {} icon)e.Graphics.DrawIcon(icon,new Rectangle(x,(Caption-size)/2,size,size));
        x+=size+D(8);var bounds=new Rectangle(x,0,Math.Max(0,minimise.Left-x-D(6)),Caption);
        if(bounds.Width>0)TextRenderer.DrawText(e.Graphics,Text,Font,bounds,Ink,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine);
    }
    protected override void WndProc(ref Message m)
    {
        if(custom&&m.Msg==WM_NCCALCSIZE&&m.LParam!=IntPtr.Zero){
            // Maximized windows include an invisible resize overhang; clamp to work area.
            if(IsZoomed(m.HWnd)){
                var r=Marshal.PtrToStructure<Rect>(m.LParam);var screen=Screen.FromRectangle(Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom)).WorkingArea;
                r.Left=Math.Max(r.Left,screen.Left);r.Top=Math.Max(r.Top,screen.Top);r.Right=Math.Min(r.Right,screen.Right);r.Bottom=Math.Min(r.Bottom,screen.Bottom);Marshal.StructureToPtr(r,m.LParam,false);
            }
            m.Result=IntPtr.Zero;return;
        }
        if(custom&&m.Msg==WM_NCHITTEST){
            long pos=m.LParam.ToInt64();var p=PointToClient(new Point(unchecked((short)(pos&0xffff)),unchecked((short)((pos>>16)&0xffff))));
            int e=Edge;bool l=e>0&&p.X<e,r=e>0&&p.X>=ClientSize.Width-e,t=e>0&&p.Y<e,b=e>0&&p.Y>=ClientSize.Height-e;
            int hit=t?(l?HTTOPLEFT:r?HTTOPRIGHT:HTTOP):b?(l?HTBOTTOMLEFT:r?HTBOTTOMRIGHT:HTBOTTOM):l?HTLEFT:r?HTRIGHT:p.Y<Caption&&p.Y>=0&&!(minimise?.Bounds.Contains(p)??false)&&!(maximise?.Bounds.Contains(p)??false)&&!(close?.Bounds.Contains(p)??false)?HTCAPTION:HTCLIENT;
            m.Result=(IntPtr)hit;return;
        }
        int msg=m.Msg;
        if(msg==WM_ENTERSIZEMOVE){nativeSizingLoop=true;nativeMove=nativeResize=false;nativeStart=Bounds;}
        if(nativeSizingLoop&&msg==WM_MOVING)nativeMove=true;
        if(nativeSizingLoop&&msg==WM_SIZING)nativeResize=true;
        base.WndProc(ref m);
        if(msg==WM_EXITSIZEMOVE&&nativeSizingLoop){
            bool moved=nativeMove&&!nativeResize,resized=nativeResize;var from=nativeStart;
            nativeSizingLoop=nativeMove=nativeResize=false;
            // Let native Windows sizing complete before applying a group layout.
            if(!IsDisposed&&IsHandleCreated){
                if(moved)UserMoveCompleted?.Invoke(this,from);
                else if(resized&&Bounds!=from)UserResizeCompleted?.Invoke(this,from);
            }
        }
        if(custom&&(msg is WM_SETTINGCHANGE or WM_THEMECHANGED or WM_DPICHANGED))RefreshPalette();
    }
}
