using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;

namespace clearlyFPS {
internal sealed class Utilization {
    internal static readonly string[] Names={"Game CPU","Game GPU","System CPU","Adapter GPU"};
    internal const string Columns="GameCpuPct,GameGpuPct,SystemCpuPct,AdapterGpuPct";
    internal bool QueueBusy,Amd;
    internal string ReportColumns=>QueueBusy?Columns.Replace("GameGpuPct","LeilaQueueBusyPct"):Columns;
    internal string Name(int i)=>i==1 && QueueBusy?"Queue busy":Names[i];
    readonly double[] sums=new double[4],seconds=new double[4];
    public readonly double[] Peak={-1,-1,-1,-1};
    public double Mean(int i)=>seconds[i]>0?sums[i]/seconds[i]:-1;
    public static string Number(double v)=>v<0?"":v.ToString("0.0",CultureInfo.InvariantCulture);
    public static string Percent(double v)=>v<0?"—":Number(v)+"%";
    public string Csv=>string.Join(",",Enumerable.Range(0,4).Select(i=>Number(Mean(i))));
    public void Add(double[] values,double duration) {
        for(int i=0;i<4;i++)if(values[i]>=0 && duration>0) {
            sums[i]+=values[i]*duration;seconds[i]+=duration;
            Peak[i]=Math.Max(Peak[i],values[i]);
        }
    }
    public void Summary(TextWriter writer) {
        writer.WriteLine("\r\nUtilization       Average     Peak    Measured seconds");
        for(int i=0;i<4;i++)writer.WriteLine("{0,-16} {1,8} {2,8} {3,12}",Name(i),Percent(Mean(i)),Percent(Peak[i]),Number(seconds[i]));
        writer.WriteLine("CPU is a share of total logical CPU capacity. Windows GPU readings use the busiest engine.");
        if(Amd)writer.WriteLine("Adapter GPU includes AMD graphics activity while Windows 3D counters were silent. Those samples have no process GPU measurement.");
        if(QueueBusy)writer.WriteLine("Unreliable or missing GPU counters. Queue busy is Leila's estimate from matched graphics and compute queue windows. It cannot recover hardware utilization. Original samples remain in usage.csv.");
        writer.WriteLine("Game columns cover the target PID only. Peaks are sampled intervals. Missing counters stay blank in CSV.");
    }
}
internal sealed class Telemetry {
    sealed class Point {public double Start,End;public double[] Values;public bool Amd;}
    internal sealed class BusyWindow {public double From,To,Percent;public int Draws;}
    readonly List<Point> samples=new List<Point>();
    static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
    const string Header="StartSeconds,EndSeconds,"+Utilization.Columns;
    public readonly Utilization Overall=new Utilization();
    public int Count=>samples.Count;
    // Only store spans when the target was away. No other process or window details.
    internal struct Span {public double From,To;}
    internal readonly List<Span> Away=new List<Span>();
    const string FocusHeader="OutOfFocusStartSeconds,OutOfFocusEndSeconds";
    internal void AddAway(double from,double to) {
        if(from>=0 && to>from && to<=31536000 && (Away.Count==0 || from>=Away.Last().To))
            Away.Add(new Span{From=from,To=to});
    }
    internal void ReadFocus(TextReader reader) {
        if(reader?.ReadLine()!=FocusHeader)return;
        string line;
        while(Away.Count<200000 && (line=reader.ReadLine())!=null) {
            var f=line.Split(',');
            if(f.Length==2 && double.TryParse(f[0],NumberStyles.Float,Inv,out double from) &&
               double.TryParse(f[1],NumberStyles.Float,Inv,out double to))AddAway(from,to);
        }
    }
    public void Record(UsageSampler.Reading r,long start,long end) {
        double rate=Stopwatch.Frequency;
        if(r.From<start || r.To>end || r.To<=r.From)return;
        Add((r.From-start)/rate,(r.To-start)/rate,new[]{r.GameCpu,r.GameGpu,(double)r.Cpu,r.Gpu},r.Amd);
    }
    void Add(double start,double end,double[] values,bool amd=false) {
        if(!(end>start && start>=0 && end<=31536000) || (samples.Count>0 && start<samples.Last().End))return;
        samples.Add(new Point{Start=start,End=end,Values=values,Amd=amd});
        Overall.Amd|=amd;
        Overall.Add(values,end-start);
    }
    public void Write(string folder) {
        if(Away.Count>0)using(var w=new StreamWriter(Path.Combine(folder,"focus.csv"))) {
            w.WriteLine(FocusHeader);
            foreach(var r in Away)w.WriteLine(string.Format(Inv,"{0:F9},{1:F9}",r.From,r.To));
        }
        if(Count==0)return;
        using(var w=new StreamWriter(Path.Combine(folder,"usage.csv"))) {
            w.WriteLine(Header+(Overall.Amd?",AdapterSource":""));
            foreach(var p in samples)w.WriteLine(string.Format(Inv,"{0:F7},{1:F7},{2}",p.Start,p.End,
                string.Join(",",p.Values.Select(Utilization.Number)))+(Overall.Amd?(p.Amd?",AMD":",Windows"):""));
        }
    }
    public static Telemetry Read(TextReader reader) {
        var data=new Telemetry();
        var header=reader?.ReadLine();
        bool source=header==Header+",AdapterSource";
        if(!source && header!=Header)return data;
        string line;
        while((line=reader.ReadLine())!=null && data.Count<200000) {
            var fields=line.Split(',');
            if(fields.Length!=(source?7:6))continue;
            double Num(string s)=>double.TryParse(s,NumberStyles.Float,Inv,out var v) && v>=0 && !double.IsInfinity(v)?v:-1;
            var values=fields.Skip(2).Take(4).Select(Num).Select(v=>v>100?-1:v).ToArray();
            data.Add(Num(fields[0]),Num(fields[1]),values,source && fields[6]=="AMD");
        }
        return data;
    }
    // Never blend queue percentages with process readings. For legacy captures
    // require sustained disagreement during substantial rendering, across both
    // Windows counters. Keep CPU intervals even in gaps between matched windows.
    internal Telemetry WithQueueEstimate(List<BusyWindow> windows) {
        if(Count==0 || windows.Count==0)return this;
        int active=0,bad=0;
        foreach(var w in windows)if(w.Draws>=2500 && w.Percent>=70) {
            var u=Window(w.From,w.To);
            if(u.Mean(1)<0 || u.Mean(3)<0)continue;
            active++;
            if(u.Mean(1)<15 && u.Mean(3)<20)bad++;
        }
        bool broken=bad>=4 && bad>=active*.9;
        if(!broken && !Overall.Amd && Overall.Mean(1)>=0)return this;
        var result=new Telemetry();
        result.Away.AddRange(Away);
        result.Overall.QueueBusy=true;
        int k=0;
        foreach(var p in samples) {
            double start=p.Start;
            while(start<p.End) {
                while(k<windows.Count && windows[k].To<=start)k++;
                var w=k<windows.Count?windows[k]:null;
                bool inside=w!=null && w.From<=start;
                double end=w==null?p.End:Math.Min(p.End,inside?w.To:w.From);
                result.Add(start,end,new[]{p.Values[0],inside?w.Percent:-1,p.Values[2],
                    broken && !p.Amd?-1:p.Values[3]},p.Amd);
                start=end;
            }
        }
        return result;
    }
    public static Telemetry Sibling(string file) {
        var data=new Telemetry();
        if(!Path.GetFileName(file).Equals("frames.csv",StringComparison.OrdinalIgnoreCase))return data;
        var dir=Path.GetDirectoryName(file);
        string path=Path.Combine(dir,"usage.csv"),focus=Path.Combine(dir,"focus.csv");
        if(File.Exists(path))using(var stream=File.OpenText(path))data=Read(stream);
        if(File.Exists(focus))using(var stream=File.OpenText(focus))data.ReadFocus(stream);
        return data;
    }
    public Utilization Window(double from,double to) {
        var result=new Utilization();
        int lo=0,hi=Count;
        while(lo<hi){int mid=(lo+hi)/2;if(samples[mid].End<=from)lo=mid+1;else hi=mid;}
        for(int j=lo;j<Count && samples[j].Start<to;j++) {
            var p=samples[j];result.Add(p.Values,Math.Min(to,p.End)-Math.Max(from,p.Start));
        }
        return result;
    }
    // Align on frame timestamps. Weight by overlapping milliseconds so faster frames
    // do not count more heavily than slower frames in a CPU or GPU percentage.
    public void Apply(Analysis analysis,List<double> times,List<double> ms,List<int> draws,bool retainedOnly=false) {
        analysis.Usage=retainedOnly?new Utilization():Overall;
        analysis.Usage.QueueBusy=Overall.QueueBusy;
        int cursor=0;double position=0,step=ms.Sum()/6;
        for(int i=0;i<ms.Count;i++) {
            double to=times[i],from=to-ms[i]/1000;
            var time=analysis.Time[Math.Min(5,(int)((position+ms[i]/2)/step))];
            position+=ms[i];
            while(cursor<Count && samples[cursor].End<=from)cursor++;
            for(int j=cursor;j<Count && samples[j].Start<to;j++) {
                var p=samples[j];
                double duration=Math.Min(p.End,to)-Math.Max(p.Start,from);
                time.Usage.Add(p.Values,duration);
                if(retainedOnly){analysis.Usage.Add(p.Values,duration);analysis.Usage.Amd|=p.Amd;}
                if(draws==null || draws[i]<0)continue;
                analysis.Draw[Analysis.Band(draws[i])].Usage.Add(p.Values,duration);
                if(draws[i]>=2500)analysis.Draw[5].Usage.Add(p.Values,duration);
            }
        }
    }
}
}
