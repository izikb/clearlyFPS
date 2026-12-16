using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using System.Threading.Tasks;
using clearlyFPS;
class Check {
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr hwnd,int msg,IntPtr w,IntPtr l);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(IntPtr h, out uint key,out byte alpha,out uint flags);
    static void Alpha(Overlay strip, byte expected) {
        Assert(GetLayeredWindowAttributes(strip.Handle,out _,out byte alpha,out uint flags) && (flags&2)!=0 && alpha==expected,"Unexpected overlay alpha "+alpha);
    }
    static void Theme(Dashboard ui,bool matte) {
        Field<RadioButton>(ui,matte?"matte":"fancy").PerformClick();Pump(100);
        Assert(Glass.Matte==matte && Dashboard.SavedMatte()==matte,"Theme not saved");
        if(matte) Assert(!ui.HasBackdrop && ui.Opacity==1,"Matte still uses acrylic");
    }
    static T Field<T>(object target,string name) => (T)target.GetType().GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(target);
    static void Assert(bool pass,string message) { if(!pass)throw new Exception(message); }
    static void ClickChrome(Form window,string name) =>
        window.Controls.OfType<Button>().Single(b=>b.AccessibleName==name).PerformClick();
    static void NewTest(Form window) =>
        window.Controls.OfType<Button>().Single(b=>b.Text=="New test").PerformClick();
    static void ExitFromTray(Dashboard ui) {
        Field<ContextMenuStrip>(ui,"menu").Items.Cast<ToolStripItem>().Single(i=>i.Text=="Exit clearlyFPS").PerformClick();
        Pump(80);Assert(ui.IsDisposed,"Tray Exit did not quit");
    }
    static void Pump(int ms) {
        var t=Stopwatch.StartNew();do {Application.DoEvents();Thread.Sleep(20);}while(t.ElapsedMilliseconds<ms);
    }
    [System.Runtime.InteropServices.DllImport("user32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)] static extern IntPtr FindWindow(string cls,string title);
    static IntPtr Window(Process sample)=>FindWindow(null,"clearlyFPS renderer "+sample.Id);
    static Process Render(int seconds,string mode="") => Process.Start(new ProcessStartInfo(Path.GetFullPath(@"tests\Renderer.exe"),seconds+" "+mode){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden});
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h,int index);
    static void OverlayCheck(Dashboard ui,string dir) {
        var feed=new LiveFeed();
        int pid=Process.GetCurrentProcess().Id;
        feed.Header("Application,ProcessID,SwapChainAddress,msBetweenPresents",pid);
        feed.Add("other,"+(pid+1)+",0,10000");
        using(var waiting=new Overlay(pid,feed)) {
            waiting.Foreground=()=>ui.Handle;
            waiting.RefreshStrip();Assert(!waiting.Visible,"No-frame overlay");
            for(int i=0;i<3;i++)feed.Add("game,"+pid+",side,20");
            waiting.RefreshStrip();Assert(!waiting.Visible,"Transient frames triggered overlay");
        }
        feed.Add("game,"+pid+",side,3000");
        var list=new System.Collections.Generic.List<double>();
        for(int i=0;i<2037;i++) {
            double ms=i%650==0?55:i%84==0?26:16.5+0.7*Math.Sin(i*0.51);
            list.Add(ms);
            feed.Add("game,name,"+pid+",main,"+ms.ToString("R",System.Globalization.CultureInfo.InvariantCulture));
        }
        var v=feed.Snapshot();
        var stats=new Stats(list);
        Assert(v.Count==2037 && Math.Abs(stats.One-v.One)<1e-6 && Math.Abs(stats.Tenth-v.Tenth)<1e-6,"Live lows differ");
        Assert(Math.Abs(v.Series.Average()-v.Mean)<1e-7 && v.Series.Length>1,"Live frame time and graph samples");
        using(var o=new Overlay(pid,feed)) {
            var old=GetForegroundWindow();
            o.Foreground=()=>ui.Handle;
            o.RefreshStrip();Pump(80);
            Assert(o.Width==(int)Math.Round(524*o.DeviceDpi/96.0),"Compact strip width");
            Console.WriteLine("Visible="+o.Visible+" old="+old+" current="+GetForegroundWindow()+" own="+o.Handle+" UI="+ui.Handle+" position="+o.Location); Assert(o.Visible && GetForegroundWindow()==old,"Overlay stole focus");
            Assert(!o.Region.IsVisible(0,0) && o.Region.IsVisible(o.Width/2,o.Height/2),"Rounded clip");
            var screen=Screen.FromHandle(ui.Handle).Bounds;
            var origin=ui.PointToScreen(Point.Empty);
            Assert(o.Left==Math.Max(origin.X,screen.Left)+o.MarginPixels && o.Top==Math.Max(origin.Y,screen.Top)+o.MarginPixels,"Overlay margin");
            Assert((GetWindowLongPtr(o.Handle,-20).ToInt64()&0x080800A0)==0x080800A0,"Window style flags");
            Assert(SendMessage(o.Handle,0x84,IntPtr.Zero,IntPtr.Zero).ToInt64()==-1,"Hit test");
            Assert(SendMessage(o.Handle,0x21,IntPtr.Zero,IntPtr.Zero).ToInt64()==3,"Mouse activation");
            Alpha(o,Glass.Matte?(byte)255:(byte)227);
            o.Usage=new UsageSampler.Reading(100,100);
            using(var full=new Bitmap(o.Width,o.Height)){
                o.DrawToBitmap(full,new Rectangle(0,0,full.Width,full.Height));
                full.Save(Path.Combine(dir,"strip-max.png"));
            }
            o.Usage=new UsageSampler.Reading(28,97);
            using(var b=new Bitmap(o.Width,o.Height)){o.DrawToBitmap(b,new Rectangle(0,0,b.Width,b.Height));
                using(var g=Graphics.FromImage(b)) {
                    g.CompositingMode=System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                    g.ExcludeClip(o.Region);
                    g.FillRectangle(Brushes.Transparent,0,0,b.Width,b.Height);
                }
                b.Save(Path.Combine(dir,Glass.Matte?"strip-matte.png":"strip.png"));}
            o.Foreground=()=>IntPtr.Zero;o.RefreshStrip();Assert(!o.Visible,"Still visible after focus change");
            o.Foreground=()=>ui.Handle;o.RefreshStrip();Assert(o.Visible,"Missing on return");
            o.Toggle();Assert(!o.Visible,"Toggle off");o.Toggle();Assert(o.Visible,"Toggle on");
            Pump(2700);o.RefreshStrip();Assert(!o.Visible,"Stale frames left overlay on screen");
            feed.Add("game,"+pid+",main,17");o.RefreshStrip();Assert(o.Visible,"Overlay did not recover after presentation resumed");
            using(var dialog=new Form{ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=ui.Location,Size=ui.Size}) {
                dialog.Show(ui);o.Foreground=()=>dialog.Handle;o.RefreshStrip();Assert(!o.Visible,"Overlay on owned window");
                dialog.Close();
            }
        }
        Console.WriteLine("Overlay metrics, hit test, no activation, window styles and visibility verified.");
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr handle,uint flag);
    // DrawToBitmap uses WM_PRINT. This test checks the pixels DWM actually presented.
    static void Desktop(string dir) {
        using(var backdrop=new Form{FormBorderStyle=FormBorderStyle.None,ShowInTaskbar=false,
                StartPosition=FormStartPosition.Manual,BackColor=Color.Teal})
        using(var ui=new Dashboard(new SignInSetting("test.exe",()=>null,v=>{}))) {
            ui.Foreground=()=>IntPtr.Zero;
            var area=Screen.PrimaryScreen.WorkingArea;
            ui.StartPosition=FormStartPosition.Manual;
            ui.Location=new Point(area.Left+64,area.Top+64);
            backdrop.Bounds=new Rectangle(area.Left+20,area.Top+20,Math.Min(area.Width-40,ui.Width+160),
                Math.Min(area.Height-40,ui.Height+160));
            bool warm=false,split=false;
            backdrop.Paint+=(s,e)=>{
                var rect=backdrop.ClientRectangle;
                if(split) {
                    e.Graphics.Clear(Color.FromArgb(0,200,225));
                    int edge=ui.Bottom-backdrop.Top-(int)Math.Round(40*ui.DeviceDpi/96.0);
                    e.Graphics.FillRectangle(Brushes.Black,0,edge,rect.Width,rect.Height-edge);
                    return;
                }
                using(var brush=new System.Drawing.Drawing2D.LinearGradientBrush(rect,
                    warm?Color.OrangeRed:Color.Turquoise,warm?Color.Gold:Color.RoyalBlue,35f))
                    e.Graphics.FillRectangle(brush,rect);
                using(var pen=new Pen(Color.FromArgb(95,Color.White),4))
                    for(int x=0;x<rect.Width;x+=16)e.Graphics.DrawLine(pen,x,0,x,rect.Height);
            };
            backdrop.TopMost=ui.TopMost=true;
            backdrop.Show();ui.Show();ui.Activate();Pump(550);
            var original=ui.Location;
            int Difference(Color a,Color b)=>Math.Abs(a.R-b.R)+Math.Abs(a.G-b.G)+Math.Abs(a.B-b.B);
            Color Shot(string name) {
                Pump(300);
                if(!backdrop.Bounds.Contains(ui.Bounds) ||
                    GetAncestor(WindowFromPoint(ui.PointToScreen(new Point(15,65))),2)!=ui.Handle)
                    throw new InvalidOperationException("Test window must be in front of the test backdrop.");
                using(var b=new Bitmap(ui.Width,ui.Height)) {
                    using(var g=Graphics.FromImage(b))g.CopyFromScreen(ui.Location,Point.Empty,b.Size);
                    b.Save(Path.Combine(dir,"desktop-"+name+".png"));
                    if(split) {
                        int worst=0,row=0;
                        for(int y=ui.Height-47*ui.DeviceDpi/96;y<ui.Height-3;y++) {
                            int diff=Difference(b.GetPixel(ui.Width/2,y),b.GetPixel(ui.Width/2,y-1));
                            if(diff>worst){worst=diff;row=y;}
                        }
                        Console.WriteLine("Footer max RGB step "+worst+" at row "+row);
                        Assert(worst<=12,"Visible horizontal blur seam in the status area");
                    }
                    using(var expected=new Bitmap(backdrop.Width,backdrop.Height)) {
                        backdrop.DrawToBitmap(expected,backdrop.ClientRectangle);
                        int radius=(int)Math.Round(Glass.PanelRadius*ui.DeviceDpi/96f);
                        var outside=new int[4];
                        for(int corner=0;corner<4;corner++)
                        for(int row=0;row<radius;row++)
                        for(int col=0;col<radius;col++) {
                            double dx=radius-col-.5,dy=radius-row-.5;
                            if(dx*dx+dy*dy<=(radius+1)*(radius+1))continue;
                            int x=(corner&1)==0 ? col : b.Width-col-1;
                            int y=(corner&2)==0 ? row : b.Height-row-1;
                            var originalPixel=expected.GetPixel(ui.Left-backdrop.Left+x,ui.Top-backdrop.Top+y);
                            if(Difference(originalPixel,b.GetPixel(x,y))>6)outside[corner]++;
                        }
                        Console.WriteLine(name+" altered outside corners "+string.Join(",",outside));
                        Assert(outside.All(count=>count==0),name+" drew beyond the rounded window");
                    }
                    foreach(var input in ui.Controls.OfType<NumericUpDown>()) {
                        int y=input.Top+input.Height/2;
                        Assert(Difference(b.GetPixel(input.Left+4,y),b.GetPixel(input.Right-5,y))<32,
                            "Gap in "+input.AccessibleName);
                    }
                    // The area between the label and the toggle is clear glass.
                    foreach(var toggle in ui.Controls.OfType<clearlyFPS.Switch>()) {
                        int y=toggle.Top+toggle.Height/2;
                        Assert(Difference(b.GetPixel(toggle.Right-53,y),b.GetPixel(toggle.Left-3,y))<65,
                            "Dirty paint behind "+toggle.AccessibleName);
                    }
                    return b.GetPixel(15,ui.Height/2);
                }
            }
            var a=Shot("fancy");
            split=true;backdrop.Refresh();Shot("split");split=false;
            warm=true;backdrop.Refresh();
            var b=Shot("warm");
            Console.WriteLine("Backdrop "+ui.HasBackdrop+" opacity "+ui.Opacity+" cold "+a+" warm "+b);
            Assert(Difference(a,b)>18,"Fancy background remained opaque");
            Theme(ui,true);var flat=Shot("matte");
            warm=false;backdrop.Refresh();
            Assert(Difference(flat,Shot("matte-cool"))<5,"Matte leaked the desktop");
            warm=true;backdrop.Refresh();
            Theme(ui,false);
            ui.Location=new Point(original.X+20,original.Y+15);
            Field<RadioButton>(ui,"timed").PerformClick();
            ui.Invalidate(true);ui.Update();
            var moved=Shot("moved");
            ClickChrome(ui,"Minimize to taskbar");Pump(200);
            Assert(ui.Visible && ui.ShowInTaskbar && ui.WindowState==FormWindowState.Minimized,"Taskbar minimize failed");
            ui.RestoreWindow();Pump(200);
            ClickChrome(ui,"Close to tray");Pump(100);
            Assert(!ui.Visible && !ui.IsDisposed && Field<NotifyIcon>(ui,"tray").Visible,"Close to tray failed");
            warm=false;backdrop.Refresh();
            ui.RestoreWindow();Pump(250);
            Assert(Difference(moved,Shot("restored"))>18,"Missing transparency on tray restore");
            Console.WriteLine("Desktop paint, field coverage, dynamic background, opaque Matte and tray restore passed.");
            ExitFromTray(ui);
        }
    }
    static void ImportChecks(string dir,string[] files,bool automatic=false) {
        var output=Directory.CreateDirectory(Path.Combine(dir,"imports")).FullName;
        foreach(var path in files) {
            var r=LogImport.Read(new[]{path},output);
            Assert(r.Data.Time.Sum(t=>t.S.Count)==r.Presents.Count,"Dropped samples from breakdown");
            Console.WriteLine(r.Game+" "+r.Span+" "+r.Presents.Row("Session")+" matched "+r.Data.Matched);
            if(r.Data.Draw!=null)foreach(var row in r.Data.Draw)Console.WriteLine(row.S.Row(row.Name));
        }
        string csv=Path.Combine(output,"frames.csv"),log=Path.Combine(output,"draws.log");
        File.WriteAllLines(csv,new[]{"Application,ProcessID,SwapChainAddress,TimeInSeconds,msBetweenPresents,DrawsPerFrame"}
            .Concat(Enumerable.Range(1,2000).Select(i=>"game,withcomma.exe,3,0x1,"+(i*.01).ToString("0.00",System.Globalization.CultureInfo.InvariantCulture)+",10,"+(i<=1000?3700:10100))));
        File.WriteAllLines(Path.Combine(output,"summary.txt"),new[]{"clearlyFPS / test","2026-12-13 12:00:00 +00:00     Test"});
        string Window(string stamp,int draws)=>stamp+"  INFO leila_gpu::host: times between presents over 1000 frames: shortest 10.0 ms, median 10.0, 95th percentile 10.0, 99th 10.0, longest 10.0\r\n"+
            stamp+"  INFO leila_gpu::host: interval 1% low: 100.000 fps over 1000 frames\r\n"+
            stamp+"  INFO leila_gpu::host: 100.0 fps, 10 ms/frame, "+draws+" draws/frame;";
        File.WriteAllLines(log,new[]{Window("2026-12-13T12:00:10Z",3000),Window("2026-12-13T12:00:20Z",5000)});
        var raw=LogImport.Read(new[]{csv},output);
        Assert(AutoPair.TryFind(raw,output)==null,"Unexpected automatic linking to an unrelated game");
        Assert(raw.Game=="game,withcomma.exe" && raw.Data.Draw[4].S.Count==1000 && raw.Data.Draw[1].S.Tenth==100 && raw.Data.Draw[5].S.Count==2000,"Draw aggregation");
        var joined=LogImport.Read(new[]{csv,log},output);
        Assert(joined.Data.Linked && joined.Data.Matched==2000 && joined.Data.Draw[2].S.Count==1000 && joined.Data.Draw[4].S.Count==0,"Timestamp match");
        var liveFolder=Directory.CreateDirectory(Path.Combine(output,"recording")).FullName;
        string automaticLog=Path.Combine(output,"game-synthetic.log");
        File.WriteAllLines(Path.Combine(liveFolder,"frames.csv"),File.ReadAllLines(csv).Select(line=>line.Substring(0,line.LastIndexOf(',')).Replace("game,withcomma.exe","leila.exe")));
        File.WriteAllText(automaticLog,File.ReadAllText(log).Replace("leila_gpu::host:","leila_gpu::host\u001b[0m:"));
        var completed=Reports.Save(liveFolder,"leila.exe",3,new DateTime(2026,12,13,12,0,0,DateTimeKind.Utc).ToLocalTime(),"Test capture","");
        var auto=AutoPair.TryFind(completed,output,new[]{output});
        Assert(auto!=null && auto.Data.Matched==2000 && auto.Presents.Values.SequenceEqual(completed.Presents.Values)
            && auto.Note.Contains("Precise UTC"),"Automatic lookup after a new recording");
        string Pack(string name,string stamp,bool duplicate=false,bool missing=false) {
            string path=Path.Combine(output,name+".zip");
            using(var dest=File.Create(path))
            using(var zip=new ZipArchive(dest,ZipArchiveMode.Create)) {
                void Entry(string key,string text) {
                    using(var w=new StreamWriter(zip.CreateEntry(key).Open()))w.Write(text);
                }
                Entry("capture/FRAMES.CSV",File.ReadAllText(csv));
                Entry("capture/focus.csv","OutOfFocusStartSeconds,OutOfFocusEndSeconds\n2,4\n");
                Entry("capture/summary.txt","clearlyFPS / test\n2026-12-13 12:00:00 +00:00     Test\nCapture start UTC    2026-12-13T12:00:00.0000000Z");
                Entry("capture/usage.csv","StartSeconds,EndSeconds,"+Utilization.Columns+"\n0,10,20,70,30,90\n10,20,60,90,80,99\n");
                Entry("capture/engine.log","other diagnostics");
                Entry("other/notes.txt","no data");
                Entry("../outside.bin","ignore this");
                if(!missing)Entry("nested/game.log",stamp);
                if(duplicate)Entry("extra/game.log",stamp);
            }
            return path;
        }
        var archive=LogImport.Read(new[]{Pack("valid",File.ReadAllText(log))},output);
        Assert(auto.ShaderSource==automaticLog && archive.ShaderMember=="nested/game.log" &&
            ShaderReport.Read(archive.ShaderSource,archive.ShaderMember).Game.Recognized,"Lost matched shader log");
        Assert(Math.Abs(archive.Data.Usage.Mean(0)-40)<.01 && Math.Abs(archive.Data.Draw[2].Usage.Mean(0)-60)<.01 &&
            Math.Abs(archive.Data.Draw[1].Usage.Mean(1)-70)<.01 && archive.Data.Usage.Peak[2]==80 && archive.Data.Usage.Peak[3]==99,"ZIP usage alignment");
        Assert(archive.GameplayView?.Presents.Count==1800 && archive.GameplayView.BackgroundMs==2000,"ZIP focus exclusion");
        File.Copy(Path.Combine(archive.Folder,"time-ranges.png"),Path.Combine(dir,"usage-time.png"),true);
        File.Copy(Path.Combine(archive.Folder,"draw-ranges.png"),Path.Combine(dir,"usage-draws.png"),true);
        Assert(archive.Presents.Values.SequenceEqual(raw.Presents.Values) && archive.Data.Matched==2000 &&
            archive.Data.Time[0].MeanDraws==3000 && archive.Data.Time[5].MeanDraws==5000 &&
            archive.Note.Contains("Precise UTC") && !File.Exists(Path.Combine(output,"outside.bin")),"ZIP statistics or time anchor");
        foreach(string image in new[]{"draw-ranges.png","time-ranges.png","results.png"})
            using(var page=Image.FromFile(Path.Combine(archive.Folder,image)))
                Assert(page.Width==4200 && page.Height==2400 && Math.Abs(page.HorizontalResolution-300)<.1,"ZIP export");
        foreach(string bad in new[]{Pack("duplicate",File.ReadAllText(log),true),Pack("missing","",false,true),
                Pack("wrong",File.ReadAllText(log).Replace("2026-12-13","2026-12-12")),
                Pack("wrong-rate",File.ReadAllText(log).Replace("1000 frames","500 frames").Replace("100.0 fps","50.0 fps"))}) {
            try{LogImport.Read(new[]{bad},output);throw new Exception("Invalid pairing accepted "+bad);}catch(InvalidDataException){}
        }
        Console.WriteLine("Paired ZIP reports, precise anchor, nested paths, conflicting logs and mismatches checked.");
        if(automatic) {
            string local=Directory.CreateDirectory(Path.Combine(Capture.Root,"original")).FullName;
            foreach(var name in new[]{"frames.csv","summary.txt","usage.csv","focus.csv"}) {
                var src=Path.Combine(Path.GetDirectoryName(files[0]),name);
                if(File.Exists(src))File.Copy(src,Path.Combine(local,name),true);
            }
            if(files.Length>1 && Path.GetFileName(Path.GetDirectoryName(files[1]))=="logs")
                File.WriteAllText(Path.Combine(Capture.Home,"games.txt"),Path.Combine(
                    Path.GetDirectoryName(Path.GetDirectoryName(files[1])),"engine","leila.exe"));
        }
        var win=LogImport.Read(new[]{log},output);
        Assert(win.Data.Summary && win.Presents.One==100 && win.Presents.Tenth==0 && win.Data.Draw[5].S.Count==2000,"Window summaries");
        File.WriteAllText(log,Window("2026-12-12T12:00:10Z",4000));
        try{LogImport.Read(new[]{csv,log},output);throw new Exception("Unrelated log accepted");}catch(InvalidDataException){}
        File.WriteAllText(log,Window("2026-12-13T12:00:10Z",3000).Replace("interval 1%","benchmark sorted us: ["+string.Join(", ",Enumerable.Repeat("10000",1000))+"]\r\ninterval 1%"));
        var sorted=LogImport.Read(new[]{log},output);
        Assert(!sorted.Data.Summary && sorted.Presents.Tenth==100,"Full sorted timings");
        using(var ui=new Dashboard(new SignInSetting("test",()=>null,v=>{}))) {
            ui.Foreground=()=>IntPtr.Zero;ui.ShowInTaskbar=false;
            ui.StartPosition=FormStartPosition.Manual;ui.Location=new Point(-15000,-15000);
            ui.ReportPrepared+=p=>{p.StartPosition=FormStartPosition.Manual;p.Location=ui.Location;p.ShowInTaskbar=false;};
            ui.Show();Pump(100);
            void WaitFor(Func<bool> check) {
                var watch=Stopwatch.StartNew();
                while(!check() && watch.ElapsedMilliseconds<12000)Pump(50);
                Assert(check(),"Report UI timeout");
            }
            void Save(Form f,string name) {
                using(var bmp=new Bitmap(f.Width,f.Height)){f.DrawToBitmap(bmp,f.ClientRectangle);bmp.Save(Path.Combine(dir,name+".png"));}
            }
            Save(ui,"setup-import");
            int n=0;
            foreach(var path in files.Take(2).Concat(new[]{csv})) {
                if(path==csv) {
                    File.WriteAllLines(csv,File.ReadAllLines(csv).Select(row=>row.Substring(0,row.LastIndexOf(','))));
                    ui.ChooseDrawLog=owner=>log;
                }
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                ui.ChooseLogs=owner=>new[]{path};ClickChrome(ui,"Import log");
                WaitFor(()=>Field<Form>(ui,"report")?.Visible==true && !Field<bool>(ui,"choosing"));
                var f=Field<Form>(ui,"report");
                string initial=Field<string>(ui,"last");
                if(automatic && path==files[0])
                    Assert(File.ReadAllText(Path.Combine(initial,"breakdown.csv")).Contains("Draws/frame"),
                        "First overview did not use the game log");
                var detail=f.Controls.OfType<Button>().Single(b=>b.Text=="Detailed frame rate data");
                var copy=f.Controls.OfType<Button>().Single(b=>b.Text=="Copy image");
                Assert(!f.Controls.Cast<Control>().Any(c=>c!=copy && c.Visible && c.Bounds.IntersectsWith(copy.Bounds)),"Copy button obstructed");
                Save(f,"overview"+n);
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                detail.PerformClick();WaitFor(()=>detail.Enabled && detail.Text=="Session overview");
                if(automatic && path!=csv) {
                    Assert(f.Controls.OfType<Label>().Any(l=>l.Text=="Matched capture"),"No automatic match for "+path);
                    string paired=Field<string>(ui,"last");
                    Assert(File.Exists(Path.Combine(paired,"draw-ranges.png")) && File.Exists(Path.Combine(paired,"time-ranges.png")),"Matched PNGs missing");
                    string folder=Path.GetFileName(paired)=="gameplay"?Path.GetDirectoryName(paired):paired;
                    Console.WriteLine(Path.GetFileName(path)+" paired. "+File.ReadLines(Path.Combine(folder,"summary.txt")).First(l=>l.Contains("Draw coverage")));
                }
                Save(f,"detail"+n);
                bool copied=false;
                ui.CopyReport=image=>copied=image.Width==4200 && image.Height==2400 && Math.Abs(image.HorizontalResolution-300)<.1;
                copy.PerformClick();Assert(copied,"Detailed copy failed");
                string export=Path.Combine(dir,"detail-export"+n+".png");
                ui.ChooseImagePath=(owner,file)=>export;
                ClickChrome(f,"Save image…");
                using(var saved=Image.FromFile(export))
                    Assert(saved.Width==4200 && saved.Height==2400 && Math.Abs(saved.HorizontalResolution-300)<.1,"Detailed save failed");
                if(path==csv) {
                    SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                    ClickChrome(f,"Link draw log");
                    WaitFor(()=>detail.Enabled && f.Controls.OfType<Button>().Any(b=>b.Visible && b.Text=="Time ranges"));
                    Assert(File.ReadAllText(Path.Combine(Field<string>(ui,"last"),"breakdown.csv")).Contains("Draws/frame"),"Linked breakdown missing");
                }
                if(f.Controls.OfType<Button>().Any(b=>b.Visible && b.Text=="Time ranges")) {
                    SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                    ClickChrome(f,"Time ranges");WaitFor(()=>detail.Enabled);
                    Save(f,"time"+n);
                }
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                detail.PerformClick();WaitFor(()=>detail.Enabled && detail.Text=="Detailed frame rate data");
                if(automatic && path==files[0])Assert(Field<string>(ui,"last")==initial,"Changed timeline on return");
                NewTest(f);Pump(100);n++;
            }
            ExitFromTray(ui);
        }
        Console.WriteLine("Import, timestamp matching, details, switching, PNG export and button bounds passed.");
    }
    // Opt-in smoke test. Use the real Framework client and GitHub redirects
    // without staging any files in the user's profile or running the download.
    static void LiveFeed(string version) {
        var read=typeof(UpdateStore).GetMethod("Fetch",BindingFlags.NonPublic|BindingFlags.Static);
        byte[] Fetch(string name,int limit) =>
            ((Task<byte[]>)read.Invoke(null,new object[]{name,limit,CancellationToken.None})).GetAwaiter().GetResult();
        var offer=new UpdateStore().Verify(Fetch("clearlyFPS.manifest",2048));
        Assert(offer.Version==new Version(version),"Unexpected live version "+offer.Version);
        offer.Check(Fetch("clearlyFPS.Core.dll",offer.Size));
        Console.WriteLine("Verified live signed assets for "+offer.Version);
    }
    static void UpdateChecks(string dir,string profile) {
        var cancel=CancellationToken.None;
        var release=Path.GetFullPath(@"release\2.5.0.0");
        var real=new UpdateStore().Verify(File.ReadAllBytes(Path.Combine(release,"clearlyFPS.manifest")));
        real.Check(File.ReadAllBytes(Path.Combine(release,"clearlyFPS.Core.dll")));
        Assert(real.Version==new Version("2.5.0.0") && real.Version<=UpdateStore.Current,"Incorrect starter");
        var current=UpdateStore.Current;
        var future=new Version(current.Major,current.Minor,current.Build+1,0);
        var payload=File.ReadAllBytes(Path.Combine("release",future.ToString(),"clearlyFPS.Core.dll"));
        using(var rsa=new System.Security.Cryptography.RSACryptoServiceProvider(2048)) {
            rsa.PersistKeyInCsp=false;
            byte[] Sign(string version) {
                using(var sha=System.Security.Cryptography.SHA256.Create()) {
                    string header="clearlyFPS/1|"+version+"|"+payload.Length+"|"+BitConverter.ToString(sha.ComputeHash(payload)).Replace("-","");
                    var sig=rsa.SignData(System.Text.Encoding.ASCII.GetBytes(header),System.Security.Cryptography.HashAlgorithmName.SHA256,System.Security.Cryptography.RSASignaturePadding.Pkcs1);
                    return System.Text.Encoding.ASCII.GetBytes(header+"\n"+Convert.ToBase64String(sig));
                }
            }
            byte[] manifest=Sign(future.ToString());int downloads=0,checks=0;
            bool corrupt=false;
            UpdateStore Store(string name)=>new UpdateStore(Path.Combine(profile,name),rsa.ToXmlString(false),(file,limit,token)=>{
                if(file=="clearlyFPS.manifest"){Interlocked.Increment(ref checks);return Task.FromResult(manifest);}
                Interlocked.Increment(ref downloads);
                byte[] bytes=(byte[])payload.Clone();if(corrupt)bytes[100]^=1;
                return Task.FromResult(bytes);
            });
            var test=Store("manual");
            var bad=(byte[])manifest.Clone();bad[19]^=1;
            try {test.Verify(bad);throw new Exception("Accepted tampered manifest");}catch(InvalidDataException){}
            try {new UpdateStore().Verify(manifest);throw new Exception("Accepted wrong signer");}catch(InvalidDataException){}
            corrupt=true;
            try {test.InstallAsync(test.Verify(manifest),cancel).GetAwaiter().GetResult();throw new Exception("Accepted tampered DLL");}catch(InvalidDataException){}
            corrupt=false;
            Assert(test.Load(true,out _)==null,"Invalid core installed");
            downloads=0;
            void Wait(Dashboard d) {
                Pump(120);var sw=Stopwatch.StartNew();
                while(Field<bool>(d,"checking") && sw.ElapsedMilliseconds<8000)Pump(40);
                Assert(!Field<bool>(d,"checking"),"Updater hung after "+checks+" checks and "+downloads+" downloads");
            }
            var signIn=new SignInSetting("test",()=>null,v=>{});
            Dashboard NewWindow(UpdateStore store)=>new Dashboard(signIn){Foreground=()=>IntPtr.Zero,StartPosition=FormStartPosition.Manual,
                Location=new Point(-15000,-15000),ShowInTaskbar=false,UseUpdates=true,store=store};
            int prompts=0;
            using(var d=NewWindow(test)) {
                d.ShowUpdateDialog=box=>{
                    prompts++;
                    box.StartPosition=FormStartPosition.Manual;box.Location=d.Location;box.ShowInTaskbar=false;
                    box.Show();Pump(80);
                    using(var image=new Bitmap(box.Width,box.Height)) {
                        box.DrawToBitmap(image,box.ClientRectangle);
                        image.Save(Path.Combine(dir,prompts==1?"update-choice.png":"update-available.png"));
                    }
                    return DialogResult.No;
                };
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                d.Show();Wait(d);
                Assert(prompts==2 && downloads==0 && checks==1 && test.Load(false,out _)==null,"Manual rejection downloaded an update");
                ExitFromTray(d);
            }
            using(var d=NewWindow(test)) {
                d.ShowUpdateDialog=box=>{prompts++;return DialogResult.Yes;};
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                d.Show();Wait(d);
                Assert(prompts==2 && downloads==0 && checks==2,"Skipped release was reoffered");
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                d.CheckUpdates(true);Wait(d);
                Assert(prompts==3 && downloads==1 && test.Load(true,out var run)==future && run!=null,"Manual approval did not install a usable signed core");
                var check=Field<AutoCheck>(d,"updates");
                SendMessage(check.Handle,0xf5,IntPtr.Zero,IntPtr.Zero);Pump(120);
                Assert(check.Checked,"Auto-update opt-in");
                ExitFromTray(d);
            }
            var automatic=Store("automatic");
            using(var d=NewWindow(automatic)) {
                d.ShowUpdateDialog=box=>{prompts++;return DialogResult.No;};
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                d.Show();Wait(d);
                Assert(prompts==3 && downloads==2 && automatic.Load(true,out _)!=null,"Automatic install or setting persistence");
                var check=Field<AutoCheck>(d,"updates");
                SendMessage(check.Handle,0xf5,IntPtr.Zero,IntPtr.Zero);Pump(120);
                Assert(!check.Checked,"Auto-update opt-out");
                ExitFromTray(d);
            }
            manifest=Sign("2.4.0.0");
            Assert(automatic.CheckAsync(cancel).Result==null,"Downgrade offered");
            string active=Path.Combine(profile,"automatic","active.cfp");
            File.Copy(active,Path.Combine(profile,"automatic","previous.cfp"));
            var broken=File.ReadAllBytes(active);broken[broken.Length-1]^=1;File.WriteAllBytes(active,broken);
            Assert(automatic.Load(true,out _)!=null,"Backup recovery failed");
            Assert(test.Load(true,out _)!=null,"Verified application rejected");
            File.WriteAllBytes(Path.Combine(profile,"manual","active.cfp"),broken);
            Assert(test.Load(true,out _)==null,"Corrupted local package accepted");
            Console.WriteLine("Publisher signature, opt in/out, manual skip, approval, automatic install, rollback and tamper checks passed.");
        }
    }
    static void ShaderChecks(string profile,string dir,string[] paths) {
        string log=Path.Combine(profile,"game-1797220652.log");
        File.WriteAllLines(log,new[]{
            "2026-12-14T03:14:21.000Z INFO leila_gpu::pipeline: shader: translated stage=\"compute\" hash=0123456789abcdef",
            "leila_gpu::shader_replace: shader replaced hash=\"0123456789abcdef\" stage=\"compute\" file=C:\\Private\\0123456789abcdef.compute.dxil size=100",
            "shader: does not translate, its pipelines' draws are dropped stage=\"pixel\" hash=1111111111111111 error=no translation",
            "shader: does not translate, its pipelines' draws are dropped stage=\"pixel\" hash=1111111111111111 error=no translation",
            "shader: does not translate, its replacement is used without a translation stage=compute hash=abcdefabcdefabcd",
            "shader: 29 of the title's 29 compute programs without a DXIL part did not translate",
            "shader replacement skipped on NVIDIA Blackwell hash=\"a000000000000000\"",
            "shader replacement refused: malformed file=C:\\Private\\123456789abcdef0.pixel.dxil",
            "DROPPED skipped shader 1122334455667788",
            "pipeline: left out pipeline=abcd reason=\"driver workaround\"",
            "pipelines: every queued one is made made=8000 skipped_with_blob=7999 shader_cache_hits=100 shader_cache_misses=50",
            "pipeline blobs since the start made_without=6","pipeline blobs since the start made_without=9",
            "times between presents over 10 frames:","12 fps, 80 ms/frame (3.1 ms preparing: copies 0), 3250 draws/frame",
            "times between presents over 30 frames:","16 fps, 60 ms/frame (1.1 ms preparing: copies 0), 50 draws/frame"});
        var data=ShaderReport.Read(log);var s=data.Game;
        Assert(s.Passed==1 && s.Unique("Failed")==1 && s.Known==29 && s.Unique("Skipped")==1 && s.Unique("Excluded pipeline")==1,"Separate passes, failures, skips and PSOs");
        Assert(s.Unique("Fallback")==1 && s.Unique("Skipped replacement")==1 && s.Unique("Refused replacement")==1 && s["blobs_made_without"]==9,"Separate fallback and replacement events");
        Assert(ShaderReport.Metrics(s).Single(k=>k.Key=="Prep mean per frame").Value=="1.6 ms","Frame weighting");
        data.Export(profile);
        var rows=File.ReadAllText(Path.Combine(data.Folder,"shaders.csv"));
        Assert(rows.Contains("123456789abcdef0.pixel.dxil") && !rows.Contains("Private") && rows.Contains("1111111111111111"),"ID or path leak");
        string preload=Path.Combine(profile,"preload-1797220630.log");
        File.WriteAllText(preload,"8000 of 8000, 19 s\npipelines  8000 of 8000 made before the game");
        Assert(ShaderReport.Read(log).Preload?.Elapsed==19,"Missing companion");
        File.WriteAllText(preload,"8000 of 8000, 19 s");
        Assert(ShaderReport.Read(log).Preload==null,"Incomplete preload attached");
        Assert(ShaderReport.Read(preload).Preload?.Complete==false,"Incomplete preload not readable");
        File.WriteAllText(preload,"7777 of 7777, 19 s\npipelines  7777 of 7777 made before the game");
        Assert(ShaderReport.Read(log).Preload==null,"Wrong-size preload attached");
        foreach(string path in paths) {
            var parsed=ShaderReport.Read(path);
            parsed.Export(dir);
            Console.WriteLine(parsed.Folder+"   "+parsed.PairNote);
            for(int i=0;i<Math.Min(2,parsed.Pages);i++) {
                using(var stream=new MemoryStream(parsed.Render(i)))
                using(var img=Image.FromStream(stream))
                using(var small=new Bitmap(img,1008,576)){
                    Assert(img.Width==4200 && img.Height==2400 && Math.Abs(img.HorizontalResolution-300)<.2,"Image dimensions");
                    small.Save(Path.Combine(parsed.Folder,"preview-"+i+".png"),System.Drawing.Imaging.ImageFormat.Png);
                }
            }
        }
        Console.WriteLine("Shader diagnostics tests passed.");
    }
    static void ShaderMenu(string dir,string path) {
        using(var d=new Dashboard(new SignInSetting("test",()=>null,v=>{})){
            StartPosition=FormStartPosition.Manual,Location=new Point(-15000,-15000),ShowInTaskbar=false,Foreground=()=>IntPtr.Zero}) {
            int selected=0,opened=0,copied=0;
            d.PickShaderLog=owner=>{selected++;return path;};
            d.CopyReport=image=>{if(image.Width==4200 && image.Height==2400)copied++;};
            d.ChooseImagePath=(owner,name)=>Path.Combine(dir,name);
            d.DiagnosticPrepared=box=>{
                box.StartPosition=FormStartPosition.Manual;box.Location=d.Location;box.ShowInTaskbar=false;
                box.Shown+=(s,e)=>box.BeginInvoke((Action)(()=>{
                    void Click(string caption)=>box.Controls.OfType<Button>().Single(b=>b.Text==caption).PerformClick();
                    try {
                        using(var bmp=new Bitmap(box.Width,box.Height)) {
                            box.DrawToBitmap(bmp,box.ClientRectangle);
                            bmp.Save(Path.Combine(dir,"developer-"+opened+".png"));
                        }
                        Click("Events");Click("Save image…");Click("Back");Click("Copy image");opened++;
                    } finally {box.Close();}
                }));
            };
            void Press(Form f) {
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                var args=new KeyEventArgs(Keys.Control|Keys.Shift|Keys.F10);
                typeof(Control).GetMethod("OnKeyDown",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(f,new object[]{args});
                var sw=Stopwatch.StartNew();
                while(Field<bool>(d,"choosing") && sw.ElapsedMilliseconds<20000)Pump(40);
                Assert(args.Handled && !Field<bool>(d,"choosing"),"Shortcut failed");
            }
            d.Show();Pump(100);Press(d);
            Assert(opened==1 && selected==1 && copied==1 && File.Exists(Path.Combine(dir,"Leila-events-1.png")),"Dashboard diagnostics or export failed");
            Theme(d,true);
            d.ReportPrepared+=p=>{p.StartPosition=FormStartPosition.Manual;p.Location=d.Location;p.ShowInTaskbar=false;};
            d.Hide();d.ShowReport(LogImport.Read(new[]{path},Capture.Root));Pump(100);
            Press(Field<Form>(d,"report"));
            Assert(selected==1 && opened==2 && copied==2,"Results did not use original game log");
            ExitFromTray(d);
            Console.WriteLine("Diagnostics shortcut, events, page navigation, image copy and save passed in both themes.");
        }
    }
    static void GameplayMenu(string dir,string path) {
        using(var d=new Dashboard(new SignInSetting("test",()=>null,v=>{}))) {
            d.StartPosition=FormStartPosition.Manual;d.Location=new Point(-15000,-15000);
            d.ShowInTaskbar=false;d.Foreground=()=>IntPtr.Zero;
            d.ReportPrepared+=p=>{p.StartPosition=FormStartPosition.Manual;p.Location=d.Location;p.ShowInTaskbar=false;};
            d.Show();Pump(100);d.Hide();
            var raw=LogImport.Read(new[]{path},Capture.Root);
            Assert(raw.GameplayView!=null,"Expected a pause in this test capture");
            d.ShowReport(raw);Pump(150);
            var f=Field<Form>(d,"report");
            string export=Path.Combine(dir,"check-menu-export.png");
            d.ChooseImagePath=(owner,file)=>export;
            void Switch(string action) {
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                var button=f.Controls.OfType<Button>().Single(b=>b.AccessibleName==action);
                button.PerformClick();Pump(50);
                var watch=Stopwatch.StartNew();
                while(!button.Enabled && watch.ElapsedMilliseconds<30000)Pump(40);
                Assert(button.Enabled,"UI timeout "+action);
            }
            void Verify(Result expected,bool detail) {
                Assert(Field<string>(d,"last")==expected.Folder,"Incorrect active folder");
                string name="gameplay-ui"+(detail?"-detail":"")+(expected==raw?"-full":"");
                using(var bmp=new Bitmap(f.Width,f.Height)){f.DrawToBitmap(bmp,f.ClientRectangle);bmp.Save(Path.Combine(dir,name+".png"));}
                Switch("Save image…");
                Assert(File.ReadAllBytes(export).SequenceEqual(detail?DetailPlot.Render(expected,false):File.ReadAllBytes(expected.Graph)),
                    "Wrong export "+name);
            }
            Verify(raw.GameplayView,false);
            Switch("Full session");Verify(raw,false);
            Switch("Gameplay only");Switch("Detailed frame rate data");Verify(raw.GameplayView,true);
            Switch("Full session");Verify(raw,true);
            Switch("Session overview");Verify(raw,false);
            ExitFromTray(d);
            Console.WriteLine("Gameplay and full session controls, overview and detailed exports passed.");
        }
    }
    static void GameplayChecks(string dir,string[] input) {
        var root=Directory.CreateDirectory(Path.Combine(dir,"menus-"+Guid.NewGuid().ToString("N").Substring(0,8))).FullName;
        Console.WriteLine(root);
        Result Test(string name,bool cap,bool low,bool counters=true,bool middle=false,bool draws=false,int quietSeconds=6) {
            string path=Directory.CreateDirectory(Path.Combine(root,name)).FullName;
            using(var w=new StreamWriter(Path.Combine(path,"frames.csv")))
            using(var u=new StreamWriter(Path.Combine(path,"usage.csv"))) {
                w.WriteLine("Application,ProcessID,SwapChainAddress,TimeInSeconds,msBetweenPresents,msBetweenDisplayChange,Dropped"+(draws?",DrawsPerFrame":""));
                u.WriteLine("StartSeconds,EndSeconds,"+Utilization.Columns);
                int elapsed=0;
                for(int j=0;j<Math.Max(24,quietSeconds+8);j++) {
                    bool menu=middle?j>=10 && j<16:j<quietSeconds;
                    if(counters)u.WriteLine(j+","+(j+1)+(low && menu?",5,6,30,32":",53,87,70,90"));
                    for(int k=0;k<50;k++) {
                        int ms=(cap || menu)?20:k%2==0?16:24;
                        if(!cap && !menu && j==18 && k==0)ms+=220;
                        elapsed+=ms;
                        w.WriteLine((draws?"leila.exe":"sample.exe")+",7,A,"+(elapsed/1000.0).ToString(System.Globalization.CultureInfo.InvariantCulture)+","+ms+","+ms+",0"+(draws?(menu?",630":",5000"):""));
                    }
                }
            }
            var data=Telemetry.Sibling(Path.Combine(path,"frames.csv"));
            return Reports.Save(path,draws?"leila.exe":"sample.exe",7,DateTime.Now,"Test","",telemetry:data);
        }
        // Leila counts UI frames in its own FPS windows. The overview should
        // use the log as context while preserving individual PresentMon intervals.
        string fixture=Directory.CreateDirectory(Path.Combine(root,"leila-menu")).FullName;
        string logs=Directory.CreateDirectory(Path.Combine(fixture,"logs")).FullName;
        var stamp=new DateTime(2026,1,1,10,0,0,DateTimeKind.Utc);
        string gameLog=Path.Combine(logs,"game-ui.log");
        string exe=Path.Combine(fixture,"leila.exe");
        string raw=Path.Combine(fixture,"frames.csv");
        using(var frames=new StreamWriter(raw))
        using(var counters=new StreamWriter(Path.Combine(fixture,"usage.csv"))) {
            frames.WriteLine("Application,ProcessID,SwapChainAddress,TimeInSeconds,msBetweenPresents");
            counters.WriteLine("StartSeconds,EndSeconds,"+Utilization.Columns);
            for(int j=0;j<20;j++) {
                bool menu=j>=10 && j<15;
                counters.WriteLine(j+","+(j+1)+(menu?",26,94,35,96":",54,97,65,99"));
                int elapsed=0;
                for(int i=0;i<(menu?125:50);i++) {
                    int ms=menu?(i==124?8:i%2==0?5:11):(i%2==0?16:24);
                    elapsed+=ms;
                    frames.WriteLine("leila.exe,7,A,"+(j+elapsed/1000.0).ToString(System.Globalization.CultureInfo.InvariantCulture)+","+ms);
                }
            }
        }
        void WriteGame(bool high) {
            using(var w=new StreamWriter(gameLog))for(int i=0;i<=20;i++) {
                bool menu=i>10 && i<=15;
                string at=stamp.AddSeconds(i).ToString("O")+" INFO leila_gpu::";
                w.WriteLine(at+"heapfeed::direct: written per frame: "+(menu && !high?90:4300)+" ranges (10 MB)");
                if(i==0 || i%5!=0)continue;
                w.WriteLine(at+"host: times between presents over "+(menu?625:250)+" frames: shortest 4.0 ms, median "+
                    (menu?"8.0, 95th percentile 11.0, 99th 11.0, longest 11.0":"20.0, 95th percentile 24.0, 99th 24.0, longest 24.0"));
                w.WriteLine(at+"host: "+(menu?"125.0 fps, 8 ms/frame, 1050":"50.0 fps, 20 ms/frame, 5400")+" draws/frame; the card about 97% busy");
            }
        }
        Result CaptureWithLog()=>Reports.Save(fixture,"leila.exe",7,stamp.ToLocalTime(),"Test","",precise:true,executable:exe);
        WriteGame(false);
        var linked=CaptureWithLog();
        Assert(linked.Data.Linked && linked.Data.Matched==1375 && linked.Presents.Count==1375 &&
            linked.GameplayView!=null && linked.GameplayView.Presents.Count==750,
            "Automatic overview pairing or GPU-busy Leila menu detection failed");
        Assert(LogImport.Read(new[]{gameLog},root).GameplayView?.Presents.Count==750,"Leila log-only menu detection");
        WriteGame(true);
        Assert(CaptureWithLog().GameplayView==null,"Busy high-update gameplay incorrectly removed");
        File.Copy(gameLog,Path.Combine(logs,"game-duplicate.log"));
        var ambiguous=CaptureWithLog();
        Assert(!ambiguous.Data.Linked && ambiguous.Presents.Count==1375,"Ambiguous automatic match did not fall back");
        var steady=Test("steady",true,true);
        Assert(steady.GameplayView==null,"Capped gameplay lost");
        string focusFile=Path.Combine(steady.Folder,"focus.csv");
        File.WriteAllText(focusFile,"OutOfFocusStartSeconds,OutOfFocusEndSeconds\n0.025,0.075\n8,9\n");
        var refocused=Reports.Save(steady.Folder,"sample.exe",7,DateTime.Now,"Test","");
        Assert(refocused.Presents.Count==1200 && refocused.GameplayView?.Presents.Count==1147 &&
            refocused.GameplayView.Display.Count==1147 && refocused.GameplayView.BackgroundMs==1060,
            "Lost raw frames or included intervals straddling focus changes");
        File.WriteAllText(focusFile,"OutOfFocusStartSeconds,OutOfFocusEndSeconds\n0,25\n");
        var away=Reports.Save(steady.Folder,"sample.exe",7,DateTime.Now,"Test","");
        Assert(away.GameplayView==null && away.Note.Contains("No measurable gameplay"),"All-background fallback");
        // 125 FPS on average, with deliberately uneven pacing. Preserve the
        // same frames with busy counters or when the title is unrelated.
        Result Fast(string name,bool leila,bool busy) {
            string path=Directory.CreateDirectory(Path.Combine(root,name)).FullName;
            string exe=leila?"leila.exe":"other.exe";
            using(var w=new StreamWriter(Path.Combine(path,"frames.csv"))) {
                w.WriteLine("Application,ProcessID,SwapChainAddress,TimeInSeconds,msBetweenPresents");
                int elapsed=0;
                for(int i=0;i<2000;i++) {
                    int ms=i<1000?1:i<1500?(i%2==0?4:12):(i%2==0?16:24);
                    elapsed+=ms;
                    w.WriteLine(exe+",7,A,"+(elapsed/1000.0).ToString(System.Globalization.CultureInfo.InvariantCulture)+","+ms);
                }
            }
            File.WriteAllLines(Path.Combine(path,"usage.csv"),new[]{"StartSeconds,EndSeconds,"+Utilization.Columns,
                busy?"0,5,50,96,55,99":"0,5,24,66,30,70","5,15,50,96,55,99"});
            return Reports.Save(path,exe,7,DateTime.Now,"Fast test","");
        }
        var fast=Fast("fast",true,false);
        Assert(fast.GameplayView!=null && Math.Abs(fast.GameplayView.Presents.Count-500)<=3 &&
            fast.Presents.Count==2000,"Missed burst or uneven fast menu");
        Assert(Fast("fastbusy",true,true).GameplayView==null && Fast("fastother",false,false).GameplayView==null,
            "Removed high load or unrelated game");
        Assert(Test("busy",false,false).GameplayView==null,"Busy capped segment lost");
        Assert(Test("missing",false,false,false).GameplayView==null,"Used frame times alone");
        Assert(Test("brief",false,true,quietSeconds:1).GameplayView==null,"Removed brief cap");
        Assert(Test("long",false,true,quietSeconds:68).GameplayView?.Presents.Count==400,"Long menu hid gameplay baseline");
        Assert(Test("busy-leila",false,false,draws:true).GameplayView==null,"Ignored high GPU load");
        var drawTest=Test("low-draw",false,false,false,true,true);
        Assert(drawTest.GameplayView?.Data.Draw[0].S.Count==0 && drawTest.GameplayView.Data.Draw[5].S.Count==900 &&
               drawTest.Data.Draw[0].S.Count==300,"Draw filter or raw data changed");
        DetailPlot.SaveRanges(drawTest);
        Assert(File.Exists(Path.Combine(drawTest.GameplayView.Folder,"draw-ranges.png")),"Filtered draw export missing");
        var simulated=Test("middle",false,true,true,true);
        var clean=simulated.GameplayView;
        Assert(clean!=null && clean.Presents.Count==900 && clean.Presents.Peak==236 && clean.Display.Count==900 &&
               clean.Data.Time.Sum(t=>t.S.Count)==900 && clean.Data.Usage.Mean(1)>86 && simulated.Presents.Count==1200,
               "Pause boundaries, frame and display stats, CPU/GPU weights or hitches changed");
        Console.WriteLine("Capped and GPU-busy gameplay, missing counters, pause, displayed frames and stutter checks passed.");
        foreach(var path in input) {
            var report=LogImport.Read(new[]{path},root);
            var game=report.GameplayView;
            Console.WriteLine(Path.GetFileName(path)+" "+report.Span+" "+report.Presents.Row("Full"));
            if(game==null){Console.WriteLine("No exclusions");continue;}
            Console.WriteLine(game.Folder+" "+game.Span+" "+game.Presents.Row("Estimated"));
            foreach(var pair in new[]{report,game}) {
                Assert(pair.Data.Time.Sum(t=>t.S.Count)==pair.Presents.Count,"Range count mismatch");
                File.WriteAllBytes(Path.Combine(pair.Folder,"time-ranges.png"),DetailPlot.Render(pair,false));
                using(var source=Image.FromFile(pair.Graph))
                using(var preview=new Bitmap(source,1008,576))preview.Save(Path.Combine(pair.Folder,"preview.png"),System.Drawing.Imaging.ImageFormat.Png);
            }
        }
    }
    static void InstanceChecks(string profile) {
        string name=@"Local\clearlyFPS.Test."+Guid.NewGuid().ToString("N");
        var startup=new[]{SignInSetting.Argument};
        Exception failure=null;
        void Launch(string extra="",int count=1) {
            var probes=Enumerable.Range(0,count).Select(i=>Process.Start(new ProcessStartInfo(
                Application.ExecutablePath,"--instance-probe "+name+" "+extra) {
                UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden})).ToArray();
            foreach(var p in probes)using(p)Assert(p.WaitForExit(8000) && p.ExitCode==0,"Duplicate launch opened a second instance");
        }
        void Restored(Form f) {
            var watch=Stopwatch.StartNew();
            while((!f.Visible || f.WindowState!=FormWindowState.Normal) && watch.ElapsedMilliseconds<4000)Pump(30);
            Assert(f.Visible && f.WindowState==FormWindowState.Normal,"Existing window did not restore");
        }
        int starts=0;
        void Start() {
            Program.RunOnce(name,startup,()=>{
                starts++;
                if(starts==1)Launch(count:3); // Before there is even a dashboard handle.
                var ui=Program.CreateDashboard(startup,new SignInSetting("test",()=>null,v=>{}));
                ui.Foreground=()=>IntPtr.Zero;ui.ShowInTaskbar=false;
                ui.StartPosition=FormStartPosition.Manual;ui.Location=new Point(-15000,-15000);
                ui.ReportPrepared+=p=>{p.StartPosition=FormStartPosition.Manual;p.Location=ui.Location;p.ShowInTaskbar=false;};
                ui.Shown+=(s,e)=>ui.BeginInvoke((Action)(()=>{
                    try {
                        if(starts==2){Assert(!ui.Visible,"Unexpected restore on restart");return;}
                        Restored(ui);
                        var tray=Field<NotifyIcon>(ui,"tray");
                        ui.Close();Pump(100);
                        Launch("--startup");Pump(250);
                        Assert(!ui.Visible && tray.Visible,"Duplicate sign-in woke dashboard");
                        Launch();Restored(ui);
                        ui.WindowState=FormWindowState.Minimized;Pump(100);
                        Launch();Restored(ui);
                        ui.Hide();
                        var empty=new Stats(new System.Collections.Generic.List<double>());
                        ui.ShowReport(new Result{Folder=profile,Data=new Analysis(),Presents=empty,Display=empty,Note="Test"});
                        var results=Field<Form>(ui,"report");
                        results.Close();Pump(100);
                        Assert(!results.Visible,"Report was not hidden");
                        Launch();Restored(results);
                        Assert(!ui.Visible && Field<NotifyIcon>(ui,"tray")==tray && tray.Visible,"Replaced dashboard or tray icon");
                    } catch(Exception ex){failure=ex;}
                    finally {Field<ContextMenuStrip>(ui,"menu").Items.Cast<ToolStripItem>().Single(i=>i.Text=="Exit clearlyFPS").PerformClick();}
                }));
                return ui;
            });
            if(failure!=null)throw failure;
        }
        Start();Start();
        Assert(starts==2,"Instance gate did not release on exit");
        Console.WriteLine("Concurrent launches, quiet sign-in, tray, minimized dashboard, results and clean restart passed.");
    }
    static void UsageChecks(string dir,string[] files) {
        var engines=new GpuEngines(7);
        string a="_luid_0x00000000_0x00013ebf_phys_0_eng_";
        engines.Add("pid_7"+a+"0_engtype_3D",0);
        engines.Add("pid_7"+a+"2_engtype_Compute 0",3);
        Assert(engines.Read()==3 && engines.GraphicsSilent && engines.Adapter==a.Substring(0,a.Length-4),"Silent clock detection");
        engines.Add("pid_17"+a+"0_engtype_3D",8);
        Assert(engines.Read()==8 && !engines.GraphicsSilent,"Other process has a working 3D counter");
        var root=Directory.CreateDirectory(Path.Combine(dir,"usage-"+Guid.NewGuid().ToString("N").Substring(0,8))).FullName;
        var windows=Enumerable.Range(0,6).Select(i=>new Telemetry.BusyWindow{From=i*5,To=i*5+4,Percent=90+i,Draws=4200}).ToList();
        Telemetry Sample(string values)=>Telemetry.Read(new StringReader("StartSeconds,EndSeconds,"+Utilization.Columns+"\n0,30,"+values));
        var working=Sample("52,89,64,92");
        Assert(working.WithQueueEstimate(windows)==working,"Replaced healthy data");
        var bad=Sample("52,3,64,4");
        Assert(bad.WithQueueEstimate(windows.Take(3).ToList())==bad,"Insufficient evidence");
        var derived=bad.WithQueueEstimate(windows);
        Assert(derived.Overall.QueueBusy && derived.Overall.Mean(1)==92.5 && derived.Overall.Mean(3)<0 &&
               derived.Window(4,5).Mean(1)<0 && derived.Overall.Mean(0)==52 && bad.Overall.Mean(1)==3,"Queue fallback lost CPU, filled gaps or changed source");
        var hw=new Telemetry();
        long end=30*Stopwatch.Frequency;
        hw.Record(new UsageSampler.Reading(64,97,52,-1,0,end,true),0,end);
        hw.Write(root);
        var loaded=Telemetry.Sibling(Path.Combine(root,"frames.csv"));
        Assert(loaded.Overall.Amd && loaded.Overall.Mean(1)<0 && loaded.Overall.Mean(3)==97,"AMD attribution or round trip");
        var match=loaded.WithQueueEstimate(windows);
        Assert(match.Overall.QueueBusy && match.Overall.Mean(3)==97 && match.Overall.Mean(1)==92.5,"Lost adapter measurement");
        Console.WriteLine("GPU counter validation, source attribution, gaps, raw preservation and legacy imports passed.");
        if(files.Length==0)return;
        var report=LogImport.Read(files,root);
        DetailPlot.SaveRanges(report);
        Console.WriteLine(report.Folder);
        foreach(var r in new[]{report,report.GameplayView})if(r!=null) {
            Console.WriteLine(r.Span+" queue="+r.Data.Usage.QueueBusy+" "+r.Data.Usage.Csv);
            using(var source=Image.FromFile(Path.Combine(r.Folder,"draw-ranges.png")))
            using(var preview=new Bitmap(source,1008,576))preview.Save(Path.Combine(r.Folder,"check.png"),System.Drawing.Imaging.ImageFormat.Png);
        }
    }
    [STAThread] static void Main(string[] args) {
        if(args.FirstOrDefault()=="--instance-probe") {
            Program.RunOnce(args[1],args,()=>{Environment.Exit(11);return null;});
            return;
        }
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string dir=Path.GetFullPath(@"tests\out");
        Directory.CreateDirectory(dir);
        var profile=Directory.CreateDirectory(Path.Combine(dir,"profile-"+Guid.NewGuid().ToString("N"))).FullName;
        typeof(Capture).GetField("Home").SetValue(null,profile);
        typeof(Capture).GetField("Root").SetValue(null,Path.Combine(dir,"Captures"));
        if(args.Contains("--instance")) {InstanceChecks(profile);return;}
        if(args.FirstOrDefault()=="--usage") {UsageChecks(dir,args.Skip(1).ToArray());return;}
        if(args.Contains("--focus")) {
            using(var dashboard=new Dashboard(new SignInSetting("test",()=>null,v=>{})))
            using(var sample=Render(14))
            using(var capture=new Capture{Pid=sample.Id}) {
                // Use actual window handles without activating the game or dashboard.
                const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
                var handle=dashboard.Handle;
                typeof(Dashboard).GetField("live",hidden).SetValue(dashboard,capture);
                typeof(Dashboard).GetMethod("SetupTray",hidden).Invoke(dashboard,null);
                dashboard.Foreground=()=>Window(sample);
                Result result=null;Exception error=null;
                capture.ReportReady=(r,e)=>{result=r;error=e;};
                capture.SetMonitor(true);
                var trace=Task.Run(()=>capture.Run());
                try {
                    Assert(SpinWait.SpinUntil(()=>capture.Feed?.Snapshot()?.Count>=8,6000),"Renderer not detected");
                    Field<RadioButton>(dashboard,"timed").Checked=true;
                    Field<RadioButton>(dashboard,"session").Checked=true;
                    SendMessage(handle,0x312,new IntPtr(19),IntPtr.Zero);
                    var stop=Field<ToolStripMenuItem>(dashboard,"stopItem");
                    Assert(stop.Enabled && stop.Text=="End session" && capture.Recording,"Tray stop disabled");
                    Thread.Sleep(1300);
                    dashboard.Foreground=()=>dashboard.Handle;dashboard.CheckForeground();Thread.Sleep(1200);
                    Assert(capture.Feed.Snapshot()==null,"Received background frames");
                    dashboard.Foreground=()=>Window(sample);dashboard.CheckForeground();Thread.Sleep(1800);
                    Assert(capture.Feed.Snapshot()!=null,"Feed did not resume");
                    stop.PerformClick();
                    Assert(!capture.Recording && !stop.Enabled && !sample.HasExited,"Tray stop failed");
                } finally {
                    capture.Stop();trace.GetAwaiter().GetResult();
                    typeof(Dashboard).GetField("live",hidden).SetValue(dashboard,null);
                }
                if(error!=null)throw error;
                var filtered=result.GameplayView;
                Assert(filtered!=null && filtered.BackgroundMs>=1190 && filtered.BackgroundMs<1500 &&
                    result.Presents.Count>filtered.Presents.Count && File.Exists(Path.Combine(result.Folder,"focus.csv")),
                    "Focus timing mismatch");
                Console.WriteLine(result.Folder+" "+filtered.Exclusion);
            }
            return;
        }
        if(args.Contains("--chime")) {
            var wave=RecordingCue.Build();
            Assert(wave.Length==44+2*8640 && BitConverter.ToInt32(wave,24)==24000 &&
                   BitConverter.ToInt32(wave,40)==wave.Length-44,"Unexpected chime format");
            var pcm=Enumerable.Range(0,8640).Select(i=>(int)BitConverter.ToInt16(wave,44+2*i)).ToArray();
            Assert(pcm.First()==0 && pcm.Last()==0 && pcm.Take(2300).Max()>5000 &&
                   pcm.Skip(2600).Max()>5000 && pcm.Max(x=>Math.Abs(x))<12000,"Chime envelope or level");
            File.WriteAllBytes(Path.Combine(dir,"recording-start.wav"),wave);
            Console.WriteLine("360 ms recording chime, peak "+pcm.Max(x=>Math.Abs(x))+" / 32767.");
            return;
        }
        if(args.Contains("--desktop")) {Desktop(dir);return;}
        if(args.FirstOrDefault()=="--shaders"){ShaderChecks(profile,dir,args.Skip(1).ToArray());return;}
        if(args.FirstOrDefault()=="--gameplay"){GameplayChecks(dir,args.Skip(1).ToArray());return;}
        if(args.FirstOrDefault()=="--menu-ui"){GameplayMenu(dir,args[1]);return;}
        if(args.FirstOrDefault()=="--shader-ui"){ShaderMenu(dir,args[1]);return;}
        if(args.Contains("--updates")) {UpdateChecks(dir,profile);return;}
        if(args.FirstOrDefault()=="--feed"){LiveFeed(args[1]);return;}
        if(args.FirstOrDefault()=="--imports" || args.FirstOrDefault()=="--pair") {
            if(args[0]=="--pair")typeof(Capture).GetField("Root").SetValue(null,Path.Combine(profile,"PairTests"));
            ImportChecks(dir,args.Skip(1).ToArray(),args[0]=="--pair");return;
        }
        Assert(!GameTarget.Allowed("EXPLORER") && !GameTarget.Allowed("chrome") && !GameTarget.Allowed("clearlyFPS") &&
            !GameTarget.Allowed("steamwebhelper") && GameTarget.Allowed("Renderer"),"Desktop filter");
        Assert(GameTarget.Match(@"D:\NewGame.exe",true,new[]{"D3D11.dll"}),"Independent borderless title");
        Assert(GameTarget.Match(@"D:\Game.exe",false,new[]{"vulkan-1.dll","SDL2.dll"}),"Windowed Vulkan title");
        Assert(GameTarget.Match(@"D:\Steam\steamapps\common\Test\Game.exe",false,new[]{"D3D12.dll"}),"Windowed game library");
        Assert(!GameTarget.Allowed("wallpaper64") && !GameTarget.Allowed("webwallpaper32") &&
            !GameTarget.Match(@"D:\Steam\steamapps\common\wallpaper_engine\bin\renderer.exe",true,new[]{"D3D11.dll","steam_api64.dll"}),"Wallpaper Engine detected as a game");
        Assert(!GameTarget.Match(@"D:\App.exe",false,new[]{"D3D11.dll"}) &&
            !GameTarget.Match(@"D:\App.exe",true,new[]{"chrome_elf.dll","D3D11.dll","xinput1_4.dll"}) &&
            !GameTarget.Match(@"D:\App.exe",true,new[]{"kernel32.dll"}),"Ordinary desktop app candidate");
        var previous=Directory.CreateDirectory(Path.Combine(profile,"previous")).FullName;
        var migrated=Path.Combine(profile,"migrated");
        File.WriteAllText(Path.Combine(previous,"games.txt"),"example.exe");
        File.WriteAllText(Path.Combine(previous,"theme.txt"),"Matte");
        Program.ImportPreferences(migrated,previous);
        File.WriteAllText(Path.Combine(migrated,"theme.txt"),"Fancy");
        Program.ImportPreferences(migrated,previous);
        Assert(File.ReadAllText(Path.Combine(migrated,"theme.txt"))=="Fancy" && File.ReadAllText(Path.Combine(migrated,"games.txt"))=="example.exe","Profile migration");
        Assert(UsageSampler.CpuPercent(30,100)==70 && UsageSampler.CpuPercent(100,100)==0 &&
            UsageSampler.CpuPercent(0,100)==100 && UsageSampler.CpuPercent(0,0)<0,"CPU calculation");
        var gpu=new GpuEngines(23);
        string Counter(int id,int adapter,int engine,string type="3D") =>
            "pid_"+id+"_luid_0x00000000_0x0000000"+adapter+"_phys_0_eng_"+engine+"_engtype_"+type;
        gpu.Add(Counter(230,1,0),97);
        Assert(gpu.Read()==-1,"Unrelated GPU selected");
        gpu.Add(Counter(23,2,0),53);
        gpu.Add(Counter(3,2,0),8);
        gpu.Add(Counter(23,2,1,"Compute"),42);
        gpu.Add(Counter(23,1,1,"Copy"),70);
        Assert(gpu.Read()==61,"GPU selection or engine aggregation failed");
        gpu.Add(Counter(9,2,1,"Compute"),32);
        Assert(gpu.Read()==74,"Busiest engine");
        gpu.Add(Counter(22,2,1),60);
        Assert(gpu.Read()==100,"GPU percentage bound");
        Assert(gpu.GamePeak==53 && UsageSampler.ProcessPercent(1,16)==6.25 && UsageSampler.ProcessPercent(1,0)==-1,"Process utilization");
        gpu.Clear();Assert(gpu.Read()==-1 && gpu.GamePeak==-1,"Stale GPU sample");
        var times=Enumerable.Repeat(10.0,1000).ToList();
        times[1]=110;var s=new Stats(times);
        Assert(Math.Abs(s.Avg-1000000.0/10100)<0.0001 && s.Median==100 && s.One==50 && s.Tenth==1000.0/110,"Lows incorrect");
        Assert(new Stats(times.Take(99).ToList()).One==0 && new Stats(times.Take(999).ToList()).Tenth==0,"Small samples");
        File.WriteAllLines(Path.Combine(dir,"frames.csv"),new[]{"Application,ProcessID,SwapChainAddress,TimeInSeconds,msBetweenPresents,Dropped,msBetweenDisplayChange","a,1,0x1,1,20,0,21","a,1,0x1,2,20,1,0","a,1,0x2,3,1,0,1","a,1,0x1,61,20,0,19"});
        var report=Reports.Save(dir,"a",1,DateTime.Now,"Test","");
        Assert(report.Presents.Count==3 && report.Display.Count==2 && report.Display.Avg==50 && File.ReadAllLines(Path.Combine(dir,"timeline.csv")).Length==3,"Two chains and dropped frames");
        var plot=new Plot(new System.Collections.Generic.List<double>{500,250,125,125});
        Assert(plot.Points.SequenceEqual(new double[]{2,2,4,8}),"Intervals crossing graph windows");
        Assert(File.Exists(report.Graph),"Graph export");
        Console.WriteLine("Unit checks passed. Source assembly "+typeof(Capture).Assembly.Location);
        string entry=null;
        int writes=0;
        var signIn=new SignInSetting(@"C:\My Apps\clearlyFPS.exe",()=>entry,v=>{writes++;entry=v;});
        using(var start=Program.CreateDashboard(new[]{"--startup"},signIn)) {
            start.Foreground=()=>IntPtr.Zero;
            start.ShowInTaskbar=false;start.StartPosition=FormStartPosition.Manual;start.Location=new Point(-15000,-15000);
            start.Show();Pump(120);
            Assert(!start.Visible && Field<NotifyIcon>(start,"tray").Visible && Field<Capture>(start,"live")==null &&
                Field<Overlay>(start,"strip")==null,"Startup launch must be minimized and idle");
            start.RestoreWindow();Pump(80);
            Assert(start.Visible && start.ClientSize.Width>0 && start.WindowState==FormWindowState.Normal,"Restore after startup");
            start.Close();Pump(50);
            Assert(!start.Visible && !start.IsDisposed,"Native close to tray");
            ExitFromTray(start);
        }
        using(var ui=Program.CreateDashboard(new string[0],signIn)) {
            IntPtr foreground=IntPtr.Zero;
            ui.Foreground=()=>foreground;
            ui.StartPosition=FormStartPosition.Manual;ui.Location=new Point(-15000,-15000);
            ui.ShowInTaskbar=false;ui.Show();Pump(200);
            Console.WriteLine("DWM acrylic layer enabled="+ui.HasBackdrop+" opacity="+ui.Opacity);
            Assert(Field<RadioButton>(ui,"session").Top==Field<RadioButton>(ui,"timed").Top,"Mode controls misaligned");
            Action<string> image=file=>{using(var b=new Bitmap(ui.Width,ui.Height)){ui.DrawToBitmap(b,ui.ClientRectangle.IsEmpty?Rectangle.Empty:new Rectangle(0,0,b.Width,b.Height));b.Save(Path.Combine(dir,file));}};
            ui.ReportPrepared+=p=>{p.StartPosition=FormStartPosition.Manual; p.Location=ui.Location;p.ShowInTaskbar=false;};
            Theme(ui,false);
            var session=Field<RadioButton>(ui,"session");
            var timed=Field<RadioButton>(ui,"timed");
            Assert(session.Checked && !timed.Checked && session.Left<timed.Left && !Field<NumericUpDown>(ui,"duration").Enabled,"Defaults");
            Assert(ui.Text=="clearlyFPS" && ui.Controls.OfType<CheckBox>().Count()==3 && !Field<AutoCheck>(ui,"updates").Checked,"Name or dashboard toggle count");
            Assert(!Field<ContextMenuStrip>(ui,"menu").Items.Cast<ToolStripItem>().Any(i=>i.Text=="Auto overlay"),"Tray toggle");
            image("idle.png");
            ClickChrome(ui,"Minimize to taskbar");Pump(100);
            Assert(ui.Visible && ui.WindowState==FormWindowState.Minimized,"Minimize dashboard");
            ui.RestoreWindow();Pump(80);
            ClickChrome(ui,"Close to tray");Pump(100);
            Assert(!ui.Visible && !ui.IsDisposed && Field<NotifyIcon>(ui,"tray").Visible,"Close dashboard to tray");
            ui.RestoreWindow();Pump(100);
            Assert(ui.Visible && ui.WindowState==FormWindowState.Normal,"Restore dashboard");
            Console.WriteLine("Tray startup, minimize, restore and defaults verified.");
            var startup=Field<CheckBox>(ui,"startup");
            Assert(ui.WindowState==FormWindowState.Normal && !startup.Checked && writes==0,"Startup must be opt-in");
            void ClickStartup(){SendMessage(startup.Handle,0xf5,IntPtr.Zero,IntPtr.Zero);Pump(75);}
            ClickStartup();
            Assert(startup.Checked && entry=="\"C:\\My Apps\\clearlyFPS.exe\" --startup" && writes==1,"Startup command");
            image("startup.png");
            using(var next=new Dashboard(signIn))Assert(Field<CheckBox>(next,"startup").Checked && writes==1,"Startup lost on reopen");
            ClickStartup();
            Assert(!startup.Checked && entry==null && writes==2,"Startup disable");
            entry="unrelated entry";ClickStartup();
            Assert(entry=="unrelated entry" && !startup.Checked && writes==2,"Startup collision");
            entry=null;ClickStartup();ClickStartup();
            Assert(writes==4 && !startup.Checked && !Field<CheckBox>(ui,"display").Checked,"Settings should be independent");
            Console.WriteLine("Opt-in, startup quoting, persistence, disable, conflict and minimized idle launch verified.");
            Theme(ui,true);
            image("matte.png");
            OverlayCheck(ui,dir);
            using(var reopened=new Dashboard(signIn))Assert(Field<RadioButton>(reopened,"matte").Checked,"Theme lost on reopen");
            string mp=Directory.CreateDirectory(Path.Combine(dir,"matte-export")).FullName;
            File.Copy(Path.Combine(dir,"frames.csv"),Path.Combine(mp,"frames.csv"),true);
            var matteReport=Reports.Save(mp,"a",1,DateTime.Now,"Test","");
            Assert(File.Exists(matteReport.Graph) && matteReport.Presents.Avg==report.Presents.Avg,"Changing theme affected stats");
            using(var graphic=Image.FromFile(matteReport.Graph)) Assert(graphic.Width==4200 && graphic.Height==2400 && Math.Abs(graphic.HorizontalResolution-300)<0.05,"Matte report resolution");
            ui.Hide();ui.ShowReport(matteReport);Pump(150);
            var mpopup=Field<Form>(ui,"report");
            using(var shot=new Bitmap(mpopup.Width,mpopup.Height)){mpopup.DrawToBitmap(shot,new Rectangle(0,0,shot.Width,shot.Height));shot.Save(Path.Combine(dir,"matte-popup.png"));}
            ClickChrome(mpopup,"Minimize to taskbar");Pump(100);
            Assert(mpopup.Visible && mpopup.WindowState==FormWindowState.Minimized && !ui.Visible,"Minimize report");
            ui.RestoreWindow();Pump(100);
            ClickChrome(mpopup,"Close to tray");Pump(80);
            Assert(!mpopup.Visible && !ui.Visible && !mpopup.IsDisposed,"Close report to tray");
            ui.RestoreWindow();Pump(100);
            Assert(mpopup.Visible && !ui.Visible && mpopup.WindowState==FormWindowState.Normal,"Restore report from tray");
            NewTest(mpopup);Pump(150);
            Assert(ui.Visible && mpopup.IsDisposed,"New test must return to setup");
            Theme(ui,false);
            Console.WriteLine("Matte, saved theme, both PNG exports and return to Fancy verified.");
            var duration=Field<NumericUpDown>(ui,"duration");
            var increase=ui.Controls.OfType<Button>().Single(c=>c.AccessibleName=="Increase duration");
            timed.PerformClick();
            increase.PerformClick();Assert(duration.Value==61,"Duration stepper");
            Field<RadioButton>(ui,"session").PerformClick();Pump(80);
            Assert(!duration.Enabled && !increase.Enabled && !Field<RadioButton>(ui,"timed").Checked,"Full session controls");
            var display=Field<CheckBox>(ui,"display");
            SendMessage(display.Handle,0xf5,IntPtr.Zero,IntPtr.Zero);Pump(80);
            Assert(display.Checked,"Switch did not turn on");
            image("session.png");
            display.Checked=false;
            Field<RadioButton>(ui,"timed").PerformClick();
            ui.Controls.OfType<Button>().Single(c=>c.AccessibleName=="Decrease duration").PerformClick();
            Assert(duration.Enabled && duration.Value==60,"Timed test controls");
            Console.WriteLine("Mode selector, stepper and switch verified.");
            OverlayCheck(ui,dir);
            ui.Hide();
            ui.ShowReport(report);Pump(200);
            var preview=Field<Form>(ui,"report");
            var save=preview.Controls.OfType<Button>().Single(b=>b.Text=="Save image…");
            string copy=Path.Combine(dir,"export test.png");
            ui.ChooseImagePath=(owner,name)=>null;
            save.PerformClick();
            Assert(preview.Visible,"Cancelled export closed results");
            ui.ChooseImagePath=(owner,name)=>copy;
            save.PerformClick();
            Assert(File.ReadAllBytes(copy).SequenceEqual(File.ReadAllBytes(report.Graph)),"PNG copy differs");
            bool FullReport(Image imageData) => imageData.Width==4200 && imageData.Height==2400 &&
                Math.Abs(imageData.HorizontalResolution-300)<0.05 && Math.Abs(imageData.VerticalResolution-300)<0.05;
            using(var bitmap=Image.FromFile(copy)) {
                Console.WriteLine("Export {0}x{1} at {2:F3} by {3:F3} PPI",bitmap.Width,bitmap.Height,bitmap.HorizontalResolution,bitmap.VerticalResolution);
                Assert(FullReport(bitmap),"Report resolution");
            }
            bool copied=false;
            ui.CopyReport=src=>copied=FullReport(src);
            preview.Controls.OfType<Button>().Single(b=>b.Text=="Copy image").PerformClick();
            Assert(copied,"Full report not supplied to clipboard");
            using(var b=new Bitmap(preview.Width,preview.Height)){preview.DrawToBitmap(b,new Rectangle(0,0,b.Width,b.Height));b.Save(Path.Combine(dir,"save-preview.png"));}
            NewTest(preview);Pump(150);
            Console.WriteLine("Save image button, cancellation and exact PNG copy verified.");
            int cues=0;long cueAt=0;
            ui.RecordingStarted=()=>{
                Interlocked.Exchange(ref cueAt,Stopwatch.GetTimestamp());
                if(Interlocked.Increment(ref cues)==2)throw new InvalidOperationException("Simulated audio failure");
            };
            if(args.Length==0) {
  var b=Field<Button>(ui,"record");
  Field<ComboBox>(ui,"game").Text="clearlyFPS-fake-target.exe";
  SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
  b.PerformClick(); Pump(500); b.PerformClick();Pump(900);
  Console.WriteLine("button "+b.Text+" enabled "+b.Enabled+" state "+Field<Label>(ui,"state").Text+" live "+Field<Capture>(ui,"live"));
  Assert(b.Text=="Start recording" && b.Enabled && cues==0,"Cancel failed or sounded a chime"); return;
}
            var proc=Field<ComboBox>(ui,"game");
            void Key(int number) {
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                SendMessage(ui.Handle,0x312,new IntPtr(number==7?20:19),IntPtr.Zero);
                Pump(90);
            }
            Capture Live()=>Field<Capture>(ui,"live");
            Form Report()=>Field<Form>(ui,"report");
            int Count()=>Directory.Exists(Capture.Root)?Directory.GetDirectories(Capture.Root).Length:0;
            void Until(Func<bool> done,string title,int seconds=10) {
                var t=Stopwatch.StartNew();
                while(!done() && t.Elapsed.TotalSeconds<seconds) Pump(100);
                Assert(done(),title);
            }
            int Workers()=>Process.GetProcessesByName("PresentMon").Count(p=>{try{return p.MainModule.FileName.StartsWith(dir);}catch{return false;}});
            int before=Count();
            Assert(Live()==null && Workers()==0,"Unexpected idle trace");
            string gameList=Path.Combine(profile,"games.txt");
            void Focus(IntPtr window) {foreground=window;ui.CheckForeground();}
            Assert(proc.Text=="Foreground game" && !File.Exists(gameList),"Test requires default target and empty profile");
            Focus(ui.Handle);Pump(800);
            Assert(Live()==null && Workers()==0,"Desktop app started a trace");
            using(var idle=Render(14,"still")) {
                Until(()=>Window(idle)!=IntPtr.Zero,"Idle test window");
                Focus(Window(idle));
                Until(()=>Live()?.ActivePid==idle.Id,"Idle D3D candidate missing",4);
                Pump(1600);
                Assert(Field<Overlay>(ui,"strip")==null && !File.Exists(gameList),"Idle target displayed or remembered");
                Until(()=>Live()==null,"Idle trace did not time out",12);
                Assert(Workers()==0 && Count()==before && !File.Exists(gameList),"Idle trace or files left behind");
                Console.WriteLine("Desktop skipped, idle D3D window remained hidden and its trace expired.");
                Until(()=>idle.HasExited,"Idle app exit");
            }
            using(var first=Render(13,"fresh")) {
                Until(()=>Window(first)!=IntPtr.Zero,"Fresh test window");
                ClickChrome(ui,"Close to tray");Pump(80);
                Focus(Window(first));
                Until(()=>Field<Overlay>(ui,"strip")?.Visible==true,"First run overlay not shown",7);
                Assert(!ui.Visible && Live().ActivePid==first.Id && !Live().Recording && Count()==before &&
                    Workers()==1 && File.Exists(gameList),"Unassisted overlay or automatic learning");
                var activeStrip=Field<Overlay>(ui,"strip");
                Until(()=>activeStrip.Usage.Cpu>=0 && activeStrip.Usage.Gpu>=0,"CPU or GPU unavailable on live renderer",5);
                var actual=activeStrip.Usage;
                Assert(actual.Cpu<=100 && actual.Gpu<=100,"Live usage out of range");
                Console.WriteLine("Live Direct3D overlay sampled CPU "+actual.Cpu+"% GPU "+actual.Gpu+"%");
                using(var snap=new Bitmap(activeStrip.Width,activeStrip.Height)) {
                    activeStrip.DrawToBitmap(snap,new Rectangle(0,0,snap.Width,snap.Height));
                    snap.Save(Path.Combine(dir,"strip-live.png"));
                }
                Focus(ui.Handle);Assert(!Field<Overlay>(ui,"strip").Visible,"Overlay over desktop");
                Focus(Window(first));Until(()=>Field<Overlay>(ui,"strip").Visible,"Overlay missing on refocus");
                Console.WriteLine("New executable recognized from a clean profile without key presses. Overlay followed focus. No recording.");
                Until(()=>Live()==null && first.HasExited,"Automatic overlay lingered on exit",13);
                Assert(!ui.Visible && Workers()==0 && Count()==before,"Auto overlay raised setup or saved logs");
                Focus(IntPtr.Zero);ui.RestoreWindow();Pump(100);
            }
            if(args[0]=="--detect") {ExitFromTray(ui);return;}
            proc.Text="Renderer.exe";
            using(var sample=Render(42)) {
                Pump(500);
                Field<NumericUpDown>(ui,"duration").Value=5;
                Field<NumericUpDown>(ui,"delay").Value=1;
                Key(7);
                Until(()=>Live()?.Feed?.Snapshot()?.Count>50,"No standalone data");
                var feed=Live().Feed;
                Assert(!Live().Recording && Count()==before && Workers()==1 && Field<Overlay>(ui,"strip")!=null,"Standalone mode wrote data");
                Console.WriteLine("F7 alone produced live frames with no log directory.");
                var strip=Field<Overlay>(ui,"strip");
                Theme(ui,true);
                Assert(Live().Feed==feed && Field<Overlay>(ui,"strip")==strip && Workers()==1,"Monitor replaced by theme change");
                Theme(ui,false);
                Assert(Live().Feed==feed && Count()==before,"Theme switch started a capture");
                Assert(cues==0,"Overlay triggered a chime");
                Assert(Live().StartRecording(0,10),"Failed to start countdown");
                Pump(250);Live().StopRecording();Pump(120);
                Assert(cues==0 && Count()==before,"Cancelled countdown triggered a chime or log");
                long start=Stopwatch.GetTimestamp();
                Key(8);Pump(1800);
                Assert(Live().Recording && !ui.Visible && Live().Feed==feed && Workers()==1,"Did not reuse monitor");
                ui.RestoreWindow();Pump(100);
                ClickChrome(ui,"Minimize to taskbar");Pump(100);
                Assert(ui.Visible && ui.WindowState==FormWindowState.Minimized && Live().Recording && Live().Feed==feed,"Minimize interrupted capture");
                ui.RestoreWindow();Pump(100);
                ClickChrome(ui,"Close to tray");Pump(80);
                Assert(!ui.Visible && Live().Recording && Live().Feed==feed && Workers()==1 && Field<Overlay>(ui,"strip")==strip,"Close interrupted capture");
                Until(()=>Report()!=null,"Timed report missing",15);
                var first=Field<string>(ui,"last");
                var samples=File.ReadAllLines(Path.Combine(first,"usage.csv")).Skip(1).ToArray();
                Assert(samples.Length>=3 && samples.Length<=5 && samples.All(x=>x.Split(',').Length==6 || x.Split(',').Length==7) &&
                    samples.Any(x=>x.Split(',').Select((part,i)=>part.Length>0 || (i==3 && x.EndsWith(",AMD"))).All(ok=>ok)),"Missing usage readings");
                Console.WriteLine("Timed recording usage "+samples[0]);
                Assert(File.ReadAllText(Path.Combine(first,"summary.txt")).Contains("Game CPU") && File.ReadAllText(Path.Combine(first,"breakdown.csv")).Contains("GameCpuPct"),"Usage log columns");
                var rows=File.ReadAllLines(Path.Combine(first,"frames.csv"));
                var header=rows[0].Split(',');
                int q=Array.IndexOf(header,"QPCTime"),time=Array.IndexOf(header,"TimeInSeconds");
                var stamps=rows.Skip(1).Select(x=>long.Parse(x.Split(',')[q])).ToArray();
                double Hz=Stopwatch.Frequency;
                var begin=(stamps.First()-start)/Hz;var end=(stamps.Last()-start)/Hz;
                Assert(begin>=1 && begin<1.5 && end>5.6 && end<=6.15 && double.Parse(rows[1].Split(',')[time],System.Globalization.CultureInfo.InvariantCulture)<0.5,"Incorrect recording window");
                Assert(cues==1 && Interlocked.Read(ref cueAt)>=stamps.First(),"Chime missing, repeated or too early");
                Assert(Workers()==1 && !Live().Recording && Live().Feed==feed && feed.Snapshot().Count>stamps.Length,"Monitor interrupted");
                Console.WriteLine("Shared trace with 1 s delay, 5 s benchmark. First and last sample {0:F3} to {1:F3} s. Overlay still running.",begin,end);
                NewTest(Report());Pump(200);
                Field<RadioButton>(ui,"session").Checked=true;
                Field<NumericUpDown>(ui,"delay").Value=0;
                Key(8);Pump(3000);
                var stopItem=Field<ToolStripMenuItem>(ui,"stopItem");
                Assert(stopItem.Enabled && stopItem.Text=="End session","Tray stop unavailable: "+stopItem.Text+" live="+Live()?.Recording+" exited="+sample.HasExited);
                stopItem.PerformClick();
                Until(()=>Report()!=null,"Manual stop while monitoring");
                Assert(Live().Feed==feed && Workers()==1 && Count()==before+2,"Second report interrupted monitor");
                Assert(!sample.HasExited && !stopItem.Enabled,"End session closed the game or remained active");
                Assert(cues==2,"No new cue on shared trace or audio failure interrupted recording");
                Console.WriteLine("Tray End session kept the game and overlay running and made a separate report.");
                NewTest(Report());Pump(150);
                Key(7);Until(()=>Live()==null,"F7 failed to stop idle trace");
                Assert(Workers()==0 && Count()==before+2 && Report()==null,"Extra report or trace after monitor stop");
                Theme(ui,true);
                Field<CheckBox>(ui,"display").Checked=true;
                Key(8);Pump(3200);
                Assert(Live().Recording && Live().Feed==null && Field<Overlay>(ui,"strip")==null,"Hidden recording");
                Key(7);
                Assert(Live()?.Feed!=null && Live().Recording,"F7 did not start a live feed during recording");
                var firstBatch=Stopwatch.StartNew();
                Until(()=>sample.HasExited || Live()?.Feed?.Snapshot()!=null,"No frame batch during recording",7);
                Console.WriteLine("First in-recording monitor batch after {0} ms",firstBatch.ElapsedMilliseconds);
                Assert(!sample.HasExited && Live()?.Recording==true,"Test renderer or recording ended early");
                Assert(Workers()==1,"Monitor should share one worker with the recording");
                if(firstBatch.ElapsedMilliseconds<2500)Pump(2500-(int)firstBatch.ElapsedMilliseconds);
                Key(7);Pump(1100);Assert(Live().Feed==null && Live().Recording,"F7 stopped recording");
                Key(8);Until(()=>Live()==null && Report()!=null,"Manual finish");
                Assert(Workers()==0 && Count()==before+3,"Unexpected workers or extra report");
                string path=Field<string>(ui,"last");
                var hidden=File.ReadAllLines(Path.Combine(path,"usage.csv")).Skip(1).ToArray();
                Assert(hidden.Length>=4 && double.Parse(hidden[0].Split(',')[1],System.Globalization.CultureInfo.InvariantCulture)<3,"Logging depends on visible overlay");
                Assert(File.ReadAllText(Path.Combine(path,"summary.txt")).Contains("Displayed "),"Display data missing");
                Console.WriteLine("F8 alone, F7 on/off, F8 stop. One saved report, displayed metrics, no trace left.");
                NewTest(Report());Pump(250);
                Key(7);Until(()=>Live()?.Feed?.Snapshot()!=null,"No live feed before game exit");
                Until(()=>Live()==null,"Monitor game exit",32);
                Assert(sample.HasExited && Report()==null && Workers()==0 && Count()==before+3,"Standalone game exit created report");
                Assert(cues==3,"Hidden capture, monitor toggle or game exit chime count");
                Console.WriteLine("Game exit from overlay alone left no trace or report.");
            }
            var list=Path.Combine(profile,"games.txt");
            var exe=Path.GetFullPath(@"tests\Renderer.exe");
            Assert(File.ReadAllLines(list).Contains(exe,StringComparer.OrdinalIgnoreCase),"Confirmed game not learned");
            using(var next=new Dashboard(signIn))
                Assert(Field<System.Collections.Generic.HashSet<string>>(next,"known").Contains(exe),"Game list lost on restart");
            proc.Text="Foreground game";
            int earlierPid;
            using(var sample=Render(16,"known")) {
                earlierPid=sample.Id;
                Pump(450);
                ClickChrome(ui,"Close to tray");Pump(100);
                Focus(ui.Handle);Pump(700);
                Assert(Live()==null,"Unrelated target detected");
                Focus(Window(sample));Pump(700);
                Until(()=>Live()?.Feed?.Snapshot()?.Count>20,"Learned game not recognized");
                Assert(!ui.Visible && !Live().Recording && Count()==before+3 && Workers()==1,"Unexpected recording or activation");
                Key(8);Pump(1400);Focus(ui.Handle);Pump(1000);
                Assert(Live().Feed.Snapshot()==null,"Overlay retained background presents");
                Focus(Window(sample));Pump(1400);Key(8);
                Until(()=>Report()!=null,"Full session did not end on F8");
                var gameplayFolder=Field<string>(ui,"last");
                Assert(File.Exists(Path.Combine(gameplayFolder,"..","focus.csv")) &&
                    File.ReadAllText(Path.Combine(gameplayFolder,"summary.txt")).Contains("out of focus"),
                    "Focus event missing from short session");
                Assert(!sample.HasExited && Live().Feed!=null && Count()==before+4,"Manual end interrupted game or overlay");
                NewTest(Report());Pump(100);
                Key(7);Until(()=>Live()==null,"Failed to stop automatic overlay");
                proc.Text="Foreground game";Focus(Window(sample));Pump(850);
                Assert(Live()==null,"Manual off ignored");
                Console.WriteLine("Saved executable recognized, F8 ended session, F7 suppression verified.");
            }
            Focus(IntPtr.Zero);proc.Text="Renderer.exe";
            using(var sample=Render(7)) {
                Pump(450);
                using(var earlier=Process.GetProcessById(earlierPid)) {
                    Assert(Capture.ChooseInstance(new[]{sample,earlier},earlierPid).Id==earlierPid,"Focused instance not preferred");
                    Assert(Capture.ChooseInstance(new[]{earlier,sample},0).Id==sample.Id,"Newest instance not preferred");
                }
                Key(8);
                Until(()=>Live()?.ActivePid==sample.Id && Live().Feed!=null && Live().Recording,"No default overlay on new process",4);
                Console.WriteLine("Overlapping EXEs resolved to focused or newest instance. Default overlay started.");
                Until(()=>Live()==null && Report()!=null,"Game close report missing",16);
                Assert(Count()==before+5 && Workers()==0 && Field<Overlay>(ui,"strip")==null,"Game exit cleanup");
                Assert(cues==5,"Expected one cue for each successful recording");
                Console.WriteLine("Five recording cues verified, with silent monitoring and cancelled delay.");
                Console.WriteLine("Game exit from both modes generated exactly one report and closed the overlay.");
                NewTest(Report());Pump(250);
            }
            ui.RefreshTrayMenu();ui.RefreshTrayMenu();
            var forget=Field<ToolStripMenuItem>(ui,"gamesItem");
            Assert(forget.Enabled && forget.DropDownItems.Count==1,"Remembered games menu");
            forget.DropDownItems[0].PerformClick();ui.RefreshTrayMenu();
            Assert(!forget.Enabled && File.ReadAllLines(list).Length==0,"Forget game");
            Console.WriteLine("Tray game list and removal verified.");
            Theme(ui,false);
            ExitFromTray(ui);
        }
        Console.WriteLine("All integration checks passed.");
    }
}
