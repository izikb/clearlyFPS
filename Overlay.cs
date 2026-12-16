using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace clearlyFPS {
internal sealed class LiveFeed {
    // The same PID and busiest-chain selection as the post-capture report.
    sealed class Chain {
        public int Count,Order;
        public long Last;
        readonly Queue<double> recent=new Queue<double>();
        readonly SortedDictionary<double,int> counts=new SortedDictionary<double,int>(Comparer<double>.Create((a,b)=>b.CompareTo(a)));
        double sum;
        public void ClearRecent() {recent.Clear();sum=0;Last=0;}
        public void Add(double ms) {
            counts.TryGetValue(ms,out int n);
            counts[ms]=n+1;
            Count++;
            recent.Enqueue(ms);sum+=ms;
            while(recent.Count>1 && sum-recent.Peek()>=1000) {
                sum-=recent.Dequeue();
            }
            Last=Stopwatch.GetTimestamp();
        }
        public Reading Read() {
            int one=(Count+99)/100,tenth=(Count+999)/1000,used=0;
            double slow=0,slowest=0;
            if(Count>=100) foreach(var pair in counts) {
                int take=Math.Min(one-used,pair.Value);
                slow+=pair.Key*take;
                if(used<tenth) slowest+=pair.Key*Math.Min(tenth-used,take);
                used+=take;
                if(used==one) break;
            }
            double mean=sum/recent.Count;
            return new Reading{Count=Count,Mean=mean,
                One=Count>=100?1000*one/slow:0,Tenth=Count>=1000?1000*tenth/slowest:0,
                Series=recent.ToArray(),Last=Last};
        }
    }
    internal sealed class Reading {
        public int Count;
        public long Last;
        public double Mean,One,Tenth;
        public double[] Series;
    }
    readonly Dictionary<string,Chain> chains=new Dictionary<string,Chain>();
    Chain primary;
    Reading last;
    int columns,pidIndex,swapIndex,msIndex;
    string id;
    public void Header(string line,int pid) {
        var fields=line.Split(',');
        columns=fields.Length;
        id=pid.ToString(CultureInfo.InvariantCulture);
        int Index(string name)=>Array.FindIndex(fields,s=>string.Equals(s,name,StringComparison.OrdinalIgnoreCase));
        pidIndex=Index("ProcessID");swapIndex=Index("SwapChainAddress");msIndex=Index("msBetweenPresents");
        if(pidIndex<0 || swapIndex<0 || msIndex<0) throw new InvalidDataException("Unexpected live timing header.");
    }
    public void Add(string line)=>Add(line.Split(','));
    public void ClearRecent() {
        lock(chains) {
            foreach(var c in chains.Values)c.ClearRecent();
            last=null;
        }
    }
    public void Add(string[] fields,double elapsedMs=double.MaxValue) {
        int k=fields.Length-columns;
        if(k<0 || fields[k+pidIndex]!=id) return;
        if(!double.TryParse(fields[k+msIndex],NumberStyles.Float,CultureInfo.InvariantCulture,out double ms) ||
            !(ms>0) || ms>elapsedMs+.0001 || double.IsInfinity(ms)) return;
        string key=fields[k+swapIndex];
        lock(chains) {
            if(!chains.TryGetValue(key,out var c)) chains.Add(key,c=new Chain{Order=chains.Count});
            c.Add(ms);
            if(primary==null || c.Count>primary.Count || (c.Count==primary.Count && c.Order<primary.Order)) primary=c;
        }
    }
    public Reading Snapshot() {
        lock(chains) {
            if(primary==null || primary.Last==0) return null;
            if(last==null || last.Last!=primary.Last || last.Count!=primary.Count) last=primary.Read();
            return last;
        }
    }
}
internal sealed class Overlay : Form {
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out int pid);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hwnd,ref Point pt);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd,out Rectangle rect);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd,uint flags);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int w,int h,uint flags);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr hwnd,uint key,byte alpha,uint flags);
    const int NoActivate=0x08000000,Layered=0x80000,Transparent=0x20,ToolWindow=0x80;
    const int WidthBase=524, HeightBase=30;
    readonly Bitmap lens;
    readonly UsageSampler sampler;
    readonly bool ownSampler;
    internal UsageSampler.Reading Usage=UsageSampler.Reading.Empty;
    internal int MarginPixels => (int)Math.Round(20*DeviceDpi/96f);
    readonly Timer timer=new Timer{Interval=500};
    readonly LiveFeed feed;
    readonly int pid;
    readonly Font value=new Font("Segoe UI",13,FontStyle.Bold,GraphicsUnit.Pixel);
    readonly Font label=new Font("Segoe UI",11,FontStyle.Bold,GraphicsUnit.Pixel);
    readonly SolidBrush main=new SolidBrush(Color.FromArgb(249,252,255)),accent=new SolidBrush(Color.FromArgb(149,205,255)),
        muted=new SolidBrush(Color.FromArgb(191,205,217));
    readonly Pen trace=TracePen(),divider=new Pen(Color.FromArgb(83,87,108),1);
    static Pen TracePen() {
        using(var brush=new LinearGradientBrush(new PointF(139,0),new PointF(198,0),Glass.Ice,Glass.C(0xc9a1ff)))
            return new Pen(brush,1.25f);
    }
    readonly StringFormat center=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,FormatFlags=StringFormatFlags.NoWrap};
    LiveFeed.Reading reading;
    internal Func<IntPtr> Foreground=GetForegroundWindow;
    protected override bool ShowWithoutActivation=>true;
    protected override CreateParams CreateParams {
        get {var cp=base.CreateParams;cp.ExStyle|=Layered|Transparent|ToolWindow|NoActivate;return cp;}
    }
    protected override void WndProc(ref Message m) {
        if(m.Msg==0x84){m.Result=new IntPtr(-1);return;} // HTTRANSPARENT
        if(m.Msg==0x21){m.Result=new IntPtr(3);return;} // MA_NOACTIVATE
        base.WndProc(ref m);
    }
    public Overlay(int pid,LiveFeed feed,UsageSampler shared=null) {
        this.pid=pid;this.feed=feed;ownSampler=shared==null;sampler=shared??new UsageSampler(pid);
        AutoScaleMode=AutoScaleMode.None;
        FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;
        BackColor=Color.FromArgb(28,30,40);DoubleBuffered=true;
        StartPosition=FormStartPosition.Manual;
        ClientSize=new Size((int)Math.Round(WidthBase*DeviceDpi/96.0),(int)Math.Round(HeightBase*DeviceDpi/96.0));
        lens=new Bitmap(ClientSize.Width,ClientSize.Height);
        FitWidth(lens.Width);
        ApplyTheme();
        timer.Tick+=(s,e)=>RefreshStrip();
        timer.Start();
    }
    void FitWidth(int available) {
        int width=Math.Min(lens.Width,available);
        if(Width==width && Region!=null)return;
        ClientSize=new Size(width,lens.Height);
        using(var outline=Glass.Round(0,0,width,lens.Height,Glass.ControlRadius*DeviceDpi/96f))Region=new Region(outline);
    }
    protected override void OnHandleCreated(EventArgs e) {
        base.OnHandleCreated(e);
        ApplyAlpha();
    }
    void ApplyAlpha() {
        // Retain WS_EX_LAYERED at full opacity to preserve click-through.
        if(IsHandleCreated)SetLayeredWindowAttributes(Handle,0,(byte)(Glass.Matte?255:227),2);
    }
    internal void ApplyTheme() {
        using(var g=Graphics.FromImage(lens)) {
            g.Clear(BackColor);
            Glass.Prepare(g);
            g.ScaleTransform(lens.Width/(float)WidthBase,lens.Height/(float)HeightBase);
            const float radius=Glass.ControlRadius-1;
            if(!Glass.Matte) {
                Glass.Box(g,1,1,WidthBase-2,HeightBase-2,radius,Glass.C(0x424654),Glass.C(0x20222d),Glass.A(0));
                Glass.Box(g,1.6f,1.6f,WidthBase-3.2f,HeightBase-3.2f,radius-.6f,Glass.A(28),Glass.A(4),Glass.A(38));
            }
            Glass.Rim(g,1,1,WidthBase-2,HeightBase-2,radius,1.25f);
        }
        ApplyAlpha();
        Invalidate();
    }
    public void Toggle() {
        if(timer.Enabled){timer.Stop();Hide();}
        else {timer.Start();RefreshStrip();}
    }
    internal void RefreshStrip() {
        var hwnd=Foreground();
        GetWindowThreadProcessId(hwnd,out int active);
        var pos=Point.Empty;
        // Ignore other apps, owned dialogs and windows that can't contain the strip.
        if(hwnd==IntPtr.Zero || active!=pid || !IsWindowVisible(hwnd) || IsIconic(hwnd) ||
            IsWindowVisible(GetWindow(hwnd,4)) || !GetClientRect(hwnd,out var bounds) ||
            bounds.Width<420*DeviceDpi/96+MarginPixels || bounds.Height<Height+MarginPixels ||
            !ClientToScreen(hwnd,ref pos)) {
            if(Visible) Hide();
            return;
        }
        var screen=Screen.FromHandle(hwnd).Bounds;
        pos.X=Math.Max(screen.Left,pos.X)+MarginPixels;
        pos.Y=Math.Max(screen.Top,pos.Y)+MarginPixels;
        var next=feed.Snapshot();
        // PresentMon delivers in batches. Never draw placeholders on a dormant window.
        if(next==null || next.Count<GameTarget.MinimumFrames || Stopwatch.GetTimestamp()-next.Last>2.5*Stopwatch.Frequency) {
            if(Visible)Hide();
            reading=null;
            return;
        }
        FitWidth(bounds.Width-MarginPixels);
        var usage=sampler.Refresh();
        bool changed=reading!=next || Usage!=usage;
        Usage=usage;
        reading=next;
        if(!Visible || Location!=pos) {
            if(!Visible) {Location=pos;Show();}
            SetWindowPos(Handle,new IntPtr(-1),pos.X,pos.Y,0,0,0x11); // no size, no activation
        }
        if(changed) Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e) {
        var g=e.Graphics;
        if(ClientSize.Width==lens.Width)g.DrawImageUnscaled(lens,0,0);
        else g.DrawImage(lens,ClientRectangle);
        g.ScaleTransform(ClientSize.Width/(float)WidthBase,ClientSize.Height/(float)HeightBase);
        g.TranslateTransform(8,3);
        g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
        void TextRun(string text,int x,int w,Brush brush,Font f) =>
            g.DrawString(text,f,brush,new RectangleF(x,0,w,23),center);
        string Number(double n,string format="0")=>n>0?n.ToString(format,CultureInfo.InvariantCulture):"—";
        var v=reading;
        TextRun(v==null?"—":Number(1000/v.Mean),3,38,accent,value);
        TextRun("FPS",39,25,muted,label);
        g.DrawLine(divider,70,5,70,19);
        TextRun(v==null?"—":Number(v.Mean,"0.0"),73,43,main,value);
        TextRun("ms",114,20,muted,label);
        g.DrawLine(divider,205,5,205,19);
        TextRun("1%",210,26,muted,label);
        TextRun(v==null?"—":Number(v.One),235,37,main,value);
        g.DrawLine(divider,278,5,278,19);
        TextRun("0.1%",282,34,muted,label);
        TextRun(v==null?"—":Number(v.Tenth),315,39,main,value);
        string Percent(int n)=>n<0?"—":n.ToString(CultureInfo.InvariantCulture)+"%";
        g.DrawLine(divider,356,5,356,19);
        TextRun("CPU",360,30,muted,label);
        TextRun(Percent(Usage.Cpu),389,42,main,value);
        g.DrawLine(divider,433,5,433,19);
        TextRun("GPU",436,30,muted,label);
        TextRun(Percent(Usage.Gpu),464,43,main,value);
        if(v==null || v.Series.Length<2) return;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        var data=v.Series;
        var line=new PointF[Math.Min(56,data.Length)];
        for(int i=0;i<line.Length;i++) {
            double peak=0;
            for(int j=i*data.Length/line.Length;j<(i+1)*data.Length/line.Length;j++) peak=Math.Max(peak,data[j]);
            line[i]=new PointF(140f+57f*i/(line.Length-1),20f-(float)Math.Min(16,peak*7/v.Mean));
        }
        g.DrawLines(trace,line);
    }
    protected override void Dispose(bool disposing) {
        if(disposing) {
            timer.Dispose();if(ownSampler)sampler?.Dispose();lens?.Dispose();value.Dispose();label.Dispose();main.Dispose();muted.Dispose();accent.Dispose();trace.Dispose();divider.Dispose();center.Dispose();
        }
        base.Dispose(disposing);
    }
}
}
