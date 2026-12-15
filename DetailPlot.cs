using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;

namespace clearlyFPS {
internal static class DetailPlot {
    public static void SaveRanges(Result full) {
        foreach(var r in new[]{full,full.GameplayView}) {
            if(r==null)continue;
            if(r.Data.Draw!=null)File.WriteAllBytes(Path.Combine(r.Folder,"draw-ranges.png"),Render(r,true));
            File.WriteAllBytes(Path.Combine(r.Folder,"time-ranges.png"),Render(r,false));
        }
    }
    public static byte[] Render(Result r,bool draws) {
        using(var image=new Bitmap(4200,2400,PixelFormat.Format24bppRgb))
        using(var bytes=new MemoryStream()) {
            image.SetResolution(300,300);
            using(var g=Graphics.FromImage(image)) {
                g.PageUnit=GraphicsUnit.Pixel;
                g.ScaleTransform(5,5);
                Glass.Prepare(g);Glass.Backdrop(g,840,480);
                Draw(g,r,draws);
            }
            image.Save(bytes,ImageFormat.Png);
            return bytes.ToArray();
        }
    }
    static void Draw(Graphics g,Result r,bool draws) {
        var data=r.Data;
        var plot=data.Plot;
        var rows=draws?data.Draw:data.Time;
        var usage=data.Usage;
        int shrink=usage==null?0:42;
        var violet=Glass.C(0xc8a7ff);
        void Text(string t,float x,float y,float width,float size,Color color,bool bold=false,bool right=false) =>
            Glass.Label(g,t,x,y,width,20,size,color,bold,right?StringAlignment.Far:StringAlignment.Near);
        Glass.Logo(g,24,13,32);
        Text(r.Game,68,10,375,18,Glass.White,true);
        Text("clearlyFPS    /    Frame analysis",69,30,375,12,Glass.Muted);
        Text(r.Span+"    ·    "+r.Presents.Count.ToString("N0")+" intervals",445,10,370,14,Glass.White,true,true);
        Text("Mean "+Stats.F(r.Presents.Total/r.Presents.Count)+" ms    ·    "+
            (data.Summary?"Typical ":"")+"P99 "+Stats.F(r.Presents.P99)+" ms    ·    Peak "+Stats.F(r.Presents.Peak)+" ms",416,30,399,12,Glass.Muted,false,true);
        void Chart(int x,bool timing) {
            Glass.Pane(g,x,60,390,155-shrink,dark:true);
            var mean=timing?plot.Points.Select(v=>1000/v).ToArray():plot.Points;
            bool peaks=timing && plot.Peaks.Any(v=>v>0);
            double max=Math.Max(mean.Max(),peaks?plot.Peaks.Max():0);
            // Compress unusually tall spikes on a labelled square-root scale.
            bool sqrt=timing && max>mean.Average()*4;
            double ceiling=Math.Ceiling(max);
            float left=x+48,right=x+373,top=100,bottom=186-shrink;
            float X(double pos)=>(float)(left+(right-left)*pos);
            float Y(double v)=>(float)(bottom-(bottom-top)*(sqrt?Math.Sqrt(v/ceiling):v/ceiling));
            Text(timing?"Frame time  ·  ms":data.Windowed?"Game log FPS":"Present FPS",x+16,69,182,14,Glass.White,true);
            Text(timing?(sqrt?"√ scale    ":"")+"Mean":"Mean per "+(plot.Step/1000).ToString("0.##")+" s",x+188,69,185-(peaks?66:0),12,Glass.Ice,true,true);
            if(peaks)Text("Peak",x+315,69,57,12,violet,true,true);
            using(var grid=new Pen(Glass.A(47),.8f){DashPattern=new float[]{3,4}}) {
                for(int k=0;k<=2;k++) {
                    double v=ceiling*(sqrt?k*k/4.0:k/2.0);
                    var y=Y(v);
                    g.DrawLine(grid,left,y,right,y);
                    Text(v.ToString("0.#"),x+1,y-10,41,10.5f,Glass.Muted,false,true);
                }
            }
            Text(plot.Tick(0),left,189-shrink,60,11,Glass.Muted);
            Text(plot.Tick(r.Presents.Total/2),X(.5)-64,189-shrink,85,11,Glass.Muted,false,true);
            Text(plot.Tick(r.Presents.Total),right-88,189-shrink,89,11,Glass.Muted,false,true);
            void Line(double[] values,Color color,float width) {
                var pts=new PointF[values.Length+2];
                for(int i=0;i<values.Length;i++)pts[i+1]=new PointF(X((i+.5)/values.Length),Y(values[i]));
                pts[0]=new PointF(left,pts[1].Y);
                pts[pts.Length-1]=new PointF(right,pts[pts.Length-2].Y);
                using(var pen=new Pen(color,width){LineJoin=LineJoin.Round})g.DrawLines(pen,pts);
            }
            if(peaks)Line(plot.Peaks,violet,1.15f);
            Line(mean,Glass.Ice,1.65f);
        }
        Chart(24,false);Chart(426,true);
        if(usage!=null) {
            for(int i=0;i<4;i++) {
                int x=24+200*i;
                Glass.Pane(g,x,181,192,38,12,false,raised:true);
                Text(usage.Name(i),x+8,190,78,11.6f,i%2==0?Glass.Ice:violet,true);
                Text(Utilization.Percent(usage.Mean(i)),x+84,190,52,13,Glass.White,true,true);
                Text("↑ "+Utilization.Percent(usage.Peak[i]),x+134,190,52,10.4f,Glass.Muted,false,true);
            }
        }
        Glass.Pane(g,24,227,792,211);
        Text(draws?"Draws per frame":"Elapsed time",39,235,165,13,Glass.Ice,true);
        string[] headers={"Intervals","Avg FPS","Median","1% low","0.1% low","Avg ms","P95 ms","P99 ms","Peak ms"};
        int[] ends={263,334,400,466,535,601,667,733,801};
        bool includeDraws=!draws && data.Draw!=null;
        bool adapter=usage!=null && usage.Amd && !usage.QueueBusy;
        if(usage!=null) {
            headers=new[]{"Frames","Avg FPS","Median","1% low","0.1% low","Avg ms","P95 ms","P99 ms","Peak ms","CPU",usage.QueueBusy?"Queue":adapter?"Adapter":"GPU"};
            ends=new[]{includeDraws?219:255,320,374,428,482,536,588,640,694,748,803};
            if(includeDraws)Text("Draws",219,235,48,10.6f,violet,true,true);
        } else
        if(includeDraws) {
            ends=new[]{237,365,427,489,551,613,675,737,801};
            Text("Draws",241,235,60,11.5f,violet,true,true);
        }
        for(int j=0;j<headers.Length;j++)Text(headers[j],ends[j]-64,235,64,usage!=null?10.6f:includeDraws?11.2f:11.7f,j==9?Glass.Ice:j==10?violet:Glass.Muted,true,true);
        for(int i=0;i<rows.Length;i++) {
            int y=264+28*i;
            var row=rows[i];var s=row.S;
            bool highlight=draws && i==5;
            if(highlight)Glass.Box(g,32,y-3,776,26,8,Glass.A(55,0x638fee),Glass.A(50,0x9d7ceb),Glass.A(35));
            else using(var p=new Pen(Glass.A(31),.8f))g.DrawLine(p,40,y-4,800,y-4);
            Text(row.Name,39,y,includeDraws?125:148,includeDraws && usage!=null?11.4f:12.5f,highlight?Glass.Ice:Glass.White,true);
            if(includeDraws)Text(row.MeanDraws<0?"—":row.MeanDraws.ToString("N0"),usage==null?239:205,y,62,usage==null?12.5f:11.5f,violet,true,true);
            string[] values={s.Count.ToString("N0"),Stats.F(s.Avg),Stats.F(s.Median),Stats.F(s.One),Stats.F(s.Tenth),
                Stats.F(s.Count==0?0:s.Total/s.Count),Stats.F(s.P95),Stats.F(s.P99),Stats.F(s.Peak)};
            if(usage!=null)values=values.Concat(new[]{Utilization.Percent(row.Usage.Mean(0)),Utilization.Percent(row.Usage.Mean(adapter?3:1))}).ToArray();
            for(int j=0;j<values.Length;j++)Text(values[j],ends[j]-(j==0?81:66),y,j==0?81:66,usage==null?12.5f:11.6f,
                j==1||j==9?Glass.Ice:j==3||j==4||j==10?violet:Glass.White,highlight || j==1,true);
        }
        string footer=data.Summary?"Median, lows and percentiles are typical window values. Dashes indicate unavailable data.":
            "Lows use the slowest intervals. Dashes indicate insufficient samples.";
        string info=data.Linked?"Est. draws    "+data.Matched.ToString("N0")+" / "+r.Presents.Count.ToString("N0")+"   ("+(100.0*data.Matched/r.Presents.Count).ToString("0.0")+"%)":
            draws?"Draw coverage    "+data.Matched.ToString("N0")+" / "+r.Presents.Count.ToString("N0"):
            data.Draw==null?"No draw counts in this file":"Six time ranges";
        if(usage!=null)footer="Usage shows averages and ↑ sampled peaks. Table CPU and GPU cover the game process.";
        if(r.ExcludedMs>0)footer="Gameplay time   ·   "+r.Exclusion;
        if(usage?.QueueBusy==true)footer="Leila queue busy estimate   ·   "+(r.ExcludedMs>0?r.Exclusion:"Hardware usage cannot be inferred from queue time.");
        if(adapter)footer="Game CPU and adapter GPU (AMD)   ·   "+(r.ExcludedMs>0?r.Exclusion:"Per-process GPU unavailable during fallback.");
        Text(footer,24,448,558,11.4f,Glass.Muted);
        Text(info,562,448,254,11.4f,Glass.Ice,true,true);
    }
}
}
