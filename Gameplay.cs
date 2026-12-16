using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace clearlyFPS {
// Offline only. A frame cap on its own never qualifies. Keep the recorded
// timestamps for matching, then make a separate, compressed gameplay timeline.
internal static class Gameplay {
    // Supplementary exports must never prevent opening the original capture.
    internal static void Attach(Result full,Func<Result> build) {
        try {full.GameplayView=build();}
        catch(Exception e) when(e is IOException || e is UnauthorizedAccessException ||
            e is System.Runtime.InteropServices.ExternalException) {
            full.Note=(full.Note+"\r\nGameplay report unavailable. "+e.Message).Trim();
        }
    }
    sealed class Block {
        public int Start,End;
        public double From,To,Ms,Period,Cpu=-1,Gpu=-1,Draws=-1,Heap=-1;
        public double HeapSum,HeapSeconds,InnerSum,InnerSeconds;
        public string Evidence;
        public bool Stable,Light,Quiet,Excluded,CanBridge,Background;
        public int Fast;
    }
    static double High(IEnumerable<double> source) {
        var v=source.Where(x=>x>=0).OrderBy(x=>x).ToArray();
        return v.Length==0?-1:v[(v.Length-1)*85/100];
    }
    static bool Same(double x,double y)=>x>0 && Math.Abs(x-y)<=x*.035;
    // The heap log is a separate, roughly one-second signal. Use actual
    // overlap, ignoring gaps rather than carrying stale counters forward.
    static void MatchHeap(List<Block> blocks,DateTime anchor,List<LogWindow.HeapSample> samples) {
        if(samples==null)return;
        int first=0;
        for(int i=1;i<samples.Count;i++) {
            double from=(samples[i-1].EndUtc-anchor).TotalSeconds,to=(samples[i].EndUtc-anchor).TotalSeconds;
            if(to-from<.5 || to-from>1.5)continue;
            while(first<blocks.Count && blocks[first].To<=from)first++;
            for(int k=first;k<blocks.Count && blocks[k].From<to;k++) {
                var b=blocks[k];
                double overlap=Math.Min(to,b.To)-Math.Max(from,b.From);
                b.HeapSum+=overlap*samples[i].Ranges;b.HeapSeconds+=overlap;
                // A sample crossing either edge can include thousands of
                // gameplay updates. Prefer complete samples inside a burst.
                if(from>=b.From && to<=b.To) {
                    b.InnerSum+=overlap*samples[i].Ranges;b.InnerSeconds+=overlap;
                }
            }
        }
        foreach(var b in blocks)if(b.HeapSeconds>0 && b.HeapSeconds*1000>=b.Ms*.75)
            b.Heap=b.InnerSeconds>0?b.InnerSum/b.InnerSeconds:b.HeapSum/b.HeapSeconds;
    }
    static bool Detect(List<Block> blocks,bool leila) {
        // Use varying sections as the reference even if the recording spent
        // most of its time waiting at a menu.
        var work=blocks.Where(b=>!b.Stable && !b.Background && b.Fast==0).ToList();
        double cpu=High(work.Select(b=>b.Cpu)),gpu=High(work.Select(b=>b.Gpu)),draw=High(work.Select(b=>b.Draws));
        foreach(var b in blocks) {
            if(b.Background){b.Excluded=true;continue;}
            bool idleGpu=gpu>=35 && b.Gpu>=0 && b.Gpu<=Math.Min(50,gpu*.56);
            bool idleCpu=cpu>=8 && b.Cpu>=0 && b.Cpu<=cpu*.65;
            bool fewDraws=leila && draw>=2500 && b.Draws>=0 && b.Draws<=Math.Min(1500,draw*.40);
            // A missing reading is never a zero. High GPU load vetoes the draw shortcut.
            b.Light=(idleGpu && (idleCpu || b.Gpu<=gpu*.20)) ||
                (fewDraws && (b.Gpu<0 || b.Gpu<=50));
            b.Quiet=idleGpu && idleCpu && b.Cpu<=cpu*.60;
        }
        // Require evidence of active rendering elsewhere. A light game locked
        // to the same cap throughout stays intact, even with changing scenery.
        double active=0;
        foreach(var b in work)if(!b.Light &&
            (b.Gpu>=35 || (leila && b.Draws>=2500)))active+=b.Ms;
        if(active<4500)return blocks.Any(b=>b.Background);
        // Some Leila UI passes pace batches, while individual intervals vary
        // considerably. Require a slower gameplay baseline and independent load evidence.
        if(leila) {
            double normal=High(work.Where(b=>!b.Light && b.Ms>=500).Select(b=>b.Period));
            double heap=High(work.Where(b=>b.Ms>=500).Select(b=>b.Heap));
            bool FewUpdates(Block b)=>heap>=1000 && b.Heap>=0 && b.Heap<=Math.Min(350,heap*.15);
            foreach(var b in blocks)if(b.Fast!=0 && !b.Background) {
                double rate=b.End>b.Start?(b.End-b.Start)*1000/b.Ms:1000/b.Period;
                bool burst=b.Fast==2 && b.Ms>=250 && rate>=450;
                bool paced=b.Fast==1 && b.Ms>=1950 && Math.Abs(rate-125)<=3.5;
                bool sparse=draw>=2500 && b.Draws>=0 && b.Draws<=Math.Min(1600,draw*.45);
                bool reduced=gpu>=75 && b.Gpu>=0 && b.Gpu<=gpu*.81;
                bool quiet=cpu>=8 && b.Cpu>=0 && b.Cpu<=cpu*.79;
                if(normal*rate<1900)continue;
                // A GPU can remain busy drawing the menu. Corroborate a
                // sustained jump with matched Leila work and CPU readings.
                bool fastMenu=b.Fast==1 && b.Ms>=750 && Math.Abs(rate-125)<=(b.Ms<1950?7:10);
                bool lowWork=FewUpdates(b);
                bool heapEvidence=lowWork && (sparse || (quiet && b.Draws<=draw*.60));
                bool cpuEvidence=sparse && quiet && (reduced || (b.Heap>=0 && b.Heap<heap*.10) ||
                    (b.Heap<0 && (paced || burst)));
                if((fastMenu || burst) && b.Draws>=0 && (heapEvidence || cpuEvidence)) {
                    b.Excluded=true;
                    b.Evidence=heapEvidence?"Leila fast menu (heap activity)":"Leila fast menu (draws and CPU)";
                } else if((burst || paced) &&
                    ((reduced && (quiet || sparse)) || (sparse && b.Gpu<0)))b.Excluded=true;
            }
        }
        for(int i=0;i<blocks.Count;) {
            var first=blocks[i];
            if(!first.Light || !first.Stable){i++;continue;}
            int j=i+1;
            double total=first.Ms;
            while(j<blocks.Count && blocks[j].Light && blocks[j].Stable &&
                  Same(first.Period,blocks[j].Period) && blocks[j].From-blocks[j-1].To<.25) {
                total+=blocks[j++].Ms;
            }
            // For short pauses require two independently quiet CPU/GPU windows.
            if(total>=2900 || (total>=1950 && j-i>=2 && blocks.GetRange(i,j-i).All(x=>x.Quiet))) {
                // A cold counter or a split second at a recording boundary.
                int a=i,b=j;
                if(i==1 && !blocks[0].Background && blocks[0].Gpu<0 && blocks[0].Draws<0 && blocks[0].Stable &&
                   Same(first.Period,blocks[0].Period) && first.From-blocks[0].To<.25)a=0;
                if(j==blocks.Count-1 && blocks[j].Ms<900 && blocks[j].Stable && blocks[j].Light &&
                   Same(first.Period,blocks[j].Period) && blocks[j].From-blocks[j-1].To<.25)b++;
                for(int k=a;k<b;k++)blocks[k].Excluded=true;
            }
            i=j;
        }
        // Join two confirmed pause spans across one jittery second at the same cap.
        for(int i=1;i<blocks.Count-1;i++) {
            var prev=blocks[i-1];var cur=blocks[i];var next=blocks[i+1];
            if(prev.Excluded && next.Excluded && !prev.Background && !next.Background && cur.CanBridge && cur.Light &&
               Same(prev.Period,cur.Period) && Same(next.Period,cur.Period) &&
               cur.From-prev.To<.25 && next.From-cur.To<.25)cur.Excluded=true;
        }
        return blocks.Any(b=>b.Excluded);
    }
    static byte[] Activity(List<double> times,List<double> intervals,Telemetry usage,bool leila) {
        var flags=new byte[times.Count];
        int k=0;
        for(int i=0;i<times.Count;i++) {
            double from=times[i]-intervals[i]/1000;
            while(k<usage.Away.Count && usage.Away[k].To<=from+1e-7)k++;
            if(k<usage.Away.Count && usage.Away[k].From<times[i]-1e-7)flags[i]=3;
        }
        if(!leila)return flags;
        // Find continuous groups of fast presents. Never extend over a focus
        // change, missing samples or a long stall. Detection happens below.
        const int n=16;
        double sum=0;int start=0;
        for(int i=0;i<times.Count;i++) {
            if(flags[i]==3 || intervals[i]>25){sum=0;start=i+1;continue;}
            if(i>0 && times[i]-times[i-1]-intervals[i]/1000>.05){sum=0;start=i;}
            sum+=intervals[i];
            if(i-start>=n)sum-=intervals[i-n];
            if(i-start<n-1 || sum>n*10)continue;
            byte kind=(byte)(sum<=n*2?2:1);
            for(int j=i;j>i-n && flags[j]<kind;j--)flags[j]=kind;
        }
        // A short scheduling gap can split the same sub-2 ms burst in two.
        for(int i=1;i+1<flags.Length;i++)if(flags[i]<2 && flags[i-1]==2 && flags[i+1]==2 &&
            times[i+1]-times[i-1]<.025)flags[i]=2;
        // A 16-frame average can pull slower gameplay intervals into either
        // edge. Keep those intervals, including the first hitch on resume.
        for(int i=0;i<flags.Length;) {
            int end=i+1;
            while(end<flags.Length && flags[end]==flags[i])end++;
            if(flags[i]==1 || flags[i]==2) {
                double limit=flags[i]==1?13:4;
                for(int j=i;j<end && intervals[j]>limit;j++)flags[j]=0;
                for(int j=end-1;j>=i && intervals[j]>limit;j--)flags[j]=0;
            }
            i=end;
        }
        return flags;
    }
    static List<Block> Frames(List<double> times,List<double> intervals,List<int> draws,Telemetry usage,bool leila) {
        var blocks=new List<Block>();
        var flags=Activity(times,intervals,usage,leila);
        double boundary=times[0]-intervals[0]/1000;
        for(int i=0;i<times.Count;) {
            int start=i;
            double from=times[i]-intervals[i]/1000,sum=0,drawSum=0,covered=0;
            if(i>0 && flags[i]!=flags[i-1])boundary=from;
            boundary=Math.Max(boundary,from-.1)+1;
            do {
                if(draws!=null && draws[i]>=0){drawSum+=draws[i]*intervals[i];covered+=intervals[i];}
                sum+=intervals[i++];
            }while(i<times.Count && flags[i]==flags[start] &&
                    (flags[start]!=0 || (times[i-1]<boundary-.000001 && sum<1100)) &&
                    times[i]-intervals[i]/1000-times[i-1]<.25);
            int count=i-start;
            var sorted=intervals.GetRange(start,count);
            sorted.Sort();
            double period=sorted[count/2];
            var u=usage.Window(from,times[i-1]);
            // Allow small pacing jitter, not a low-rate slideshow or an isolated hitch.
            blocks.Add(new Block{From=from,To=times[i-1],Start=start,End=i,Ms=sum,
                Background=flags[start]==3,Fast=flags[start],
                Draws=covered>=sum*.8?drawSum/covered:-1,Cpu=u.Mean(0),
                Gpu=usage.Overall.Amd && !usage.Overall.QueueBusy?u.Mean(3):u.Mean(1),Period=period,
                CanBridge=count>=12 && sum<=1200 && sorted[count-1]<125 && Same(period,sum/count),
                Stable=count>=12 && period>=2 && period<=42 && sorted[count-1]<125 &&
                    sorted.Count(x=>Math.Abs(x-period)<=Math.Max(.55,period*.055))>=count*.88});
        }
        return blocks;
    }
    internal static Result Filter(Result full,List<double> times,List<double> intervals,List<int> draws,
        Telemetry usage,List<double> display,List<double> displayTimes,List<LogWindow.HeapSample> heap=null) {
        bool leila=AutoPair.Eligible(full.Game);
        if(usage.Away.Count==0 && ((usage.Count==0 && (!leila || draws==null)) || intervals.Count<120 || times.Last()<7))return null;
        for(int i=1;i<times.Count;i++)if(times[i]<times[i-1])return null;
        var blocks=Frames(times,intervals,draws,usage,leila);
        if(leila)MatchHeap(blocks,full.Started.ToUniversalTime(),heap);
        if(!Detect(blocks,leila))return null;
        if(blocks.All(b=>b.Excluded)) {
            full.Note=(full.Note+"\r\nNo measurable gameplay remained after focus and menu filtering. Showing the full session.").Trim();
            return null;
        }
        var ms=new List<double>();var original=new List<double>();
        var kept=draws==null?null:new List<int>();
        var shown=new List<double>();int cursor=0;
        var ranges=blocks.Where(b=>b.Excluded).ToArray();
        for(int j=0;j<display.Count;j++) {
            double end=displayTimes[j],begin=end-display[j]/1000;
            while(cursor<ranges.Length && ranges[cursor].To<=begin+1e-7)cursor++;
            if(cursor==ranges.Length || ranges[cursor].From>=end-1e-7)shown.Add(display[j]);
        }
        foreach(var b in blocks)if(!b.Excluded) {
            for(int j=b.Start;j<b.End;j++) {
                ms.Add(intervals[j]);original.Add(times[j]);kept?.Add(draws[j]);
            }
        }
        var data=Analysis.Raw(new Plot(ms),ms,kept,full.Data.Linked);
        if(usage.Count>0)usage.Apply(data,original,ms,kept,true);
        return Save(full,blocks,data,new Stats(ms),new Stats(shown));
    }
    internal static Result FilterWindows(Result full,List<LogWindow> rows) {
        if(!rows.Any(w=>w.Leila))return null;
        var blocks=new List<Block>();double t=0;
        var anchor=full.Started.ToUniversalTime();
        bool timed=rows[0].Heap!=null && rows.All(r=>r.End!=default);
        foreach(var w in rows) {
            var period=w.Duration/w.Count;
            double fps=1000/period;
            bool capped=new[]{24,30,40,45,50,60,72,75,90,100,120,144,165,180,240}.Any(x=>Math.Abs(fps-x)<.35);
            if(timed)t=(w.End.ToUniversalTime()-anchor).TotalSeconds-w.Duration/1000;
            // The average of a mixed window can be dominated by a short
            // loading burst. Require either a fast tail or almost no draws.
            bool mostlyFast=w.Median>0 && w.Median<=period*1.4 && w.P95>0 && w.P95<period*2.3;
            bool almostEmpty=w.Draws>=0 && w.Draws<=200 && timed;
            bool fast=w.Leila && (mostlyFast || almostEmpty) && (Math.Abs(fps-125)<=5 || fps>=450);
            blocks.Add(new Block{From=t,To=t+w.Duration/1000,Ms=w.Duration,Period=period,
                Fast=fast?(fps>=450?2:1):0,
                Draws=w.Draws,Gpu=w.Gpu,Stable=w.Leila && capped && w.Median>0 &&
                    Same(period,w.Median) && w.P95>0 && w.P95<period*1.14});
            t+=w.Duration/1000;
        }
        if(timed) {
            MatchHeap(blocks,anchor,rows[0].Heap);
            t=0;
            foreach(var b in blocks){b.From=t;t+=b.Ms/1000;b.To=t;}
        }
        if(!Detect(blocks,true) || blocks.All(b=>b.Excluded))return null;
        var data=Analysis.Windows(rows.Where((w,i)=>!blocks[i].Excluded).ToList(),out var stats);
        return Save(full,blocks,data,stats,full.Display);
    }
    static Result Save(Result full,List<Block> blocks,Analysis data,Stats stats,Stats display) {
        var game=new Result{Folder=Path.Combine(full.Folder,"gameplay"),Game=full.Game,Data=data,Started=full.Started,
            Presents=stats,Display=display,ExcludedMs=full.Presents.Total-stats.Total,
            BackgroundMs=blocks.Where(b=>b.Background).Sum(b=>b.Ms)};
        Directory.CreateDirectory(game.Folder);
        data.Write(game.Folder);
        using(var w=new StreamWriter(Path.Combine(game.Folder,"activity.csv"))) {
            string gpu=data.Windowed || data.Usage?.QueueBusy==true?"LeilaQueueBusyPct":full.Data.Usage?.Amd==true?"AdapterGpuPct":"GameGpuPct";
            w.WriteLine("SourceStartSeconds,SourceEndSeconds,EstimatedMenuOrIdle,FramePeriodMs,MeanDraws,CPUPercent,"+gpu+",Reason,LeilaHeapRangesPerFrame");
            foreach(var b in blocks)w.WriteLine(string.Format(CultureInfo.InvariantCulture,"{0:F4},{1:F4},{2},{3:F3},{4},{5},{6},{7},{8}",
                b.From,b.To,b.Excluded?1:0,b.Period,Utilization.Number(b.Draws),Utilization.Number(b.Cpu),Utilization.Number(b.Gpu),
                b.Background?"Out of focus":b.Evidence??(b.Excluded?"Estimated menu or idle":""),Utilization.Number(b.Heap)));
        }
        using(var w=new StreamWriter(Path.Combine(game.Folder,"summary.txt"))) {
            w.WriteLine("Estimated gameplay   /   "+game.Game);
            w.WriteLine("Full measured time    "+full.Span);
            w.WriteLine("Gameplay time    "+game.Span);
            w.WriteLine(game.Exclusion);
            w.WriteLine("Filtered graphs and ranges use elapsed gameplay time. Original measurements remain in the parent folder.");
            w.WriteLine("FPS              Average      Median      1% low    0.1% low   Intervals");
            w.WriteLine(stats.Row(data.Windowed?"Game log":"Presents"));
            if(display.Count>0)w.WriteLine(display.Row("Displayed"));
            if(data.Summary)w.WriteLine("Median and lows are typical window values.");
            data.Usage?.Summary(w);
        }
        data.Plot.Save(game,game.Started);
        return game;
    }
}
}
