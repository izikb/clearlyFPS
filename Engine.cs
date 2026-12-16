using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace clearlyFPS {
internal sealed class Stats {
    public readonly int Count;
    public readonly double Total, Avg, Median, One, Tenth, P95, P99, Peak;
    public Stats(List<LogWindow> rows) {
        Count=rows.Sum(x=>x.Count);
        if(Count==0)return;
        Total=rows.Sum(x=>x.Duration);
        Avg=1000*Count/Total;
        double Typical(Func<LogWindow,double> field) {
            var values=rows.Select(field).OrderBy(x=>x).ToArray();
            return values[0]>0?(values[(values.Length-1)/2]+values[values.Length/2])/2:0;
        }
        double mid=Typical(x=>x.Median);
        Median=mid>0?1000/mid:0;
        One=Typical(x=>x.One);
        Tenth=Typical(x=>x.Tenth);
        P95=Typical(x=>x.P95);P99=Typical(x=>x.P99);Peak=rows.Max(x=>x.Peak);
    }
    public Stats(List<double> ms) {
        Count=ms.Count;
        if (Count==0) return;
        ms.Sort();
        Total=ms.Sum();
        Avg=1000*Count/Total;
        Median=2000/(ms[(Count-1)/2]+ms[Count/2]);
        One=Low(ms,100); Tenth=Low(ms,1000);
        P95=ms[(int)Math.Ceiling(Count*.95)-1];P99=ms[(int)Math.Ceiling(Count*.99)-1];Peak=ms[Count-1];
    }
    static double Low(List<double> ms,int scale) {
        if(ms.Count<scale) return 0;
        int n=(ms.Count+scale-1)/scale;
        double total=0;
        for(int i=ms.Count-n;i<ms.Count;i++) total+=ms[i];
        return 1000*n/total;
    }
    public static string F(double value) => value<=0 ? "—" : value.ToString("0.0",CultureInfo.InvariantCulture);
    public string[] Values => new[]{F(Avg),F(Median),F(One),F(Tenth)};
    public string Row(string name) => string.Format("{0,-12}{1,12}{2,12}{3,12}{4,12}{5,12:N0}",name,F(Avg),F(Median),F(One),F(Tenth),Count);
}
internal sealed class Result {
    public Analysis Data;
    public Stats Presents, Display;
    public string Folder, Game, Note, Frames, GameLog, Executable;
    internal string ShaderSource,ShaderMember;
    internal Result GameplayView;
    internal double ExcludedMs,BackgroundMs;
    internal string Exclusion=>
        BackgroundMs>0 ? string.Format(CultureInfo.InvariantCulture,"{0:0.0} s out of focus + {1:0.0} s estimated menu/idle excluded",BackgroundMs/1000,Math.Max(0,ExcludedMs-BackgroundMs)/1000) :
        (ExcludedMs/1000).ToString("0.0",CultureInfo.InvariantCulture)+" s of estimated menu or idle time excluded";
    public DateTime Started;
    public int Chains;
    public string Graph => Path.Combine(Folder,"results.png");
    public string Span { get { var t=TimeSpan.FromMilliseconds(Presents.Total); return ((int)t.TotalHours).ToString("00")+t.ToString(@"\:mm\:ss\.fff"); } }
}
internal static class Reports {
    sealed class Chain {
        public List<double> ScreenTimes=new List<double>();
        public List<double> App=new List<double>(), Screen=new List<double>();
        public List<double> Times=new List<double>();
        public List<int> Draws;
        public string Name;
        public int Pid;
    }
    static double Number(string s) {
        double x;
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out x) && x>0 && !double.IsInfinity(x) ? x : 0;
    }
    public static Result Save(string folder,string game,int pid,DateTime started,string reason,string note,
        string source=null,List<LogWindow>[] companions=null,bool precise=false,TextReader packed=null,DateTime modified=default,bool automatic=false,Telemetry telemetry=null,string executable=null) {
        var chains=new Dictionary<string,Chain>();
        string file=source??Path.Combine(folder,"frames.csv");
        const string empty="No frames captured. Select the game process that renders the window and keep it visible during capture.";
        if(packed==null && !File.Exists(file)) throw new InvalidDataException(empty);
        int skipped=0;
        using(var r=packed??new StreamReader(file)) {
            var head=(r.ReadLine()??"").Split(',');
            Func<string,int> col=s=>Array.FindIndex(head,h=>h.Trim(' ','"').Equals(s,StringComparison.OrdinalIgnoreCase));
            int app=col("Application"),draws=col("draws_per_frame");
            if(draws<0)draws=col("DrawsPerFrame");
            int process=col("ProcessID"), swap=col("SwapChainAddress"), ms=col("msBetweenPresents"),
                displayed=col("msBetweenDisplayChange"), drop=col("Dropped"),when=col("TimeInSeconds");
            if(head.Length<2) throw new InvalidDataException(empty);
            if(process<0 || swap<0 || ms<0 || when<0) throw new InvalidDataException("Unexpected PresentMon CSV header.");
            var id=pid.ToString();
            string line;
            while((line=r.ReadLine())!=null) {
                var fields=line.Split(',');
                // PresentMon puts the executable name first. Allow commas inside it.
                int offset=fields.Length-head.Length;
                if(offset<0 || (pid!=0 && fields[offset+process]!=id) ||
                    !int.TryParse(fields[offset+process],out int current)) { skipped++; continue; }
                string key=(pid==0?current+"/":"")+fields[offset+swap];
                Chain c;
                if(!chains.TryGetValue(key,out c)) {
                    c=new Chain{Pid=current,Name=app<0?game:app==0?string.Join(",",fields,0,offset+1).Trim('"'):fields[offset+app]};
                    if(draws>=0)c.Draws=new List<int>();
                    chains.Add(key,c);
                }
                double x=Number(fields[offset+ms]);
                if(x>0) {
                    c.App.Add(x); c.Times.Add(Number(fields[offset+when]));
                    if(draws>=0)c.Draws.Add(int.TryParse(fields[offset+draws],out int d) && d>=0?d:-1);
                }
                if(displayed>=0 && (drop<0 || fields[offset+drop]=="0")) {
                    double y=Number(fields[offset+displayed]);
                    if(y>0){c.Screen.Add(y);c.ScreenTimes.Add(Number(fields[offset+when]));}
                }
            }
        }
        var primary=chains.OrderByDescending(c=>c.Value.App.Count).FirstOrDefault();
        var best=primary.Value;
        if(best==null || best.App.Count==0) throw new InvalidDataException(empty);
        bool estimated=packed!=null && started==default;
        if(source!=null || packed!=null) {
            pid=best.Pid;game=best.Name;
            if(estimated)started=modified.AddSeconds(-best.Times.Last());
            if(started==default)started=File.GetLastWriteTime(file).AddMilliseconds(-best.App.Sum());
        }
        if(automatic && !AutoPair.Eligible(game))throw new InvalidDataException("Unrelated capture.");
        LogWindow matchedSource=null;
        List<Telemetry.BusyWindow> busy=null;
        // Use the same verified match for the first overview and the detailed
        // view. Never substitute a different log for an explicit selection.
        bool lookup=companions==null && packed==null && precise && AutoPair.Eligible(game) &&
            best.Draws==null && best.Times.Last()>0 && best.Times.Last()<=31536000;
        try {
            if(lookup)companions=AutoPair.Candidates(started,best.Times.Last(),executable).ToArray();
            if(companions!=null && companions.Length>0) {
                if(AutoPair.Eligible(game))busy=new List<Telemetry.BusyWindow>();
                best.Draws=CaptureArchive.Align(best.Times,ref started,precise,companions,ref note,estimated,automatic||lookup,row=>matchedSource=row,busy);
            }
        } catch(Exception e) when(lookup && (e is IOException || e is InvalidDataException ||
            e is UnauthorizedAccessException || e is ArgumentException || e is FormatException || e is OverflowException)) {
            busy=null;matchedSource=null;
        }
        if(chains.Count>1) note+="\r\nMultiple swap chains detected. Only the busiest is summarized.";
        if(skipped>0) note+="\r\nUnmatched or incomplete CSV rows skipped: "+skipped;
        // Create the timeline before sorting the full interval lists.
        Directory.CreateDirectory(folder);
        telemetry=telemetry??(packed==null?Telemetry.Sibling(file):new Telemetry());
        if(telemetry.Count>0 || telemetry.Away.Count>0)telemetry.Write(folder);
        // Preserve usage.csv verbatim in meaning. Only derived reports may use queue time.
        if(busy!=null)telemetry=telemetry.WithQueueEstimate(busy);
        using(var w=new StreamWriter(Path.Combine(folder,"timeline.csv"),false,Encoding.UTF8)) {
            w.WriteLine("StartSeconds,EndSeconds,PresentIntervals,AverageFPS,MedianFPS,Low1FPS,Low0.1FPS,"+telemetry.Overall.ReportColumns);
            for(int i=0;i<best.App.Count;) {
                int j=i+1;
                double start=Math.Floor(best.Times[i]/60)*60;
                while(j<best.App.Count && best.Times[j]<start+60) j++;
                var s=new Stats(best.App.GetRange(i,j-i));
                w.WriteLine(string.Format(CultureInfo.InvariantCulture,"{0},{1:0.000},{2},{3},{4}",start,best.Times[j-1],j-i,string.Join(",",s.Values.Select(v=>v=="—"?"":v)),telemetry.Window(start,start+60).Csv));
                i=j;
            }
        }
        var plot=new Plot(best.App);
        var analysis=Analysis.Raw(plot,best.App,best.Draws,matchedSource!=null);
        if(telemetry.Count>0)telemetry.Apply(analysis,best.Times,best.App,best.Draws);
        analysis.Write(folder);
        bool classify=telemetry.Count>0 || telemetry.Away.Count>0 || (best.Draws!=null && AutoPair.Eligible(game));
        var result=new Result {Game=game,Folder=folder,Chains=chains.Count,Data=analysis,
            Presents=new Stats(classify?best.App.ToList():best.App),
            Display=new Stats(classify?best.Screen.ToList():best.Screen),Note=note.Trim()};
        result.Frames=packed==null?file:null;
        result.ShaderSource=matchedSource?.Source;
        result.ShaderMember=matchedSource?.Member;
        result.Started=started;
        try {plot.Save(result,started);}
        catch(Exception e) {result.Note=(result.Note+"\r\nGraph could not be saved. "+e.Message).Trim();}
        if(classify)Gameplay.Attach(result,()=>Gameplay.Filter(result,best.Times,best.App,best.Draws,telemetry,best.Screen,best.ScreenTimes,precise?matchedSource?.Heap:null));
        using(var w=new StreamWriter(Path.Combine(folder,"summary.txt"),false,Encoding.UTF8)) {
            w.WriteLine("clearlyFPS     /     "+game+"     PID "+pid);
            w.WriteLine(started.ToString("yyyy-MM-dd HH:mm:ss zzz")+"     "+reason);
            if(precise || (source==null && packed==null))
                w.WriteLine("Capture start UTC    "+started.ToUniversalTime().ToString("O",CultureInfo.InvariantCulture));
            w.WriteLine("Measured present time    "+result.Span);
            w.WriteLine("Swap chain    "+primary.Key+"    ("+chains.Count+" observed)");
            w.WriteLine();
            w.WriteLine("FPS              Average      Median      1% low    0.1% low   Intervals");
            w.WriteLine(result.Presents.Row("Presents"));
            if(result.Display.Count>0) w.WriteLine(result.Display.Row("Displayed"));
            w.WriteLine();
            w.WriteLine("Presents count submissions, which may include generated frames.");
            w.WriteLine("Displayed counts observed display changes when available. Neither row guarantees a real-render FPS count.");
            w.WriteLine("Average = 1000 / mean interval in ms. Median uses the median interval.");
            w.WriteLine("Lows use 1000 / mean of the slowest 1% or 0.1% of intervals, rounded up in count.");
            w.WriteLine("A dash means fewer than 100 or 1,000 intervals respectively. This full session includes menus and stalls.");
            if(result.GameplayView!=null)w.WriteLine("See gameplay for the filtered report. "+result.GameplayView.Exclusion+".");
            w.WriteLine("timeline.csv groups present intervals by end time into one-minute windows.");
            analysis.Usage?.Summary(w);
            if(result.Note.Length>0) w.WriteLine("\r\n"+result.Note);
            w.WriteLine("\r\nclearlyFPS "+typeof(Reports).Assembly.GetName().Version.ToString(3)+"   /   Intel PresentMon 2.6.1");
        }
        return result;
    }
}
internal static class RecordingCue {
    // A short, soft rising fifth. Keep the same sound in the portable app and
    // the update DLL without depending on external audio files or the shell.
    static readonly Lazy<byte[]> Wave=new Lazy<byte[]>(Build);
    internal static byte[] Build() {
        const int rate=24000, samples=rate*36/100;
        double Note(double t,double frequency,double length) {
            if(t<=0 || t>=length)return 0;
            double phase=2*Math.PI*frequency*t;
            double envelope=Math.Min(1,t/.007)*Math.Exp(-13*t)*Math.Min(1,(length-t)/.045);
            return envelope*(Math.Sin(phase)+.12*Math.Sin(2*phase)+.045*Math.Sin(3*phase));
        }
        using(var stream=new MemoryStream(44+2*samples))
        using(var writer=new BinaryWriter(stream)) {
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));writer.Write(36+2*samples);
            writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));writer.Write(16);
            writer.Write((short)1);writer.Write((short)1);writer.Write(rate);writer.Write(2*rate);
            writer.Write((short)2);writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data"));writer.Write(2*samples);
            for(int i=0;i<samples;i++) {
                double t=i/(double)rate;
                writer.Write((short)(8200*(Note(t,587.33,.20)+.88*Note(t-.105,880,.255))));
            }
            return stream.ToArray();
        }
    }
    [System.Runtime.InteropServices.DllImport("winmm.dll",EntryPoint="PlaySoundW",ExactSpelling=true)]
    static extern bool PlaySound(byte[] data,IntPtr module,uint flags);
    // Synchronous on a worker so the buffer remains pinned until playback ends.
    internal static void Play()=>PlaySound(Wave.Value,IntPtr.Zero,0x0004 | 0x0002); // MEMORY | NODEFAULT
}
internal sealed class Capture : IDisposable {
    // Wait directly on process handles. No periodic polling during capture.
    sealed class ExitSignal : WaitHandle {
        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError=true)]
        static extern Microsoft.Win32.SafeHandles.SafeWaitHandle OpenProcess(uint access,bool inherit,int pid);
        public ExitSignal(int pid) {SafeWaitHandle=OpenProcess(0x00100000,false,pid);}
        public bool Available => !SafeWaitHandle.IsInvalid;
    }
    readonly AutoResetEvent changed=new AutoResetEvent(false);
    readonly object gate=new object();
    public bool TargetClosed {get;private set;}
    public string TargetName {get;private set;}
    public DateTime? Started {get;private set;}
    public Action<string> FramesConfirmed;
    internal Action RecordingStarted;
    string executable;
    int validFrames,pidFromEnd;
    string targetId;
    public Action<int> BeforeStart=delegate{};
    public Action<Result,Exception> ReportReady=delegate{};
    public LiveFeed Feed {get;private set;}
    public int ActivePid {get;private set;}
    internal UsageSampler Sampler {get;private set;}
    Timer usageTimer;
    public void Dispose(){usageTimer?.Dispose();Sampler?.Dispose();changed.Dispose();}
    public static readonly string Home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"clearlyFPS");
    public static readonly string Root=Path.Combine(Home,"Captures");
    const string Hash="809C339627136CB618B1C702A330045614D90BED42A9A4C74F0D817D8142845A";
    static string Digest(string path) {
        using(var sha=SHA256.Create()) using(var f=File.OpenRead(path))
            return BitConverter.ToString(sha.ComputeHash(f)).Replace("-","");
    }
    static string Engine() {
        string dir=Path.Combine(Home,"Engine-2.6.1");
        Directory.CreateDirectory(dir);
        foreach(string name in new[]{"LICENSE.txt","PresentMon.exe"}) {
            string file=Path.Combine(dir,name);
            if(!File.Exists(file)) {
                string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
                using(var src=typeof(Capture).Assembly.GetManifestResourceStream(name)??Assembly.GetEntryAssembly().GetManifestResourceStream(name))
                using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write)) src.CopyTo(f);
                File.Move(temp,file);
            }
        }
        string exe=Path.Combine(dir,"PresentMon.exe");
        if(Digest(exe)!=Hash) throw new Exception("PresentMon failed verification. Remove the damaged file before trying again.\r\n"+exe);
        return exe;
    }
    readonly string session="clearlyFPS_"+Guid.NewGuid().ToString("N");
    readonly StringBuilder log=new StringBuilder();
    bool ending,ready,saving,recording;
    public bool Recording {get{lock(gate) return recording;}}
    public bool Saving {get{lock(gate) return saving || (!recording && run!=null);}}
    bool cancelled {get{lock(gate) return ending || (!recording && Feed==null);}}
    public Action<string> Status=delegate{};
    public int Pid, Seconds, Delay;
    public bool Displayed;
    public string Name;
    public DateTime? Earliest;

    static ProcessStartInfo StartInfo(string exe,string args) =>
        new ProcessStartInfo(exe,args){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(exe),
            RedirectStandardError=true,RedirectStandardOutput=true};
    void Line(object o,DataReceivedEventArgs e) {
        if(string.IsNullOrWhiteSpace(e.Data)) return;

        lock(log) if(log.Length<32768) log.AppendLine(e.Data);
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out int pid);
    internal static Process ChooseInstance(Process[] all,int foreground) {
        Process best=null;
        bool window=false;
        DateTime newest=DateTime.MinValue;
        foreach(var p in all) {
            if(p.Id==foreground)return p;
            bool visible=false;
            DateTime start=DateTime.MinValue;
            try {visible=p.MainWindowHandle!=IntPtr.Zero;start=p.StartTime;}
            catch(System.ComponentModel.Win32Exception){} catch(InvalidOperationException){continue;}
            if(best==null || (visible && !window) || (visible==window && start>newest)) {
                best=p;window=visible;newest=start;
            }
        }
        return best;
    }
    Process Find() {
        if(Pid!=0) {
            var p=Process.GetProcessById(Pid);
            if(Earliest.HasValue && p.StartTime!=Earliest.Value) { p.Dispose(); throw new Exception("Process changed. Refresh the game list."); }
            return p;
        }
        Status("Waiting for "+Name+".exe");
        while(!cancelled) {
            var all=Process.GetProcessesByName(Name);
            GetWindowThreadProcessId(GetForegroundWindow(),out int foreground);
            var selected=ChooseInstance(all,foreground);
            foreach(var proc in all) if(proc!=selected) proc.Dispose();
            if(selected!=null) return selected;
            changed.WaitOne(500);
        }
        return null;
    }
    static bool Exited(Process game) {
        try {return game.HasExited;} catch(System.ComponentModel.Win32Exception) {
            try {using(var proc=Process.GetProcessById(game.Id)) return false;}catch(ArgumentException){return true;}
        }
    }
    void Finish(string engine,Process worker) {
        for(int n=0;n<3 && !worker.HasExited;n++) {
            using(var stop=Process.Start(StartInfo(engine,"--session_name "+session+" --terminate_existing_session"))) {
                if(!stop.WaitForExit(3500)) stop.Kill();
            }
            if(worker.WaitForExit(3000)) return;
        }
        if(!worker.HasExited) {worker.Kill(); throw new Exception("Recorder did not stop normally. The final rows may be missing.");}
    }
    static long Now=>Stopwatch.GetTimestamp();
    static readonly long Hz=Stopwatch.Frequency;
    string header,game;
    int qpcFromEnd,secondsFromEnd,msFromEnd;
    long lastStamp,monitorStart;
    Exception streamError;
    Segment run;
    bool focused=true;
    public void SetFocus(bool value) {
        lock(gate) {
            if(focused==value)return;
            focused=value;
            long now=Now;
            if(focused)monitorStart=now;
            else Feed?.ClearRecent();
            if(recording && run!=null)run.Focus(value,now);
        }
    }
    sealed class Segment {
        public readonly Telemetry Usage=new Telemetry();
        long? away;
        public void Focus(bool active,long stamp) {
            long at=Math.Min(End,Math.Max(Start,stamp));
            if(!active){if(!away.HasValue)away=at;return;}
            if(away.HasValue)Usage.AddAway((away.Value-Start)/(double)Hz,(at-Start)/(double)Hz);
            away=null;
        }
        public long Start,End;
        public DateTime Date;
        public string Reason,Folder;
        public StreamWriter Csv;
        public bool StartNotified;
        public Exception Error;
    }
    public bool SetMonitor(bool on) {
        lock(gate) {
            if(ending) return false;
            if(on && Feed==null) {
                monitorStart=Now;
                Feed=new LiveFeed();
                if(header!=null) Feed.Header(header,ActivePid);
            }
            if(!on) Feed=null;
            changed.Set();
            return true;
        }
    }
    public bool StartRecording(int seconds,int delay) {
        lock(gate) {
            if(ending || recording || saving || run!=null) return false;
            Seconds=seconds; Delay=delay;recording=true;
            if(ready) Arm();
            changed.Set();
            return true;
        }
    }
    void Arm() {
        long start=Now+Hz*Delay;
        run=new Segment{Start=start,Date=DateTime.Now.AddSeconds(Delay),
            End=Seconds==0?long.MaxValue:start+Hz*Seconds,
            Reason=Seconds==0?"Game session":"Timed test requested for "+Seconds+" s"};
        run.Focus(focused,start);
        usageTimer?.Change(0,500);
    }
    void EndRecording(string why) {
        usageTimer?.Change(Timeout.Infinite,Timeout.Infinite);
        recording=false;
        long now=Now;
        if(run==null || now<=run.Start) {run=null;return;}
        if(now<run.End) {run.End=now;run.Reason=why;}
    }
    public void StopRecording() {
        lock(gate) {if(recording) EndRecording("Stopped manually");changed.Set();}
    }
    public void Stop() {
        lock(gate) {
            ending=true; Feed=null;
            if(recording) EndRecording("Stopped manually");
            changed.Set();
        }
    }
    static int FromEnd(string[] columns,string name) {
        int i=Array.FindIndex(columns,x=>x.Equals(name,StringComparison.OrdinalIgnoreCase));
        if(i<0) throw new InvalidDataException("Missing timing field "+name);
        return columns.Length-i;
    }
    // A frame may arrive after a hotkey due to ETW batching. Gate the actual event,
    // not the delivery time, and reject intervals that straddle the start boundary.
    void Row(object sender,DataReceivedEventArgs e) {
        string row=e.Data;
        if(string.IsNullOrEmpty(row)) return;
        lock(gate) {
            if(streamError!=null) return;
            try {
                if(header==null) {
                    if(!row.StartsWith("Application,",StringComparison.OrdinalIgnoreCase)){Line(sender,e);return;}
                    var columns=row.Split(',');
                    pidFromEnd=FromEnd(columns,"ProcessID");
                    targetId=ActivePid.ToString(CultureInfo.InvariantCulture);
                    qpcFromEnd=FromEnd(columns,"QPCTime");
                    secondsFromEnd=FromEnd(columns,"TimeInSeconds");
                    msFromEnd=FromEnd(columns,"msBetweenPresents");
                    header=row;
                    Feed?.Header(header,ActivePid);
                    return;
                }
                var parts=row.Split(',');
                if(parts.Length<pidFromEnd || parts[parts.Length-pidFromEnd]!=targetId ||
                   parts.Length<secondsFromEnd || parts.Length<qpcFromEnd || parts.Length<msFromEnd ||
                   !long.TryParse(parts[parts.Length-qpcFromEnd],out long stamp)) return;
                // Resolve identity only for an explicit target with real presentation intervals.
                if(FramesConfirmed!=null && executable!=null && stamp>lastStamp &&
                   double.TryParse(parts[parts.Length-msFromEnd],NumberStyles.Float,CultureInfo.InvariantCulture,out double interval) &&
                   interval>0 && !double.IsInfinity(interval) && ++validFrames==GameTarget.MinimumFrames) {
                    var confirmed=FramesConfirmed;
                    FramesConfirmed=null;
                    confirmed(executable);
                }
                long prior=lastStamp;
                lastStamp=Math.Max(lastStamp,stamp);
                if(Feed!=null && focused && stamp>=monitorStart) Feed.Add(parts,(stamp-monitorStart)*1000.0/Hz);
                var b=run;
                if(b==null || b.Error!=null || stamp<b.Start) return;
                if(stamp>b.End) {if(prior<=b.End) changed.Set();return;}
                if(double.TryParse(parts[parts.Length-msFromEnd],NumberStyles.Float,CultureInfo.InvariantCulture,out double ms) &&
                        ms>(stamp-b.Start)*1000.0/Hz+0.0001) return;
                try {
                    if(b.Csv==null) {
                        b.Folder=Path.Combine(Root,b.Date.ToString("yyyyMMdd-HHmmss")+"_"+game.Substring(0,Math.Min(game.Length,48))+"_"+Guid.NewGuid().ToString("N").Substring(0,8));
                        Directory.CreateDirectory(b.Folder);
                        b.Csv=new StreamWriter(Path.Combine(b.Folder,"frames.csv"),false,new UTF8Encoding(false),16384);
                        b.Csv.WriteLine(header);
                    }
                    parts[parts.Length-secondsFromEnd]=((stamp-b.Start)/(double)Hz).ToString("F9",CultureInfo.InvariantCulture);
                    b.Csv.WriteLine(string.Join(",",parts));
                    // PresentMon can drain buffered rows after stop. Only confirm
                    // a valid interval while this specific recording is still live.
                    if(!b.StartNotified && recording && ms>0 && Now<b.End) {
                        b.StartNotified=true;
                        var notify=RecordingStarted;
                        if(notify!=null)ThreadPool.QueueUserWorkItem(_=>{
                            try {notify();} catch(Exception) { /* Audio is optional. */ }
                        });
                    }
                } catch(Exception err) {
                    b.Error=err;EndRecording("Write failed"); changed.Set();
                }
            } catch(Exception err) {streamError=err;changed.Set();}
        }
    }
    string Diagnostics() {lock(log) return log.ToString();}
    void Publish(Segment b,int code) {
        if(b==null) return;
        Result result=null;
        Exception error=null;
        try {
            b.Csv?.Dispose();
            if(b.Error!=null) throw b.Error;
            if(b.Folder==null) throw new InvalidDataException("No frames in this benchmark. Check the target game and keep it visible during the test.");
            string details=Diagnostics();
            File.WriteAllText(Path.Combine(b.Folder,"engine.log"),details);
            string note=code==0?"":"Recorder exited with code "+code+". Check engine.log for partial data.";
            if(details.IndexOf("lost",StringComparison.OrdinalIgnoreCase)>=0) note+="\r\nPossible trace event loss. Check engine.log.";
            b.Focus(true,Now);
            result=Reports.Save(b.Folder,game,ActivePid,b.Date,b.Reason,note,precise:true,telemetry:b.Usage,executable:executable);
            result.Executable=executable;
        } catch(Exception ex) {error=ex;}
        lock(gate) saving=false;
        ReportReady(result,error);
    }
    static int TimeoutMs(long deadline) {
        if(deadline==long.MaxValue) return Timeout.Infinite;
        return (int)Math.Min(int.MaxValue,Math.Max(1,Math.Ceiling((deadline-Now)*1000.0/Hz)));
    }
    void WaitForChanges(Process worker,ExitSignal finished,ExitSignal exited) {
        if(!finished.Available) {
            if(!worker.HasExited) throw new Exception("Could not wait for the recorder process.");
            return;
        }
        WaitHandle[] handles=exited.Available ? new WaitHandle[]{changed,finished,exited} : new WaitHandle[]{changed,finished};
        while(true) {
            Segment completed=null;
            int timeout=Timeout.Infinite;
            lock(gate) {
                if(run!=null && recording && Now>=run.End) {
                    recording=false;usageTimer.Change(Timeout.Infinite,Timeout.Infinite);
                }
                if(ending || streamError!=null || (!recording && Feed==null)) {ending=true;return;}
                if(run!=null) {
                    if(recording) timeout=TimeoutMs(run.End);
                    else if(lastStamp>=run.End || Now>=run.End+3*Hz || run.Error!=null) {
                        completed=run;run=null;saving=true;
                    } else timeout=TimeoutMs(run.End+3*Hz);
                }
            }
            if(completed!=null) {Publish(completed,0);continue;}
            int signal=WaitHandle.WaitAny(handles,timeout);
            if(signal==1 || signal==2) {
                lock(gate) {
                    ending=true;
                    if(recording) EndRecording(signal==2?"Game closed":"Recorder ended");
                }
                return;
            }
        }
    }
    public void Run() {
        try {RunTrace();}
        finally {
            lock(gate) {
                ending=true;recording=false;
                if(run!=null) {run.Csv?.Dispose();run=null;}
            }
        }
    }
    void RunTrace() {
        using(var target=Find()) {
            if(cancelled || target==null) return;
            if(!GameTarget.Allowed(target.ProcessName))
                throw new InvalidOperationException("Select the game window, then try again.");
            TargetName=game=target.ProcessName+".exe";ActivePid=target.Id;
            Sampler=new UsageSampler(ActivePid);
            Sampler.Sampled=sample=>{
                lock(gate)if(run!=null)run.Usage.Record(sample,run.Start,run.End);
            };
            usageTimer=new Timer(_=>Sampler.Refresh(),null,Timeout.Infinite,Timeout.Infinite);
            try {Started=target.StartTime;executable=target.MainModule.FileName;}
            catch(System.ComponentModel.Win32Exception) {}
            catch(InvalidOperationException) {}
            if(GameTarget.Wallpaper(executable))throw new InvalidOperationException("Select the game window, then try again.");
            string engine=Engine();
            if(cancelled) return;
            if(Exited(target)) throw new Exception("The selected game has already closed.");
            BeforeStart(ActivePid);
            if(cancelled) return;
            string args="--process_id "+ActivePid+" --session_name "+session+
                " --output_stdout --qpc_time --v1_metrics --no_console_stats --no_track_gpu --no_track_input"+
                (Displayed?"":" --no_track_display")+" --terminate_on_proc_exit";
            int code;
            using(var exited=new ExitSignal(ActivePid))
            using(var worker=new Process{StartInfo=StartInfo(engine,args)}) {
                worker.ErrorDataReceived+=Line;
                worker.OutputDataReceived+=Row;
                worker.Start();
                try {
                    lock(gate) {ready=true;if(recording) Arm();}
                    worker.BeginErrorReadLine();worker.BeginOutputReadLine();
                    using(var finished=new ExitSignal(worker.Id)) WaitForChanges(worker,finished,exited);
                } finally {
                    if(!worker.HasExited) Finish(engine,worker);
                    worker.WaitForExit();
                }
                code=worker.ExitCode;
            }
            TargetClosed=Exited(target);
            string details=Diagnostics();
            if(details.IndexOf("access denied",StringComparison.OrdinalIgnoreCase)>=0)
                throw new Exception("Windows denied access to performance tracing. Run clearlyFPS as administrator or use a Performance Log Users account.");
            if(streamError!=null) throw streamError;
            if(code!=0 && header==null) throw new Exception("PresentMon could not record (exit "+code+"). "+details.Substring(0,Math.Min(600,details.Length)));
            Segment final;
            lock(gate) {ending=true;recording=false;final=run;run=null;saving=final!=null;}
            Publish(final,code);
        }
    }
}
}
