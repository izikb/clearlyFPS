using System;
using System.Diagnostics;
using Microsoft.Win32;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
[assembly:System.Runtime.CompilerServices.InternalsVisibleTo("clearlyFPSCheck")]
[assembly:AssemblyTitle("clearlyFPS")]
[assembly:AssemblyProduct("clearlyFPS")]
[assembly:AssemblyDescription("Windows frame timing recorder")]
#if !UPDATE_CORE
[assembly:AssemblyVersion("2.7.5.0")]
#endif
namespace clearlyFPS {
internal sealed class Game {
    public int Id;
    public string Name;
    public DateTime? Since;
    public override string ToString() => Name+"   ·   PID "+Id;
}
internal sealed class SignInSetting {
    const string Key=@"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name="clearlyFPS";
    internal const string Argument="--startup";
    readonly Func<string> read;
    readonly Action<string> write;
    readonly string command;
    public SignInSetting():this(Application.ExecutablePath,ReadEntry,WriteEntry) {}
    internal SignInSetting(string path,Func<string> read,Action<string> write) {
        command="\""+path+"\" "+Argument;
        this.read=read;this.write=write;
    }
    static string ReadEntry() {
        using(var key=Registry.CurrentUser.OpenSubKey(Key))
            return (string)key?.GetValue(Name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
    }
    static void WriteEntry(string value) {
        using(var key=Registry.CurrentUser.CreateSubKey(Key)) {
            if(value==null)key.DeleteValue(Name,false);
            else key.SetValue(Name,value,RegistryValueKind.String);
        }
    }
    public bool Enabled {
        get=>string.Equals(read(),command,StringComparison.OrdinalIgnoreCase);
        set {
            var existing=read();
            if(existing!=null && !string.Equals(existing,command,StringComparison.OrdinalIgnoreCase)) {
                // Only replace an old clearlyFPS registration when the portable app moves.
                if(!value || !existing.StartsWith("\"") ||
                   !existing.EndsWith("\\clearlyFPS.exe\" "+Argument,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("A different startup command already uses this name.");
            }
            if(value && command.Length>260)throw new IOException("The startup path is too long.");
            write(value?command:null);
        }
    }
}
internal sealed partial class Dashboard:GlassWindow {
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h,int id,uint modifiers,uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h,int id);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int id);
    readonly Color ink=Glass.White,dim=Glass.Muted;
    readonly ComboBox game=new ProcessBox();
    readonly NumericUpDown duration=new SecondsBox(),delay=new SecondsBox();
    readonly RadioButton timed=new ModeButton(),session=new ModeButton();
    readonly CheckBox display=new Switch("layers","Track displayed FPS","Include display changes in reports");
    readonly CheckBox startup=new Switch("power","Start with Windows","Open in the system tray at sign-in");
    readonly Panel themes=new Panel{BackColor=Glass.Field,AccessibleName="Theme"};
    readonly ThemeOption fancy=new ThemeOption("Fancy"),matte=new ThemeOption("Matte");
    static string ThemeFile=>Path.Combine(clearlyFPS.Capture.Home,"theme.txt");
    internal static bool SavedMatte() {
        try {return File.Exists(ThemeFile) && File.ReadAllText(ThemeFile).Trim()=="Matte";}
        catch(IOException){return false;}
        catch(UnauthorizedAccessException){return false;}
    }
    void SelectTheme(object sender,EventArgs e) {
        if(!((ThemeOption)sender).Checked || Glass.Matte==matte.Checked) return;
        Glass.Matte=matte.Checked;
        ThemeChanged();
        strip?.ApplyTheme();
        try {
            Directory.CreateDirectory(clearlyFPS.Capture.Home);
            File.WriteAllText(ThemeFile,Glass.Matte?"Matte":"Fancy");
        } catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException) {
            state.Text="Theme applied for this session. Could not save the preference.";
        }
    }
    Overlay strip;
    bool toggleKey,choosing,switching;
    Button monitor,rescan,import;
    Label state;
    Button record;

    Form report;
    internal event Action<Form> ReportPrepared;
    Capture live;
    internal Action RecordingStarted=RecordingCue.Play;
    bool closing,hotkey;
    string last;
    const string Auto="Foreground game";
    T Put<T>(Control parent,T c,int x,int y,int w,int h) where T:Control {
        c.SetBounds(x,y,w,h);
        parent.Controls.Add(c);
        return c;
    }
    Label TextAt(Control parent,string text,int x,int y,int w,int h,float size,Color color,bool bold=false,ContentAlignment align=ContentAlignment.MiddleLeft) =>
        Put(parent,new Label {Text=text,BackColor=Color.Transparent,Font=new Font("Segoe UI",size,bold?FontStyle.Bold:FontStyle.Regular),ForeColor=color,TextAlign=align,AutoEllipsis=true,UseMnemonic=false},x,y,w,h);
    GlassButton ActionAt(Control parent,string label,int x,int y,int w,int h,Action action,string glyph="folder") {
        var b=Put(parent,new GlassButton(glyph){Text=label,AccessibleName=label.Length==0?glyph:label},x,y,w,h);
        b.Click+=(s,e)=>action();
        return b;
    }
    void Chrome(Form f,int x,int y) {
        var minimize=ActionAt(f,"",x,y,34,34,()=>f.WindowState=FormWindowState.Minimized,"min");
        var close=ActionAt(f,"",x+40,y,34,34,f.Close,"close");
        minimize.AccessibleName="Minimize to taskbar";
        close.AccessibleName="Close to tray";
        minimize.TabStop=close.TabStop=false;
    }
    void Field(NumericUpDown field,int x,int min,int max,int val,string name) {
        field.Minimum=min; field.Maximum=max; field.Value=val;
        field.AccessibleName=name+" in seconds";
        var dec=ActionAt(this,"",x+3,229,34,34,()=>field.DownButton(),"min");
        Put(this,field,x+39,235,77,24);
        var inc=ActionAt(this,"",x+118,229,34,34,()=>field.UpButton(),"plus");
        dec.AccessibleName="Decrease "+name;inc.AccessibleName="Increase "+name;
        field.EnabledChanged+=(s,e)=>dec.Enabled=inc.Enabled=field.Enabled;
    }
    protected override void PaintSurface(Graphics g) {
        Glass.Logo(g,29,19,34);
        Glass.Label(g,"clearlyFPS",71,12,300,48,24,ink,true);
        Glass.Box(g,214,19,153,35,Glass.ControlRadius,Glass.Field,Glass.Field,Glass.A(64));
        Glass.Pane(g,26,74,708,105);
        Glass.Pane(g,26,193,708,94);
        Glass.Pane(g,26,301,346,72);
        Glass.Pane(g,388,301,346,72);
        Glass.Shadow(g,26,389,346,83,Glass.PanelRadius);
        Glass.Shadow(g,388,389,346,83,Glass.PanelRadius);
        Glass.Label(g,"Game process",46,86,170,28,14,ink,true);
        Glass.Label(g,"Select a window or type an .exe name",336,86,379,28,12.5f,dim,false,StringAlignment.Far);
        void FieldBox(int x,int y,int width)=>Glass.Box(g,x,y,width,44,Glass.ControlRadius,Glass.Field,Glass.Field,Glass.A(64));
        FieldBox(48,119,610);
        Glass.Icon(g,"monitor",62,131,20,dim);
        Glass.Label(g,"Recording mode",46,196,190,29,14,ink,true);
        Glass.Label(g,"Duration (sec)",384,196,175,29,14,ink,true);
        Glass.Label(g,"Delay (sec)",555,196,160,29,14,ink,true);
        FieldBox(48,224,320); FieldBox(386,224,155); FieldBox(557,224,155);
        using(var b=new SolidBrush(Glass.Ice))g.FillEllipse(b,32,496,7,7);
        Glass.Label(g,"v"+UpdateStore.Current.ToString(3),651,484,80,30,12.5f,dim,false,StringAlignment.Far);
    }
    public Dashboard(SignInSetting signIn,bool minimized=false):base(760,528) {
        startInTray=minimized;
        if(startInTray)WindowState=FormWindowState.Minimized;
        Glass.Matte=SavedMatte();
        Text="clearlyFPS";Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Put(this,themes,218,23,145,27);
        Put(themes,fancy,0,0,72,27);
        Put(themes,matte,73,0,72,27);
        (Glass.Matte?matte:fancy).Checked=true;
        fancy.CheckedChanged+=SelectTheme;matte.CheckedChanged+=SelectTheme;
        import=ActionAt(this,"Import log",377,18,121,37,ImportLog,"import");
        ActionAt(this,"Open logs",508,18,120,37,OpenLogs);
        Chrome(this,649,20);
        game.AccessibleName="Game process";Put(this,game,93,128,553,27);
        rescan=ActionAt(this,"",668,118,45,46,Scan,"refresh");
        rescan.AccessibleName="Refresh game list";
        session.Text="Full session";timed.Text="Timed test";
        Put(this,session,52,228,155,36);Put(this,timed,209,228,155,36);
        Field(duration,386,1,86400,60,"duration");Field(delay,557,0,600,0,"delay");
        timed.CheckedChanged+=(s,e)=>duration.Enabled=timed.Checked && timed.Enabled;
        session.Checked=true;
        Put(this,display,44,315,310,44);
        Put(this,startup,406,315,310,44);
        monitor=ActionAt(this,"Start overlay",21,386,356,94,()=>Toggle(true,false),"overlay");
        record=ActionAt(this,"Start recording",383,386,356,94,()=>Toggle(false,false),"record");
        state=TextAt(this,"Ready",46,483,453,32,10,dim);
        Put(this,updates,510,485,141,28);
        duration.ValueChanged+=(s,e)=>Details();
        delay.ValueChanged+=(s,e)=>Details();
        timed.CheckedChanged+=(s,e)=>Details();
        ResumeLayout(true);
        Scan();LoadPreferences();SyncControls();
        try {startup.Checked=signIn.Enabled;}
        catch(Exception) {
            startup.Enabled=false;
            state.Text="Unable to read the Windows startup setting.";
        }
        startup.Click+=(s,e)=>{
            try {
                signIn.Enabled=startup.Checked;
                SyncControls();
            } catch(Exception ex) {
                startup.Checked=!startup.Checked;
                state.Text="Could not change startup. "+ex.Message;
            }
        };
        ActiveControl=monitor;
    }
    void Details() {
        var a=(GlassButton)monitor;var b=(GlassButton)record;
        a.Detail=live?.Feed!=null?"Showing live stats":"Live stats only";
        b.Detail=live?.Saving==true?"Preparing report":live?.Recording==true?"Benchmark in progress":
            (timed.Checked?duration.Value+" sec test":"Full session")+(delay.Value==0?"":"  ·  "+delay.Value+" sec delay");
        a.Invalidate();b.Invalidate();
    }
    string Bind(int id,Keys key,out bool bound) {
        foreach(uint modifiers in new uint[]{0x4000,0x4006}) {
            if(!RegisterHotKey(Handle,id,modifiers,(uint)key)) continue;
            bound=true;
            return (modifiers==0x4000?"":"Ctrl + Shift + ")+key;
        }
        bound=false;
        return "Button only";
    }
    protected override void OnShown(EventArgs e) {
        base.OnShown(e);
        string a=Bind(20,Keys.F7,out toggleKey),b=Bind(19,Keys.F8,out hotkey);
        ((GlassButton)monitor).KeyText=a;((GlassButton)record).KeyText=b;Details();
        SetupTray();
        EnableDiagnostics(this,()=>null,()=>report!=null);
        if(UseUpdates)SetupUpdates();
        if(state.Text=="Ready")SyncControls();
    }
    protected override void WndProc(ref Message m) {
        if(m.Msg==0x312 && m.WParam.ToInt32()==20) {Toggle(true,true);return;}
        if(m.Msg==0x312 && m.WParam.ToInt32()==19) {Toggle(false,true);return;}
        base.WndProc(ref m);
    }
    protected override void OnFormClosing(FormClosingEventArgs e) {
        if(HandleWindowClose(this,e))return;
        if(live!=null && e.CloseReason==CloseReason.UserClosing) {
            e.Cancel=true;closing=true;live.Stop();return;
        }
        closing=true;
        ClosePrevious();
        RemoveOverlay();
        live?.Stop();
        if(toggleKey) UnregisterHotKey(Handle,20);
        if(hotkey) UnregisterHotKey(Handle,19);
        base.OnFormClosing(e);
    }
    void Scan() {
        var previous=game.SelectedItem as Game;
        var value=game.Text;
        game.BeginUpdate(); game.Items.Clear(); game.Items.Add(Auto);
        int self=Process.GetCurrentProcess().Id;
        var items=new System.Collections.Generic.List<Game>();
        foreach(var p in Process.GetProcesses()) using(p) {
            try {
                if(p.Id==self || p.MainWindowHandle==IntPtr.Zero || p.MainWindowTitle.Length==0) continue;
                if(!GameTarget.Allowed(p.ProcessName))continue;
                var item=new Game{Id=p.Id,Name=p.ProcessName+".exe"};
                try{item.Since=p.StartTime;}catch{}
                items.Add(item);
            } catch{}
        }
        foreach(var item in items.OrderBy(g=>g.Name)) game.Items.Add(item);
        game.SelectedIndex=0;
        if(previous!=null) {
            var same=items.FirstOrDefault(i=>i.Id==previous.Id && i.Name==previous.Name);
            if(same!=null) game.SelectedItem=same;
        } else if(value!="" && value!=Auto) game.Text=value;
        game.EndUpdate();
    }
    void OpenLogs() {
        try {
            Directory.CreateDirectory(clearlyFPS.Capture.Root);
            Process.Start(new ProcessStartInfo(last!=null && Directory.Exists(last)?last:clearlyFPS.Capture.Root){UseShellExecute=true});
        } catch(Exception e){MessageBox.Show(this,e.Message,Text);}
    }
    void ShowSetup()=>ShowWindowFromTray(this);
    internal Func<Form,string[]> ChooseLogs=owner=>{
        using(var d=new OpenFileDialog{Title="Open a capture, ZIP archive or matching pair of logs",
            Filter="Frame data (*.zip, *.csv, *.log, *.txt)|*.zip;*.csv;*.log;*.txt|All files (*.*)|*.*",
            InitialDirectory=Directory.Exists(clearlyFPS.Capture.Root)?clearlyFPS.Capture.Root:null,
            CheckFileExists=true,Multiselect=true,RestoreDirectory=true})
            return d.ShowDialog(owner)==DialogResult.OK?d.FileNames:null;
    };
    internal Func<Form,string> ChooseDrawLog=owner=>{
        using(var d=new OpenFileDialog{Title="Choose the game log from this session",
            Filter="Game logs (*.log, *.csv, *.txt)|*.log;*.csv;*.txt",CheckFileExists=true,RestoreDirectory=true})
            return d.ShowDialog(owner)==DialogResult.OK?d.FileName:null;
    };
    async void ImportLog() {
        if(choosing || live?.Recording==true || live?.Saving==true)return;
        choosing=true;
        try {
            var files=ChooseLogs(this);
            if(files==null)return;
            import.Enabled=themes.Enabled=monitor.Enabled=record.Enabled=false;
            state.Text="Reading frame data…";
            var result=await Task.Run(()=>LogImport.Read(files,clearlyFPS.Capture.Root));
            if(closing || IsDisposed)return;
            last=result.Folder;
            Hide();ShowReport(result);
        } catch(Exception ex) {
            if(!closing)MessageBox.Show(this,ex.Message,"Could not import log",MessageBoxButtons.OK,MessageBoxIcon.Information);
        } finally {
            choosing=false;
            if(!closing){monitor.Enabled=true;SyncControls();}
        }
    }
    internal Action<Image> CopyReport=Clipboard.SetImage;
    internal Func<Form,string,string> ChooseImagePath=PickPng;
    static string PickPng(Form owner,string suggested) {
        using(var dialog=new SaveFileDialog {
            Title="Save full session report",Filter="PNG image (*.png)|*.png",
            FileName=suggested,DefaultExt="png",AddExtension=true,OverwritePrompt=true,
            CheckPathExists=true,RestoreDirectory=true
        }) {
            dialog.FileOk+=(s,e)=>{
                if(!string.Equals(Path.GetExtension(dialog.FileName),".png",StringComparison.OrdinalIgnoreCase)) {
                    e.Cancel=true;
                    MessageBox.Show(owner,"Choose a filename ending in .png.","Save image");
                }
            };
            return dialog.ShowDialog(owner)==DialogResult.OK ? dialog.FileName : null;
        }
    }
    internal void ShowReport(Result r) {
        var popup=new GlassWindow(840,588){Text="clearlyFPS   /   Results",Icon=Icon};
        Chrome(popup,750,5);
        var title=TextAt(popup,"Session results",24,3,170,37,10,dim,true);
        var status=TextAt(popup,"4,200 × 2,400   ·   300 PPI",202,3,193,37,9.5f,dim);
        bool preferGameplay=true;
        var first=r.GameplayView??r;
        byte[] png=File.Exists(first.Graph)?File.ReadAllBytes(first.Graph):null;
        last=first.Folder;
        bool detailed=false,draws=r.Data.Draw!=null,rendering=false;
        var picture=Put(popup,new PictureBox{SizeMode=PictureBoxSizeMode.Zoom},0,44,840,480);
        picture.Disposed+=(s,e)=>picture.Image?.Dispose();
        void Preview(byte[] bytes) {
            using(var data=new MemoryStream(bytes,false))
            using(var source=Image.FromStream(data)) {
                // Keep a screen-sized preview. Both export actions read the original PNG.
                int width=Math.Min(source.Width,(int)Math.Round(840*DeviceDpi/96.0));
                var preview=new Bitmap(width,(int)Math.Round(width*480.0/840));
                using(var g=Graphics.FromImage(preview)) {
                    g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.DrawImage(source,new Rectangle(0,0,preview.Width,preview.Height));
                }
                var old=picture.Image;picture.Image=preview;old?.Dispose();
                png=bytes;
            }
        }
        if(png!=null) {
            Preview(png);
        } else {
            picture.Visible=false;
            TextAt(popup,r.Game+"    /    "+r.Span,26,66,790,52,20,ink,true);
            string[] fields={"Average","Median","1% low","0.1% low"};
            for(int i=0;i<fields.Length;i++) {
                TextAt(popup,fields[i]+"     "+r.Presents.Values[i]+" FPS"+(r.Display.Count>0?"      Displayed    "+r.Display.Values[i]+" FPS":""),26,121+i*64,790,55,16,Glass.Ice,true);
            }
            TextAt(popup,r.Note,26,350,790,115,11,dim);
        }
        GlassButton detail=null,range=null,scope=null;
        Result matched=null;
        EnableDiagnostics(popup,()=>matched??r,()=>rendering);
        string page="";
        void Scope(Result whole,Result active) {
            scope.Visible=whole.GameplayView!=null;
            scope.Text=active.ExcludedMs>0?"Full session":"Gameplay only";
            scope.AccessibleName=scope.Text;
            if(!detailed)title.Text=active.ExcludedMs>0?"Estimated gameplay":"Session results";
            page=(active.ExcludedMs>0?"_gameplay":"")+(detailed?(draws?"_draws":"_time"):"");
        }
        async void SwitchPage(bool show,bool byDraw,bool changeScope=false) {
            if(rendering || popup.IsDisposed)return;
            rendering=true;
            detail.Enabled=range.Enabled=scope.Enabled=false;
            status.Text="Preparing report…";
            try {
                if(show && !detailed && matched==null && r.Data.Linked && r.Frames!=null && AutoPair.Eligible(r.Game)) {
                    await Task.Run(()=>DetailPlot.SaveRanges(r));
                    if(popup.IsDisposed)return;
                    matched=r;
                }
                if(show && !detailed && matched==null && !r.Data.Linked &&
                    (r.GameLog!=null || AutoPair.Eligible(r.Game))) {
                    matched=await Task.Run(()=>AutoPair.TryFind(r,clearlyFPS.Capture.Root));
                    if(popup.IsDisposed)return;
                    if(matched!=null)byDraw=true;
                }
                var whole=matched!=null && (show || r.Frames!=null)?matched:r;
                bool filtered=changeScope?!preferGameplay:preferGameplay;
                var active=filtered?whole.GameplayView??whole:whole;
                if(active.Data.Draw==null)byDraw=false;
                bool selected=byDraw;
                var next=await Task.Run(()=>show?DetailPlot.Render(active,selected):File.ReadAllBytes(active.Graph));
                if(popup.IsDisposed)return;
                Preview(next);
                last=active.Folder;
                detailed=show;draws=byDraw;
                preferGameplay=filtered;
                title.Text=show?(matched!=null?"Matched capture":"Detailed frame data"):"Session results";
                Scope(whole,active);
                detail.Text=show?"Session overview":"Detailed frame rate data";
                detail.AccessibleName=detail.Text;
                range.Visible=show && (active.Data.Draw!=null || (matched==null && whole.Frames!=null && whole.Data.Draw==null));
                range.Text=active.Data.Draw==null?"Link draw log":draws?"Time ranges":"Draw ranges";
                range.AccessibleName=range.Text;
            } catch(Exception ex) {
                if(!popup.IsDisposed)MessageBox.Show(popup,ex.Message,"Could not display frame data");
            } finally {
                rendering=false;
                if(!popup.IsDisposed){detail.Enabled=range.Enabled=scope.Enabled=true;status.Text="4,200 × 2,400   ·   300 PPI";}
            }
        }
        scope=ActionAt(popup,"Full session",404,4,160,36,()=>SwitchPage(detailed,draws,true),"clock");
        Scope(r,first);
        detail=ActionAt(popup,"Detailed frame rate data",22,535,213,42,()=>SwitchPage(!detailed,draws),"analysis");
        detail.Enabled=png!=null;
        range=ActionAt(popup,"Time ranges",575,4,156,36,async ()=>{
            if(matched!=null || r.Data.Draw!=null){SwitchPage(true,!draws);return;}
            if(rendering)return;
            rendering=true;
            detail.Enabled=range.Enabled=false;
            try {
                var file=ChooseDrawLog(popup);
                if(file==null)return;
                status.Text="Matching draw windows…";
                var paired=await Task.Run(()=>LogImport.Read(new[]{r.Frames,file},clearlyFPS.Capture.Root));
                if(popup.IsDisposed)return;
                r=paired;last=r.Folder;
            } catch(Exception ex) {
                if(!popup.IsDisposed)MessageBox.Show(popup,ex.Message,"Could not link draw log");
                return;
            } finally {
                rendering=false;
                if(!popup.IsDisposed){detail.Enabled=range.Enabled=true;status.Text="4,200 × 2,400   ·   300 PPI";}
            }
            SwitchPage(true,true);
        },"clock");
        range.Visible=false;
        if(png!=null) ActionAt(popup,"Copy image",244,535,135,42,()=>{
            try {
                using(var data=new MemoryStream(png,false))
                using(var source=Image.FromStream(data)) CopyReport(source);
                status.Text="Report copied";
            } catch(Exception e) {
                MessageBox.Show(popup,e.Message,"Could not copy report",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            }
        },"copy");
        if(png!=null) ActionAt(popup,"Save image…",388,535,143,42,()=>{
            try {
                string path=ChooseImagePath(popup,"clearlyFPS_"+Path.GetFileName(r.Folder)+page+".png");
                if(path==null) return;
                File.WriteAllBytes(path,png);
                status.Text="Saved "+Path.GetFileName(path);
            } catch(Exception e) {
                MessageBox.Show(popup,e.Message,"Could not save image",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            }
        },"save");
        ActionAt(popup,"Open logs",540,535,130,42,OpenLogs);
        ActionAt(popup,"New test",679,535,139,42,()=>{ClosePrevious();ShowSetup();},"new");
        popup.FormClosing+=(s,e)=>HandleWindowClose(popup,e);
        popup.FormClosed+=(s,e)=>report=null;
        popup.ResumeLayout(true);
        ReportPrepared?.Invoke(popup);
        report=popup;
        popup.Show();popup.Activate();
    }
    void RemoveOverlay() {
        if(strip!=null) {strip.Dispose();strip=null;UpdateWatcher();}
    }
    void SyncControls() {
        bool watching=live?.Feed!=null,recording=live?.Recording==true,finishing=live?.Saving==true;
        game.Enabled=rescan.Enabled=display.Enabled=live==null;
        themes.Enabled=!recording && !finishing;
        import.Enabled=!recording && !finishing;
        monitor.Text=watching?"Stop overlay":"Start overlay";
        record.Enabled=!finishing;
        record.Text=finishing?"Saving…":recording?(session.Checked?"End session":"Stop recording"):"Start recording";
        record.AccessibleName=record.Text;monitor.AccessibleName=monitor.Text;
        SyncTray();
        timed.Enabled=session.Enabled=delay.Enabled=!recording && !finishing;
        duration.Enabled=timed.Checked && timed.Enabled;
        state.Text=finishing?"Finishing benchmark":recording?(watching?"Recording with overlay":"Recording"):
            watching?"Overlay active   ·   No logs are being saved":"Ready";
        if(live==null)state.Text="Ready   ·   Automatic game detection";
        if(trial!=null)state.Text="Checking for game frames…";
        if(live!=null && targetName!=null)state.Text=targetName+"   ·   "+state.Text;
        Details();
        if(live!=null && live.ActivePid==0 && (watching || recording))
            state.Text="Waiting for "+(live.Name??"the game");
    }
    void UpdateStrip() {
        if(trial!=null || live?.Feed==null) RemoveOverlay();
        else if(strip==null && live.ActivePid!=0) {
            strip=new Overlay(live.ActivePid,live.Feed,live.Sampler){Foreground=Foreground};
            UpdateWatcher();
        }
    }
    void ClosePrevious() {
        if(report==null) return;
        switching=true;
        try {report.Close();} finally {switching=false;}
    }
    void BeginBenchmark(Capture config) {
        TrackFocus(config,Foreground());
        if(config.StartRecording(timed.Checked?(int)duration.Value:0,(int)delay.Value)) {
            ClosePrevious();
            if(config.ActivePid!=0 && hotkey) Hide();
        }
    }
    void Finished(Result result,Exception problem) {
        if(closing || IsDisposed) return;
        SyncControls();
        if(problem!=null) {
            ShowSetup();
            MessageBox.Show(this,problem.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Information);
            return;
        }
        last=result.Folder;
        ClosePrevious();Hide();ShowReport(result);
    }
    async void Toggle(bool overlayMode,bool key,Game detected=null,bool bySelection=false) {
        if(closing || choosing) return;
        if(live!=null) {
            if(trial!=null) {
                // A manual request takes precedence over the automatic frame check.
                EndTrial();
                UpdateStrip();SyncControls();
                if(overlayMode)return;
            }
            if(overlayMode) {
                bool enable=live.Feed==null;
                if(enable)muted.Remove(live.ActivePid);
                else if(live.Started.HasValue)muted[live.ActivePid]=live.Started.Value;
                autoStarted=false;
                live.SetMonitor(enable);
                UpdateStrip();
            } else if(live.Recording) {
                live.StopRecording();
                if(!live.Saving && live.Feed!=null && !Visible && !inTray) ShowSetup();
            } else if(!live.Saving) BeginBenchmark(live);
            SyncControls();
            return;
        }
        var config=new Capture{Displayed=display.Checked,RecordingStarted=RecordingStarted};
        try {
            choosing=true;
            string entered=game.Text.Trim();
            var selected=game.SelectedItem as Game;
            if(detected!=null) {
                config.Pid=detected.Id;config.Earliest=detected.Since;
            } else if(selected!=null && entered==selected.ToString()) {
                config.Pid=selected.Id;config.Earliest=selected.Since;
            } else if(entered==Auto) {
                if(!key) {
                    for(int i=5;i>0;i--) {
                        state.Text="Focus the game   /   "+i+" s";
                        await Task.Delay(1000);
                        if(closing) return;
                    }
                }
                GetWindowThreadProcessId(Foreground(),out config.Pid);
                if(config.Pid==0 || config.Pid==Process.GetCurrentProcess().Id)
                    throw new Exception("Focus the game first or select a running game from the list.");
            } else {
                if(entered.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)) entered=entered.Substring(0,entered.Length-4);
                if(entered.Length==0 || entered.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || entered.Contains("·   PID"))
                    throw new Exception("Select a running game or type a file name such as Leila.exe.");
                config.Name=entered;
            }
            if(config.Pid!=0) {
                using(var process=Process.GetProcessById(config.Pid)) {
                    if(!GameTarget.Allowed(process.ProcessName))return;
                    if(!config.Earliest.HasValue) {
                        try {config.Earliest=process.StartTime;}catch(System.ComponentModel.Win32Exception){}
                    }
                }
            } else if(!GameTarget.Allowed(config.Name)) {
                state.Text="Select a game executable to continue.";
                return;
            }
            live=config;
            autoStarted=detected!=null || bySelection;
            if(overlayMode) config.SetMonitor(true);
            else BeginBenchmark(config);
            SyncControls();
            config.BeforeStart=pid=>Invoke((Action)(()=>{
                if(live!=config || closing) return;
                TrackFocus(config,Foreground());
                targetName=config.TargetName;
                if(overlayMode && detected==null)muted.Remove(pid);
                if(!overlayMode && !Muted(pid,config.Started) && config.Recording) {
                    config.SetMonitor(true);autoStarted=true;
                }
                UpdateStrip();SyncControls();
                if(config.Recording && hotkey) Hide();
            }));
            if(detected==null)config.FramesConfirmed=path=>{
                if(!closing && !IsDisposed && IsHandleCreated)BeginInvoke((Action)(()=>Remember(path,true)));
            };
            config.ReportReady=(r,e)=>Invoke((Action)(()=>Finished(r,e)));
            config.Status=message=>BeginInvoke((Action)(()=>{if(Visible && live==config && config.ActivePid==0)state.Text=message;}));
            choosing=false;
            await Task.Run(()=>config.Run());
        } catch(Exception ex) {
            RemoveOverlay();
            if(detected!=null) {
                muted[detected.Id]=detected.Since.Value;
                if(!closing)tray?.ShowBalloonTip(3000,"Overlay unavailable",ex.Message,ToolTipIcon.Warning);
            } else if(!closing) {ShowSetup();MessageBox.Show(this,ex.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Information);}
        } finally {
            choosing=false;
            EndTrial();
            RemoveOverlay();
            if(!closing && config.TargetClosed && game.SelectedItem is Game old && old.Id==config.ActivePid) {
                game.SelectedIndex=0;
                game.Text=Auto;
            }
            live=null;targetName=null;autoStarted=false;config.Dispose();
            if(!IsDisposed) {
                SyncControls();
                if(closing) Close();
                else {
                    if(!Visible && report==null && !inTray && detected==null) ShowSetup();
                    if(config.TargetClosed || detected!=null || bySelection) {
                        int ended=config.ActivePid;
                        BeginInvoke((Action)(()=>{
                            GetWindowThreadProcessId(Foreground(),out int foreground);
                            if(foreground!=ended)CheckForeground();
                        }));
                    }
                }
            }
        }
    }
}
public static class Program {
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    internal static Dashboard CreateDashboard(string[] args,SignInSetting signIn) =>
        new Dashboard(signIn,args.Contains(SignInSetting.Argument,StringComparer.OrdinalIgnoreCase));
    internal static void ImportPreferences(string home,string previous) {
        if(!Directory.Exists(previous))return;
        foreach(var name in new[]{"theme.txt","games.txt"}) {
            try {
                string source=Path.Combine(previous,name),dest=Path.Combine(home,name);
                if(!File.Exists(dest) && File.Exists(source)) {
                    Directory.CreateDirectory(home);
                    File.Copy(source,dest,false);
                }
            } catch(IOException){} catch(UnauthorizedAccessException){}
        }
    }
    [STAThread] static void Main(string[] args) {
        SetProcessDPIAware();
#if !UPDATE_CORE
        var entry=UpdateStore.InstalledEntry();
        if(entry!=null){entry.Invoke(null,new object[]{args});return;}
#endif
        RunApp(args);
    }
    // The first process owns the named event for its entire message loop. A
    // signal sent during startup remains pending until the dashboard is ready.
    internal static void RunOnce(string name,string[] args,Func<Dashboard> create) {
        System.Threading.EventWaitHandle wake;
        bool first;
        try {
            wake=new System.Threading.EventWaitHandle(false,System.Threading.EventResetMode.AutoReset,name,out first);
        } catch(UnauthorizedAccessException) {
            // An elevated copy may already own the event.
            return;
        }
        using(wake) {
            if(!first) {
                if(!args.Contains(SignInSetting.Argument,StringComparer.OrdinalIgnoreCase))wake.Set();
                return;
            }
            using(var dashboard=create()) {
                System.Threading.RegisteredWaitHandle listener=null;
                dashboard.Shown+=(s,e)=>{
                    listener=System.Threading.ThreadPool.RegisterWaitForSingleObject(wake,(state,timeout)=>{
                        try {dashboard.BeginInvoke((Action)dashboard.RestoreWindow);}
                        catch(InvalidOperationException) {} // Already shutting down.
                    },null,System.Threading.Timeout.Infinite,false);
                };
                try {Application.Run(dashboard);}
                finally {listener?.Unregister(null);}
            }
        }
    }
    public static void RunApp(string[] args) {
        // Keep this identity stable across versions, EXE copies and signed updates.
        string name;
        using(var user=System.Security.Principal.WindowsIdentity.GetCurrent())
            name=@"Local\clearlyFPS.Show."+user.User.Value;
        RunOnce(name,args,()=>{
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            ImportPreferences(Capture.Home,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"FrameLedger"));
            var dashboard=CreateDashboard(args,new SignInSetting());
            dashboard.UseUpdates=true;
            return dashboard;
        });
    }
}
}
