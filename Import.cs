using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace clearlyFPS {
internal static class LogImport {
    static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
    static readonly Regex Color=new Regex(@"\x1b\[[\d;]*m");
    static readonly Regex Timing=new Regex(@"times between presents over (\d+) frames: shortest [\d.]+ ms, median ([\d.]+), 95th percentile ([\d.]+), 99th ([\d.]+), longest ([\d.]+)");
    static readonly Regex Rate=new Regex(@"([\d.]+) fps, .*?(\d+) draws/frame\b");
    static readonly Regex Low=new Regex(@"interval (0\.1|1)% low: ([\d.]+) fps over (\d+) frames");
    static readonly Regex Heap=new Regex(@"per frame: (\d+) ranges\b");
    static double Num(string s)=>double.TryParse(s,NumberStyles.Float,Inv,out double v) && v>0 && v<1e10?v:0;
    static int Int(string s,int fallback=0)=>int.TryParse(s,out int v) && v>=0?v:fallback;
    static DateTime Date(string s)=>DateTimeOffset.TryParse(s,Inv,DateTimeStyles.AssumeLocal,out var dt)?dt.LocalDateTime:default;
    static InvalidDataException Invalid()=>new InvalidDataException("Choose a clearlyFPS frames.csv or summary.txt, a PresentMon CSV with msBetweenPresents, or a game log with frame timings and draws/frame.");
    internal static List<LogWindow> ParseGame(IEnumerable<string> lines) {
        var rows=new List<LogWindow>();
        var heap=new List<LogWindow.HeapSample>();
        LogWindow current=null;
        foreach(string raw in lines) {
            string line=raw.IndexOf('\x1b')<0?raw:Color.Replace(raw,"");
            if(line.Contains("leila_gpu::heapfeed::direct") && heap.Count<200000) {
                var sample=Heap.Match(line);
                int ranges=sample.Success?Int(sample.Groups[1].Value,-1):-1;
                if(ranges<0)continue;
                var at=Date(line.Split(' ')[0]);
                if(at!=default && (heap.Count==0 || at.ToUniversalTime()>heap.Last().EndUtc))
                    heap.Add(new LogWindow.HeapSample{EndUtc=at.ToUniversalTime(),Ranges=ranges});
            } else if(line.Contains("times between presents over ")) {
                current=null;
                var m=Timing.Match(line);
                if(!m.Success)continue;
                int n=Int(m.Groups[1].Value);
                if(n<1 || n>100000)continue;
                current=new LogWindow{Count=n,Median=Num(m.Groups[2].Value),P95=Num(m.Groups[3].Value),
                    P99=Num(m.Groups[4].Value),Peak=Num(m.Groups[5].Value)};
            } else if(current!=null && line.Contains("benchmark sorted us: [")) {
                int start=line.IndexOf("benchmark sorted us: [",StringComparison.Ordinal)+"benchmark sorted us: [".Length;
                int end=line.IndexOf(']',start);
                if(end<0)continue;
                var samples=line.Substring(start,end-start).Split(',').Select(s=>Num(s)/1000).ToList();
                if(samples.Count==current.Count && samples.All(x=>x>0) && samples.SequenceEqual(samples.OrderBy(x=>x)) &&
                    Math.Abs(samples.Last()-current.Peak)<=.051 && Math.Abs(samples[current.Count/2]-current.Median)<=.051)
                    current.Samples=samples;
            } else if(current!=null && line.Contains("% low:")) {
                var low=Low.Match(line);
                if(!low.Success || Int(low.Groups[3].Value)!=current.Count)continue;
                if(low.Groups[1].Value=="1")current.One=Num(low.Groups[2].Value);
                else current.Tenth=Num(low.Groups[2].Value);
            } else if(current!=null && line.Contains("draws/frame")) {
                var row=current;current=null;
                var m=Rate.Match(line);
                double fps=Num(m.Groups[1].Value);
                if(!m.Success || fps<=0)continue;
                row.Draws=Int(m.Groups[2].Value,-1);
                row.Leila=line.Contains("leila_gpu::host");
                var busy=Regex.Match(line,@"the card about (\d+)% busy");
                if(busy.Success)row.Gpu=Int(busy.Groups[1].Value,-1);
                row.End=Date(line.Split(' ')[0]);
                row.Duration=row.Samples?.Sum()??1000*row.Count/fps;
                rows.Add(row);
            }
        }
        if(rows.Count>0 && heap.Count>0)rows[0].Heap=heap;
        return rows;
    }
    static List<LogWindow> ParseIntervals(string file,string[] header) {
        var rows=new List<LogWindow>();
        var keys=header.Select(s=>s.Trim('"',' ').ToLowerInvariant()).ToList();
        int Index(params string[] choices)=>choices.Select(k=>keys.IndexOf(k)).Where(i=>i>=0).DefaultIfEmpty(-1).First();
        int count=Index("frame_intervals","real_frame_intervals","presentintervals"),fps=Index("fps","avg_real_fps","averagefps"),
            draw=Index("draws_per_frame"),duration=Index("duration_s_approx","duration_s"),end=Index("interval_end_toronto","end_local_toronto"),
            median=Index("median_ms"),midfps=Index("medianfps"),p95=Index("p95_ms"),p99=Index("p99_ms"),peak=Index("max_ms","longest_ms"),
            one=Index("interval_1pct_low_fps","interval_real_1pct_low_fps","low1fps"),tenth=Index("low0.1fps");
        if(count<0 || fps<0)throw Invalid();
        foreach(string line in File.ReadLines(file).Skip(1)) {
            var v=line.Split(',');
            if(v.Length!=keys.Count)continue;
            string Field(int i)=>i<0?"":v[i].Trim(' ','"');
            double F(int i)=>Num(Field(i));
            int n=Int(Field(count));
            if(n<=0 || F(fps)<=0)continue;
            rows.Add(new LogWindow{End=Date(Field(end)),Draws=Int(Field(draw),-1),Count=n,
                Duration=1000*(F(duration)>0?F(duration):n/F(fps)),Median=F(midfps)>0?1000/F(midfps):F(median),
                P95=F(p95),P99=F(p99),Peak=F(peak),One=F(one),Tenth=F(tenth)});
        }
        return rows;
    }
    static string First(string path)=>File.ReadLines(path).FirstOrDefault()??"";
    static bool IsPresent(string path)=>First(path).IndexOf("msBetweenPresents",StringComparison.OrdinalIgnoreCase)>=0;
    static List<LogWindow> ReadWindows(string file) {
        var rows=Path.GetExtension(file).Equals(".csv",StringComparison.OrdinalIgnoreCase)?
            ParseIntervals(file,First(file).Split(',')):ParseGame(File.ReadLines(file));
        if(rows.Count==0)throw Invalid();
        if(Path.GetExtension(file).Equals(".log",StringComparison.OrdinalIgnoreCase))rows[0].Source=file;
        return rows;
    }
    static string Resolve(string file) {
        string name=Path.GetFileName(file).ToLowerInvariant();
        string sibling=Path.Combine(Path.GetDirectoryName(file),"frames.csv");
        if((name=="summary.txt" || name=="timeline.csv") && File.Exists(sibling) && IsPresent(sibling))return sibling;
        return file;
    }
    public static Result Read(string[] files,string root) {
        if(files.Length<1 || files.Length>2)throw Invalid();
        var folder=Path.Combine(root,DateTime.Now.ToString("yyyyMMdd-HHmmss")+"_Import_"+Guid.NewGuid().ToString("N").Substring(0,8));
        if(files.Any(f=>Path.GetExtension(f).Equals(".zip",StringComparison.OrdinalIgnoreCase))) {
            if(files.Length!=1)throw new InvalidDataException("Select one ZIP archive at a time.");
            return CaptureArchive.Read(files[0],folder);
        }
        var paths=files.Select(Resolve).ToArray();
        var source=paths.FirstOrDefault(IsPresent);
        if(source!=null) {
            DateTime start=default;
            string summary=Path.Combine(Path.GetDirectoryName(source),"summary.txt");
            bool precise=false;
            if(Path.GetFileName(source).Equals("frames.csv",StringComparison.OrdinalIgnoreCase) && File.Exists(summary))
                start=CaptureArchive.Start(File.ReadLines(summary),out precise);
            var note=start==default?"Start time estimated from the CSV modification time.":"";
            List<LogWindow> companion=null;
            if(paths.Length==2) {
                if(start==default || paths.All(IsPresent))throw new InvalidDataException("Pair one clearlyFPS frames.csv (with its original summary.txt) and one timestamped game log.");
                companion=ReadWindows(paths.First(p=>p!=source));
                note+=" Draw counts use overlapping game log windows. Timing alignment is approximate.";
            }
            return Reports.Save(folder,Path.GetFileNameWithoutExtension(source),0,start,"Imported",note,source,
                companion==null?null:new[]{companion},precise);
        }
        if(paths.Length!=1)throw Invalid();
        var rows=ReadWindows(paths[0]);
        var data=Analysis.Windows(rows,out var all);
        var started=rows[0].End==default?File.GetLastWriteTime(paths[0]).AddMilliseconds(-all.Total):
            rows[0].End.AddMilliseconds(-rows[0].Duration);
        bool estimated=rows[0].End==default;
        var r=new Result{Folder=folder,Game=Path.GetFileName(paths[0]),Presents=all,Data=data,Display=new Stats(new List<double>()),
            Started=started,GameLog=Path.GetExtension(paths[0]).Equals(".log",StringComparison.OrdinalIgnoreCase)?paths[0]:null,
            Note=(data.Summary?"Window medians and lows are typical values across complete windows. Missing measurements are omitted.":"Full timing samples grouped by game log window.")+
                (estimated?" Start time estimated from file modification time.":"")};
        Directory.CreateDirectory(folder);
        data.Write(folder);
        using(var w=new StreamWriter(Path.Combine(folder,"timeline.csv"),false,Encoding.UTF8)) {
            w.WriteLine("StartSeconds,EndSeconds,PresentIntervals,AverageFPS,MedianFPS,Low1FPS,Low0.1FPS,draws_per_frame,p95_ms,p99_ms,max_ms");
            double t=0;
            foreach(var row in rows) {
                var s=row.Samples==null?new Stats(new List<LogWindow>{row}):new Stats(row.Samples);
                w.WriteLine(string.Format(Inv,"{0:F6},{1:F6},{2},{3},{4},{5},{6},{7}",t,t+row.Duration/1000,row.Count,
                    string.Join(",",s.Values.Select(x=>x=="—"?"":x)),row.Draws<0?"":row.Draws.ToString(),row.P95,row.P99,row.Peak));
                t+=row.Duration/1000;
            }
        }
        data.Plot.Save(r,started);
        Gameplay.Attach(r,()=>Gameplay.FilterWindows(r,rows));
        if(r.GameplayView!=null)r.Note+="\r\nSee gameplay for the filtered report. "+r.GameplayView.Exclusion+".";
        File.WriteAllLines(Path.Combine(folder,"summary.txt"),new[]{"clearlyFPS     /     "+r.Game,
            started.ToString("yyyy-MM-dd HH:mm:ss zzz")+"     Imported","Measured time    "+r.Span,
            "FPS              Average      Median      1% low    0.1% low   Intervals",all.Row("Game log"),r.Note,
            "Draw counts are averages per window. Timeline and duration cover logged intervals only."});
        return r;
    }
}
}
