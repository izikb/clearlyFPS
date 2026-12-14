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
        for(int i=0;i<4;i++)writer.WriteLine("{0,-16} {1,8} {2,8} {3,12}",Names[i],Percent(Mean(i)),Percent(Peak[i]),Number(seconds[i]));
        writer.WriteLine("CPU is a share of total logical CPU capacity. GPU is busiest engine on the selected adapter.");
        writer.WriteLine("Game columns cover the target PID only. Peaks are sampled intervals. Missing counters stay blank in CSV.");
    }
}
internal sealed class Telemetry {
    sealed class Point {public double Start,End;public double[] Values;}
    readonly List<Point> samples=new List<Point>();
    static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
    const string Header="StartSeconds,EndSeconds,"+Utilization.Columns;
    public readonly Utilization Overall=new Utilization();
    public int Count=>samples.Count;
    public void Record(UsageSampler.Reading r,long start,long end) {
        double rate=Stopwatch.Frequency;
        if(r.From<start || r.To>end || r.To<=r.From)return;
        Add((r.From-start)/rate,(r.To-start)/rate,new[]{r.GameCpu,r.GameGpu,(double)r.Cpu,r.Gpu});
    }
    void Add(double start,double end,double[] values) {
        if(!(end>start && start>=0 && end<=31536000) || (samples.Count>0 && start<samples.Last().End))return;
        samples.Add(new Point{Start=start,End=end,Values=values});
        Overall.Add(values,end-start);
    }
    public void Write(string folder) {
        using(var w=new StreamWriter(Path.Combine(folder,"usage.csv"))) {
            w.WriteLine(Header);
            foreach(var p in samples)w.WriteLine(string.Format(Inv,"{0:F7},{1:F7},{2}",p.Start,p.End,
                string.Join(",",p.Values.Select(Utilization.Number))));
        }
    }
    public static Telemetry Read(TextReader reader) {
        var data=new Telemetry();
        if(reader==null || reader.ReadLine()!=Header)return data;
        string line;
        while((line=reader.ReadLine())!=null && data.Count<200000) {
            var fields=line.Split(',');
            if(fields.Length!=6)continue;
            double Num(string s)=>double.TryParse(s,NumberStyles.Float,Inv,out var v) && v>=0 && !double.IsInfinity(v)?v:-1;
            var values=fields.Skip(2).Select(Num).Select(v=>v>100?-1:v).ToArray();
            data.Add(Num(fields[0]),Num(fields[1]),values);
        }
        return data;
    }
    public static Telemetry Sibling(string file) {
        string path=Path.Combine(Path.GetDirectoryName(file),"usage.csv");
        if(!Path.GetFileName(file).Equals("frames.csv",StringComparison.OrdinalIgnoreCase) || !File.Exists(path))return new Telemetry();
        using(var stream=File.OpenText(path))return Read(stream);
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
                if(retainedOnly)analysis.Usage.Add(p.Values,duration);
                if(draws==null || draws[i]<0)continue;
                analysis.Draw[Analysis.Band(draws[i])].Usage.Add(p.Values,duration);
                if(draws[i]>=2500)analysis.Draw[5].Usage.Add(p.Values,duration);
            }
        }
    }
}
}
