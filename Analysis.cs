using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace clearlyFPS {
internal sealed class LogWindow {
    // Only the first window needs the source of a matched log.
    internal string Source,Member;
    internal struct HeapSample {public DateTime EndUtc;public int Ranges;}
    internal List<HeapSample> Heap;
    internal bool Leila;
    internal double Gpu=-1;
    public DateTime End;
    public int Draws=-1,Count;
    public double Duration,Median,P95,P99,Peak,One,Tenth;
    public List<double> Samples;
}
internal sealed class Analysis {
    internal sealed class Row {
        public string Name;
        public Stats S;
        public readonly Utilization Usage=new Utilization();
        public double MeanDraws=-1;
    }
    public Plot Plot;
    public Utilization Usage;
    public bool Summary, Windowed, Linked;
    public int Matched;
    public Row[] Time,Draw;
    static readonly string[] Bands={"0 – 2,499","2,500 – 4,499","4,500 – 6,999","7,000 – 9,499","9,500+","All 2,500+"};
    internal static int Band(int draws)=>draws<2500?0:draws<4500?1:draws<7000?2:draws<9500?3:4;
    static Analysis Build<T>(Plot plot,List<T> items,Func<int,int> draws,Func<T,double> ms,Func<List<T>,Stats> stats) {
        var data=new Analysis{Plot=plot};
        var time=Enumerable.Range(0,6).Select(_=>new List<T>()).ToArray();
        var range=Enumerable.Range(0,6).Select(_=>new List<T>()).ToArray();
        var totalDraws=new double[6];var covered=new long[6];
        double position=0,step=items.Sum(ms)/6;
        for(int i=0;i<items.Count;i++) {
            var item=items[i];
            double duration=ms(item);
            int slot=Math.Min(5,(int)((position+duration/2)/step));
            time[slot].Add(item);
            position+=duration;
            int d=draws(i);
            if(d<0)continue;
            int weight=item is LogWindow window?window.Count:1;
            covered[slot]+=weight;totalDraws[slot]+=(double)d*weight;
            range[Band(d)].Add(item);
            if(d>=2500)range[5].Add(item);
        }
        data.Time=time.Select((group,k)=>new Row{Name=plot.Tick(k*step)+" – "+plot.Tick((k+1)*step),S=stats(group)}).ToArray();
        for(int i=0;i<6;i++)if(covered[i]>0)data.Time[i].MeanDraws=totalDraws[i]/covered[i];
        if(range.Any(g=>g.Count!=0)) {
            data.Draw=range.Select((group,k)=>new Row{Name=Bands[k],S=stats(group)}).ToArray();
            data.Matched=data.Draw.Take(5).Sum(x=>x.S.Count);
        }
        return data;
    }
    public static Analysis Raw(Plot plot,List<double> ms,List<int> draws,bool linked) {
        var data=Build(plot,ms,i=>draws==null?-1:draws[i],x=>x,g=>new Stats(g));
        data.Linked=linked;
        return data;
    }
    public static Analysis Windows(List<LogWindow> rows,out Stats overall) {
        bool exact=rows.All(x=>x.Samples!=null);
        Stats Group(List<LogWindow> group)=>exact ? new Stats(group.SelectMany(x=>x.Samples).ToList()) : new Stats(group);
        overall=Group(rows);
        var data=Build(new Plot(rows.Select(x=>x.Duration).ToList(),rows),rows,i=>rows[i].Draws,x=>x.Duration,Group);
        data.Windowed=true;data.Summary=!exact;
        return data;
    }
    public void Write(string folder) {
        using(var w=new StreamWriter(Path.Combine(folder,"breakdown.csv"))) {
            w.WriteLine("Group,Range,Intervals,AverageFPS,"+
                (Summary?"TypicalMedianFPS,TypicalLow1FPS,TypicalLow0.1FPS,TypicalP95ms,TypicalP99ms":"MedianFPS,Low1FPS,Low0.1FPS,P95ms,P99ms")+
                ",PeakMs,MeanMs,MeanDrawsPerMatchedFrame,"+(Usage?.ReportColumns??Utilization.Columns));
            void WriteRows(string name,Row[] rows) {
                foreach(var row in rows) {
                    var s=row.S;
                    w.WriteLine(name+",\""+row.Name+"\","+s.Count+","+
                        string.Join(",",s.Values.Concat(new[]{Stats.F(s.P95),Stats.F(s.P99),Stats.F(s.Peak),
                            Stats.F(s.Count>0?s.Total/s.Count:0)}).Select(x=>x=="—"?"":x))+","+
                            (row.MeanDraws<0?"":row.MeanDraws.ToString("0.0",CultureInfo.InvariantCulture))+","+row.Usage.Csv);
                }
            }
            WriteRows("Time",Time);
            if(Draw!=null)WriteRows("Draws/frame",Draw);
        }
    }
}
}
