using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace clearlyFPS {
internal sealed class AutoCheck:CheckBox {
    public AutoCheck() {
        AccessibleName=Text="Auto-update";
        AccessibleDescription="Install signed updates automatically on the next launch";
        Appearance=Appearance.Button;FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;
        Cursor=Cursors.Hand;
        SetStyle(ControlStyles.UserPaint|ControlStyles.Opaque|ControlStyles.OptimizedDoubleBuffer,true);
    }
    protected override void OnPaint(PaintEventArgs e) {
        var g=e.Graphics;GlassWindow.PaintUnder(this,g);Glass.Prepare(g);
        float s=DeviceDpi/96f;g.ScaleTransform(s,s);
        var top=Checked?Glass.C(0x548eed):Glass.A(30);
        var bottom=Checked?Glass.C(0x8466db):Glass.A(10);
        Glass.Box(g,11,6,15,15,5,top,bottom,Focused && ShowFocusCues?Glass.Ice:Glass.A(124),35);
        if(Checked)using(var pen=new Pen(Glass.White,1.7f))g.DrawLines(pen,new[]{new PointF(14,13),new PointF(17,16),new PointF(23,10)});
        Glass.Label(g,Text,33,0,102,27,13,Glass.Muted,true);
    }
}
internal sealed class UpdateLayout:GlassWindow {
    public UpdateLayout():base(454,239){}
    protected override void PaintSurface(Graphics g) {
        Glass.Logo(g,24,19,28);
        Glass.Label(g,"clearlyFPS",60,14,222,38,19,Glass.White,true);
        Glass.Icon(g,"refresh",405,23,19,Glass.Ice);
        Glass.Pane(g,19,60,416,101,Glass.PanelRadius,false,raised:true);
    }
}
internal sealed partial class Dashboard {
    internal bool UseUpdates;
    readonly AutoCheck updates=new AutoCheck();
    internal UpdateStore store;
    CancellationTokenSource checkCancel;
    System.Windows.Forms.Timer updateClock;
    bool asked,checking,notified,installed;
    string skipped="";
    UpdateStore.Offer pending;
    DateTime nextCheck;
    static string PrefPath=>Path.Combine(clearlyFPS.Capture.Home,"updates.txt");
    internal Func<Form,DialogResult> ShowUpdateDialog;
    internal bool SaveUpdateChoice(bool enabled,string skip) {
        try {
            Directory.CreateDirectory(clearlyFPS.Capture.Home);
            File.WriteAllLines(PrefPath,new[]{enabled?"auto":"ask",skip});
            skipped=skip;asked=true;updates.Checked=enabled;return true;
        }catch(Exception e) when(e is IOException || e is UnauthorizedAccessException) {
            state.Text="Could not save the update setting.";return false;
        }
    }
    internal void SetupUpdates() {
        store=store??new UpdateStore();
        try {
            if(File.Exists(PrefPath)) {
                var saved=File.ReadAllLines(PrefPath);
                asked=saved.Length>0 && (saved[0]=="auto" || saved[0]=="ask");
                updates.Checked=asked && saved[0]=="auto";
                skipped=saved.Length>1?saved[1]:"";
            }
        }catch(IOException){}catch(UnauthorizedAccessException){}
        updates.Click+=(s,e)=>{
            checkCancel?.Cancel();
            if(!SaveUpdateChoice(updates.Checked,"")){updates.Checked=!updates.Checked;return;}
            nextCheck=DateTime.MinValue;
            if(!checking)BeginInvoke((Action)(()=>CheckUpdates(false)));
        };
        menu.Items.Insert(menu.Items.Count-2,new ToolStripMenuItem("Check for updates",null,(s,e)=>{
            if(live!=null || report!=null || choosing){tray.ShowBalloonTip(2400,Text,"Check for updates when you return to setup.",ToolTipIcon.Info);return;}
            RestoreWindow();CheckUpdates(true);
        }));
        updateClock=new System.Windows.Forms.Timer{Interval=60000};
        updateClock.Tick+=(s,e)=>CheckUpdates(false);
        updateClock.Start();
        VisibleChanged+=(s,e)=>{if(Visible && !closing)BeginInvoke((Action)(()=>CheckUpdates(false)));};
        Disposed+=(s,e)=>{updateClock.Dispose();checkCancel?.Cancel();};
        BeginInvoke((Action)(()=>CheckUpdates(false)));
    }
    internal bool AskUpdate(bool first,string version) {
        using(var box=new UpdateLayout{Text=first?"Update preferences":"Update available",Icon=Icon,StartPosition=FormStartPosition.CenterParent}) {
            TextAt(box,first?"Keep clearlyFPS up to date?":"Version "+version+" is available",35,67,385,32,12,Glass.White,true);
            TextAt(box,first?"Install signed updates automatically on the next launch.\r\nChoose Ask first to approve each new version.":"Install the signed update for the next launch?\r\nYour recordings and settings will stay in place.",35,97,388,55,9.5f,Glass.Muted);
            var no=ActionAt(box,first?"Ask first":"Skip version",18,179,195,42,()=>box.DialogResult=DialogResult.No,"clock");
            var yes=ActionAt(box,first?"Enable auto-update":"Install update",220,179,216,42,()=>box.DialogResult=DialogResult.Yes,"save");
            box.CancelButton=no;box.ActiveControl=no;box.ResumeLayout(true);
            return (ShowUpdateDialog==null?box.ShowDialog(this):ShowUpdateDialog(box))==DialogResult.Yes;
        }
    }
    bool IdleForPrompt=>Visible && WindowState==FormWindowState.Normal && live==null && report==null && !choosing && !closing && !IsDisposed;
    internal async void CheckUpdates(bool manual) {
        if(checking || closing || IsDisposed || live!=null || report!=null || choosing)return;
        if(installed) {if(manual)state.Text="Update installed. Exit and reopen clearlyFPS to use it.";return;}
        if(!asked && !IdleForPrompt)return;
        if(!manual && pending==null && DateTime.UtcNow<nextCheck)return;
        checking=true;
        try {
            if(!asked) {
                bool yes=AskUpdate(true,"");
                if(closing || !SaveUpdateChoice(yes,""))return;
            }
            checkCancel=new CancellationTokenSource();
            var token=checkCancel.Token;
            nextCheck=DateTime.UtcNow.AddHours(6);
            if(manual)state.Text="Checking for updates…";
            if(pending==null || manual)pending=await Task.Run(()=>store.CheckAsync(token),token);
            token.ThrowIfCancellationRequested();
            if(closing || IsDisposed)return;
            if(pending==null) {if(manual && IdleForPrompt)state.Text="You have the latest version.";return;}
            var offer=pending;
            string version=offer.Version.ToString(3);
            if(!updates.Checked && !manual && skipped==version){pending=null;return;}
            if(live!=null || report!=null || choosing)return;
            if(!updates.Checked) {
                if(!IdleForPrompt) {
                    if(!notified){tray.ShowBalloonTip(3000,Text,"Update available. Open clearlyFPS to review.",ToolTipIcon.Info);notified=true;}
                    return;
                }
                notified=false;
                if(!AskUpdate(false,version)) {
                    SaveUpdateChoice(false,version);pending=null;state.Text="Skipped version "+version;return;
                }
            }
            if(closing || IsDisposed || live!=null || report!=null)return;
            if(Visible)state.Text="Verifying update "+version+"…";
            await Task.Run(()=>store.InstallAsync(offer,token),token);
            pending=null;installed=true;
            if(IdleForPrompt)state.Text="Version "+version+" installed. It will run on next launch.";
        } catch(OperationCanceledException) {
            if(manual && IdleForPrompt)state.Text="Update check canceled or timed out.";
        } catch(Exception) {
            pending=null;
            if(manual && IdleForPrompt)state.Text="Unable to verify an update. Your version is unchanged.";
        } finally {
            checkCancel?.Dispose();checkCancel=null;checking=false;
        }
    }
}
}
