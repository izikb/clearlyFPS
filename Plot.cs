using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Linq;

namespace clearlyFPS {
internal sealed class Plot {
    readonly double total, step;
    internal readonly double[] Points,Peaks;
    internal double Step=>step;
    // Split every interval across the buckets it overlaps. A long stall then
    // contributes low throughput to every affected bucket, including empty ones.
    public Plot(List<double> intervals,List<LogWindow> windows=null) {
        total=intervals.Sum();
        if(total<=0 || total>TimeSpan.FromDays(365).TotalMilliseconds)throw new System.IO.InvalidDataException("Invalid capture duration.");
        int count=Math.Max(1,Math.Min(540,(int)Math.Floor(total/250)));
        if(windows!=null)count=Math.Min(count,windows.Count);
        step=total/count;
        Points=new double[count];Peaks=new double[count];
        double start=0;
        for(int j=0;j<intervals.Count;j++) {
            double ms=intervals[j];
            double end=start+ms;
            for(int i=(int)(start/step);i<count && i*step<end;i++) {
                double overlap=Math.Min(end,(i+1)*step)-Math.Max(start,i*step);
                if(overlap>0) {
                    Points[i]+=overlap/ms*1000/step*(windows==null?1:windows[j].Count);
                    Peaks[i]=Math.Max(Peaks[i],windows==null?ms:windows[j].Peak);
                }
            }
            start=end;
        }
    }
    static Color C(int rgb)=>Color.FromArgb(rgb>>16,(rgb>>8)&255,rgb&255);
    internal string Tick(double ms) {
        var t=TimeSpan.FromMilliseconds(Math.Round(ms/1000)*1000);
        return total<60000 ? (ms/1000).ToString(total<1000?"0.###":total<10000?"0.##":"0.#",CultureInfo.InvariantCulture)+"s" :
            total>=3600000 ? ((int)t.TotalHours).ToString()+t.ToString(@"\:mm\:ss") : t.ToString(@"mm\:ss");
    }
    const int Scale=5;
    public void Save(Result r,DateTime started) {
        using(var b=new Bitmap(840*Scale,480*Scale,PixelFormat.Format24bppRgb)) {
            b.SetResolution(300,300);
            using(var g=Graphics.FromImage(b)) Draw(g,r,started);
            b.Save(r.Graph,ImageFormat.Png);
        }
    }
    void Draw(Graphics g,Result r,DateTime started) {
        g.PageUnit=GraphicsUnit.Pixel;
        g.ScaleTransform(Scale,Scale);
        Glass.Prepare(g);
        Glass.Backdrop(g,840,480);
        Color white=Glass.White,muted=Glass.Muted;
        void Label(string t,float x,float y,float w,float size,Color color,bool bold=false,StringAlignment align=StringAlignment.Near) =>
            Glass.Label(g,t,x,y,w,size*1.6f,size,color,bold,align);
        Glass.Logo(g,25,24,35);
        Label(r.Game,70,10,395,22,white,true);
        Label(r.ExcludedMs>0?"clearlyFPS    /    Estimated gameplay":"clearlyFPS    /    Session report",71,43,340,12,muted,true);
        Label(r.Span+"    ·    "+r.Presents.Count.ToString("N0")+" intervals",430,17,386,15,white,true,StringAlignment.Far);
        Label(started.ToString("dd MMM yyyy     HH:mm:ss"),448,43,368,12,muted,false,StringAlignment.Far);
        string[] names={"Average","Median","1% low","0.1% low"};
        if(r.Data.Summary)names=new[]{"Average","Typical median","Typical 1% low","Typical 0.1% low"};
        string[] values=r.Presents.Values,display=r.Display.Values;
        bool both=r.Display.Count>0;
        float height=both?106:86;
        for(int i=0;i<4;i++) {
            int x=24+201*i;
            Glass.Pane(g,x,79,189,height,raised:true);
            Label(names[i],x+13,88,130,13,white,true);
            Label("FPS",x+123,89,51,11,Glass.A(215),true,StringAlignment.Far);
            Label(values[i],x+11,105,170,33,white,true);
            if(both)Label("Displayed    "+display[i],x+14,155,164,13,Glass.A(235),true);
        }
        float yPanel=both?201:181,top=yPanel+53,bottom=398,left=81,right=790;
        Glass.Pane(g,24,yPanel,792,441-yPanel,dark:true);
        using(var p=new LinearGradientBrush(new PointF(44,0),new PointF(68,0),C(0x67caff),C(0xbe8dff)))
        using(var pen=new Pen(p,2.5f){LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round})
            g.DrawLines(pen,new[]{new PointF(45,yPanel+26),new PointF(51,yPanel+26),new PointF(55,yPanel+20),new PointF(60,yPanel+30),new PointF(64,yPanel+24),new PointF(68,yPanel+24)});
        Label(r.Data.Windowed?"Game log FPS":"Present FPS",77,yPanel+13,204,15,white,true);
        Label("Mean per "+(step/1000).ToString("0.##",CultureInfo.InvariantCulture)+" s",460,yPanel+15,333,12,muted,false,StringAlignment.Far);
        double raw=Points.Max()/4,base10=Math.Pow(10,Math.Floor(Math.Log10(raw)));
        double unit=Math.Ceiling(raw/base10*2)/2*base10;
        float Y(double fps)=>(float)(bottom-(bottom-top)*fps/(4*unit));
        float X(double f)=>(float)(left+(right-left)*f);
        using(var grid=new Pen(Glass.A(44),.85f){DashPattern=new float[]{3,4}}) {
            for(int i=0;i<=4;i++) {
                float y=Y(i*unit);
                g.DrawLine(grid,left,y,right,y);
                Label((i*unit).ToString("0.##",CultureInfo.InvariantCulture),25,y-9,43,11.5f,muted,false,StringAlignment.Far);
            }
        }
        for(int i=0;i<=5;i++) {
            float x=X(i/5.0);
            Label(Tick(i*total/5),i==5?right-100:x-50,bottom+9,100,11.5f,muted,false,i==5?StringAlignment.Far:StringAlignment.Center);
        }
        var line=new PointF[Points.Length+2];
        line[0]=new PointF(left,Y(Points[0]));
        for(int i=0;i<Points.Length;i++)line[i+1]=new PointF(X((i+0.5)/Points.Length),Y(Points[i]));
        line[line.Length-1]=new PointF(right,Y(Points.Last()));
        using(var area=new LinearGradientBrush(new PointF(0,top),new PointF(0,bottom+1),Glass.A(102,0x8695ff),Glass.A(2,0x7867e5)))
        using(var ink=new LinearGradientBrush(new PointF(left-1,0),new PointF(right+1,0),C(0x6bcaff),C(0xc795ff)))
        using(var stroke=new Pen(ink,2){LineJoin=LineJoin.Round})
        using(var glow=new Pen(Glass.A(30,0x8b9fff),6){LineJoin=LineJoin.Round}) {
            g.FillPolygon(area,line.Concat(new[]{new PointF(right,bottom),new PointF(left,bottom)}).ToArray());
            if(!Glass.Matte) g.DrawLines(glow,line);
            g.DrawLines(stroke,line);
        }
        string footer="Presents may include generated frames.";
        if(r.Presents.Count<1000 || (both && r.Display.Count<1000)) footer+="   A dash indicates too few intervals to calculate that low.";
        else if(both) footer+="   Displayed FPS measures observed display changes.";
        if(r.Data.Windowed)footer=r.Data.Summary?
            "Typical values are medians of logged windows. Dashes mean missing data. Time covers logged windows only.":
            "Full interval samples. Draw counts and the timeline use game log windows.";
        if(r.ExcludedMs>0)footer=r.Exclusion+"   ·   "+(r.Data.Summary?"Median and lows are typical windows.":
            r.Data.Windowed?"Time shows gameplay only.":"Gameplay time. Presents may include generated frames.");
        Label(footer,25,451,792,11.5f,muted);
    }
}
}
