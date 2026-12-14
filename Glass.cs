using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;
using System.Runtime.InteropServices;
namespace clearlyFPS {
internal static class Glass {
    // Logical pixels. Concentric strokes and focus outlines subtract their inset.
    internal const float PanelRadius=22, ControlRadius=12, InsetRadius=8;
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr wnd,int attr,ref int value,int len);
    // The glass surface owns the entire outline, including its one-pixel rim.
    // A native frame otherwise adds a second border and shadow with a smaller radius.
    internal static void CustomFrame(IntPtr window) {
        try {
            int disabled=1,none=unchecked((int)0xfffffffe);
            DwmSetWindowAttribute(window,2,ref disabled,4); // DWMNCRP_DISABLED
            DwmSetWindowAttribute(window,33,ref disabled,4); // DWMWCP_DONOTROUND
            DwmSetWindowAttribute(window,34,ref none,4); // DWMWA_COLOR_NONE
        } catch(DllNotFoundException){} catch(EntryPointNotFoundException){}
    }
    internal static volatile bool Matte;
    public static Color C(int v)=>Color.FromArgb(v>>16,(v>>8)&255,v&255);
    public static Color A(int opacity,int rgb=0xffffff)=>Color.FromArgb(opacity,C(rgb));
    public static readonly Color White=C(0xf8f9ff),Muted=C(0xe0e3ee),Ice=C(0x99cbff),Field=C(0x353844);
    public static void Prepare(Graphics g) {
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
    }
    public static GraphicsPath Round(float x,float y,float w,float h,float radius) {
        var p=new GraphicsPath();float d=2*Math.Min(Math.Min(h/2,w/2),radius);
        p.AddArc(x,y,d,d,180,90);p.AddArc(x+w-d,y,d,d,270,90);
        p.AddArc(x+w-d,y+h-d,d,d,0,90);p.AddArc(x,y+h-d,d,d,90,90);p.CloseFigure();return p;
    }
    public static void Box(Graphics g,float x,float y,float w,float h,float radius,Color top,Color bottom,Color rim,float angle=90) {
        using(var p=Round(x,y,w,h,radius))
        using(var b=new LinearGradientBrush(new RectangleF(x-1,y-1,w+2,h+2),top,bottom,angle))
        using(var pen=new Pen(rim,1)) {g.FillPath(b,p);if(rim.A>0)g.DrawPath(pen,p);}
    }
    // Static layers for the liquid edge, reflected light and soft occlusion under a lens.
    static LinearGradientBrush Ramp(float x,float y,float w,float h,float angle,Color[] colors,float[] offsets) {
        var b=new LinearGradientBrush(new RectangleF(x-1,y-1,w+2,h+2),colors[0],colors[colors.Length-1],angle);
        b.InterpolationColors=new ColorBlend{Colors=colors,Positions=offsets};return b;
    }
    public static void Shadow(Graphics g,float x,float y,float w,float h,float r,float depth=1) {
        if(Matte)return;
        for(int i=6;i>=1;i--) {
            float t=i*depth;
            Box(g,x-t,y+t*.2f,w+2*t,h+1.8f*t,r+t,A(3,0x020514),A(6+(7-i)*2,0x040515),A(0));
        }
    }
    public static void Rim(Graphics g,float x,float y,float w,float h,float r,float width=1.5f) {
        if(Matte) {
            using(var shape=Round(x,y,w,h,r))
            using(var brush=new LinearGradientBrush(new PointF(x-1,y),new PointF(x+w+1,y),C(0x608fd3),C(0x9575cc)))
            using(var line=new Pen(brush,1.15f))g.DrawPath(line,shape);
            return;
        }
        using(var path=Round(x,y,w,h,r))
        using(var band=Ramp(x,y,w,h,5,
            new[]{C(0x72c3ff),C(0x678dff),C(0x9789ff),C(0xc691ff)},new[]{0f,.32f,.67f,1f}))
        using(var tint=new Pen(band,width))g.DrawPath(tint,path);
        using(var path=Round(x+.6f,y+.6f,w-1.2f,h-1.2f,r-.6f))
        using(var light=Ramp(x,y,w,h,90,
            new[]{A(230),A(24),A(0),A(36),A(188)},new[]{0f,.11f,.52f,.88f,1f}))
        using(var pen=new Pen(light,.95f))g.DrawPath(pen,path);
    }
    public static void Pane(Graphics g,float x,float y,float w,float h,float r=PanelRadius,bool shadow=true,bool dark=false,bool selected=false,bool raised=false) {
        if(Matte) {
            Color surface=C(selected?0x475783:dark?0x202330:r==PanelRadius?0x303440:0x383d4c);
            Box(g,x,y,w,h,r,surface,surface,A(0));
            Rim(g,x,y,w,h,r);
            return;
        }
        if(shadow) Shadow(g,x,y,w,h,r);
        using(var shape=Round(x,y,w,h,r)) {
            // Keep the chart recessed, the settings visible, and interactive glass brightest.
            bool front=raised || selected;
            var tones=dark && !front
                ? new[]{A(172,0x707784),A(186,0x3a3e4b),A(195,0x282a35),A(190,0x22242e),A(182,0x3c404d)}
                : front
                ? new[]{A(175,0xe1e5ee),A(160,0xa9aeb9),A(155,0x8b8f9e),A(157,0x73798a),A(158,0xa5aab6)}
                : new[]{A(156,0xc0c4d2),A(142,0x9297a4),A(142,0x727784),A(140,0x626777),A(142,0x9096a5)};
            // Bring the glass fill closer to its backdrop without dimming the rim or text.
            const double surfaceContrast=0.92;
            for(int i=0;i<tones.Length;i++)
                tones[i]=Color.FromArgb((int)Math.Round(tones[i].A*surfaceContrast),tones[i]);
            using(var fill=Ramp(x,y,w,h,90,tones,new[]{0f,.105f,.54f,.91f,1f}))g.FillPath(fill,shape);
            using(var wash=Ramp(x,y,w,h,7,new[]{A(21),A(0),A(17,0x0b0c1e),A(0),A(19)},new[]{0f,.19f,.55f,.8f,1f}))g.FillPath(wash,shape);
            var old=g.Save();g.SetClip(shape,CombineMode.Intersect);
            for(int i=6;i>0;i--) {
                using(var glow=Ramp(x,y,w,h,0,new[]{A(6,0x7ac6ff),A(1,0x7e8dff),A(7,0xc299ff)},new[]{0f,.52f,1f}))
                using(var pen=new Pen(glow,2+i*1.85f))g.DrawPath(pen,shape);
            }
            g.Restore(old);
        }
        Rim(g,x,y,w,h,r);
    }
    public static void Jewel(Graphics g,float x,float y,float size,bool violet,bool active) {
        if(Matte) {
            var flat=C(active?0xc95068:violet?0x8056e0:0x397bea);
            Box(g,x,y,size,size,size/2,flat,flat,A(0));
            return;
        }
        Shadow(g,x,y,size,size,size/2,.45f);
        var a=violet?C(0x9287ff):C(0x5abfff);
        var b=violet?C(0x754fdc):C(0x246bfe);
        Box(g,x,y,size,size,size/2,active?C(0xff9ab5):a,active?C(0xc04d78):b,A(148),65);
        Box(g,x+1,y+1,size-2,size-2,size/2,A(66),A(4),A(39),139);
    }
    public static void Label(Graphics g,string text,float x,float y,float w,float h,float size,Color color,bool emphasis=false,StringAlignment align=StringAlignment.Near) {
        using(var f=new Font(emphasis?"Segoe UI Semibold":"Segoe UI",size,FontStyle.Regular,GraphicsUnit.Pixel))
        using(var brush=new SolidBrush(color))
        using(var fmt=new StringFormat{LineAlignment=StringAlignment.Center,Alignment=align,Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap})
            g.DrawString(text,f,brush,new RectangleF(x,y,w,h),fmt);
    }
    static void Haze(Graphics g,float x,float y,float w,float h,Color color) {
        using(var path=new GraphicsPath()) {
            path.AddEllipse(x-w/2,y-h/2,w,h);
            using(var b=new PathGradientBrush(path)) {
                b.CenterColor=color;b.SurroundColors=new[]{Color.FromArgb(0,color)};
                b.Blend=new Blend{Positions=new[]{0f,.25f,.60f,1f},Factors=new[]{0f,.16f,.72f,1f}};
                g.FillPath(b,path);
            }
        }
    }
    public static void Backdrop(Graphics g,int w,int h) {
        if(Matte){g.Clear(C(0x1c1f28));return;}
        // Soft, depth-separated light fields are also the privacy-safe export background.
        using(var b=new LinearGradientBrush(new Rectangle(-2,-2,w+4,h+4),C(0x20222b),C(0x101117),76))g.FillRectangle(b,0,0,w,h);
        Haze(g,w*.04f,h*.03f,w*.75f,h*1.04f,A(89,0x4e596c));
        Haze(g,w*.52f,h*.16f,w*.93f,h*.82f,A(174,0x090b11));
        Haze(g,w*.91f,h*.15f,w*.43f,h*1.32f,A(94,0x56565e));
        Haze(g,w*.27f,h*.6f,w*.78f,h*.47f,A(184,0x070911));
        Haze(g,w*.0f,h*.85f,w*.5f,h*.62f,A(75,0x324e7c));
        Haze(g,w*.7f,h*.71f,w*.62f,h*.5f,A(93,0x3e305f));
        Haze(g,w*.55f,h*1.09f,w*.94f,h*.73f,A(75,0x535564));
    }
    public static void Logo(Graphics g,float x,float y,float size) {
        var old=g.Save();g.TranslateTransform(x,y);g.ScaleTransform(size/36,size/36);
        using(var tilt=new Matrix(1,0,-.16f,1,3,0))g.MultiplyTransform(tilt);
        using(var b=new LinearGradientBrush(new PointF(0,4),new PointF(34,30),C(0x83daff),C(0xae7bff))) {
            int[] heights={13,25,18,30};
            for(int i=0;i<4;i++)using(var p=Round(1+i*9,33-heights[i],6.6f,heights[i],3.3f))g.FillPath(b,p);
        }
        g.Restore(old);
    }
    public static void Icon(Graphics g,string what,float x,float y,float size,Color color) {
        var s=g.Save();g.TranslateTransform(x,y);g.ScaleTransform(size/24,size/24);
        using(var p=new Pen(color,1.8f){LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round})
        using(var b=new SolidBrush(color)) {
            void Line(float x1,float y1,float x2,float y2)=>g.DrawLine(p,x1,y1,x2,y2);
            void Outline(int xx,int yy,int w,int h,int r){using(var path=Round(xx,yy,w,h,r))g.DrawPath(p,path);}
            switch(what){
            case "import":Outline(4,3,16,18,3);Line(8,12,16,12);Line(12,8,16,12);Line(12,16,16,12);break;
            case "analysis":Line(3,20,21,20);Line(6,16,6,11);Line(12,16,12,4);Line(18,16,18,8);break;
            case "folder":g.DrawPolygon(p,new[]{new Point(2,5),new Point(9,5),new Point(11,7),new Point(22,7),new Point(22,19),new Point(2,19)});Line(2,10,22,10);break;
            case "refresh":g.DrawArc(p,3,3,18,18,4,303);Line(17,2,18,7);Line(18,7,13,7);break;
            case "monitor":Outline(2,3,20,14,3);Line(12,17,12,21);Line(8,21,16,21);break;
            case "overlay":Outline(2,4,20,16,3);g.DrawLines(p,new[]{new Point(5,13),new Point(8,13),new Point(10,9),new Point(13,16),new Point(15,12),new Point(19,12)});break;
            case "record":g.DrawEllipse(p,2.5f,2.5f,19,19);g.FillEllipse(b,7,7,10,10);break;
            case "stop":Outline(5,5,14,14,3);break;
            case "clock":g.DrawEllipse(p,2,2,20,20);Line(12,6,12,12);Line(12,12,16,14);break;
            case "infinity":g.DrawBezier(p,12,12,-1,-6,-1,30,12,12);g.DrawBezier(p,12,12,25,-6,25,30,12,12);break;
            case "down":Line(6,9,12,15);Line(12,15,18,9);break;
            case "min":Line(5,12,19,12);break;
            case "close":Line(5,5,19,19);Line(5,19,19,5);break;
            case "plus":Line(12,5,12,19);Line(5,12,19,12);break;
            case "copy":Outline(8,8,13,13,2);g.DrawLines(p,new[]{new Point(5,16),new Point(3,16),new Point(3,3),new Point(16,3),new Point(16,5)});break;
            case "save":Line(12,3,12,15);Line(7,10,12,15);Line(17,10,12,15);Line(4,17,4,21);Line(4,21,20,21);Line(20,17,20,21);break;
            case "power":g.DrawArc(p,3,3,18,18,-58,296);Line(12,2,12,11);break;
            case "layers":g.DrawPolygon(p,new[]{new Point(2,8),new Point(12,3),new Point(22,8),new Point(12,13)});Line(2,12,12,17);Line(12,17,22,12);Line(2,16,12,21);Line(12,21,22,16);break;
            }
        }
        g.Restore(s);
    }
}
internal class GlassWindow:Form {
    AcrylicLayer blur;
    internal bool HasBackdrop=>blur!=null && blur.Enabled;
    protected override void OnActivated(EventArgs e) {
        base.OnActivated(e);
        UpdateBackdrop();
    }
    protected void ThemeChanged() {
        background?.Dispose();background=null;
        UpdateBackdrop();
        Invalidate(true);
    }
    void UpdateBackdrop() {
        if(Glass.Matte || SystemInformation.HighContrast) {
            blur?.Dispose();blur=null;
            if(Opacity>0)Opacity=1;
            return;
        }
        if(!Visible || Opacity<=0 || WindowState==FormWindowState.Minimized)return;
        if(blur==null) blur=new AcrylicLayer();
        if(blur.Enabled)blur.Position(this);
        Opacity=blur.Enabled ? .81 : .92;
    }
    protected override void OnVisibleChanged(EventArgs e) {
        base.OnVisibleChanged(e);
        if(!Visible)blur?.Hide();
        else UpdateBackdrop();
    }
    protected override void OnHandleDestroyed(EventArgs e) {
        blur?.Dispose();blur=null;
        base.OnHandleDestroyed(e);
    }
    readonly int baseWidth,baseHeight;
    Bitmap background;
    public GlassWindow(int width,int height) {
        baseWidth=width;baseHeight=height;
        SuspendLayout();
        AutoScaleMode=AutoScaleMode.Dpi; AutoScaleDimensions=new SizeF(96,96);
        FormBorderStyle=FormBorderStyle.None;StartPosition=FormStartPosition.CenterScreen;
        MaximizeBox=false;DoubleBuffered=true;BackColor=Glass.C(0x252935);ForeColor=Glass.White;
        Font=new Font("Segoe UI",10);ClientSize=new Size(width,height);
        Opacity=1;
    }
    protected override void OnSizeChanged(EventArgs e) {
        base.OnSizeChanged(e);
        if(ClientSize.Width<1 || ClientSize.Height<1 || WindowState==FormWindowState.Minimized)return;
        using(var shape=Glass.Round(0,0,ClientSize.Width,ClientSize.Height,Glass.PanelRadius*DeviceDpi/96f))Region=new Region(shape);
    }
    protected override void OnHandleCreated(EventArgs e) {
        base.OnHandleCreated(e);
        Glass.CustomFrame(Handle);
    }
    protected override void WndProc(ref Message m) {
        base.WndProc(ref m);
        if(m.Msg==0x47 && IsHandleCreated)blur?.Position(this);
        if(m.Msg==0x84 && (int)m.Result==1) {
            Point pt=PointToClient(new Point(unchecked((int)m.LParam.ToInt64())));
            if(pt.Y<=64*DeviceDpi/96 && GetChildAtPoint(pt)==null) m.Result=(IntPtr)2;
        }
    }
    protected virtual void PaintSurface(Graphics g) {}
    Bitmap Surface() {
        if(background==null || background.Size!=ClientSize){
            background?.Dispose();background=new Bitmap(ClientSize.Width,ClientSize.Height);
            using(var g=Graphics.FromImage(background)){
                Glass.Prepare(g);
                g.ScaleTransform(ClientSize.Width/(float)baseWidth,ClientSize.Height/(float)baseHeight);
                Glass.Backdrop(g,baseWidth,baseHeight);
                PaintSurface(g);
                using(var border=Glass.Round(.5f,.5f,baseWidth-1,baseHeight-1,Glass.PanelRadius-.5f))
                using(var pen=new Pen(Glass.A(56)))g.DrawPath(pen,border);
            }
        }
        return background;
    }
    protected override void OnPaintBackground(PaintEventArgs e) {
        if(ClientSize.Width>0 && ClientSize.Height>0)e.Graphics.DrawImageUnscaled(Surface(),0,0);
    }
    // Owner-drawn ButtonBase controls can skip transparent background painting
    // during WM_PAINT. Paint the whole local surface before blending any glyphs.
    internal static void PaintUnder(Control child,Graphics g) {
        if(child.Parent is GlassWindow host && host.ClientSize.Width>0 && host.ClientSize.Height>0)
            g.DrawImage(host.Surface(),child.ClientRectangle,child.Bounds,GraphicsUnit.Pixel);
        else g.Clear(Glass.Field);
    }
    protected override void Dispose(bool disposing){if(disposing)background?.Dispose();base.Dispose(disposing);}
}
internal sealed class GlassButton:Button {
    public string Glyph,KeyText="",Detail="";
    bool hot,pressed;
    public GlassButton(string glyph) {
        Glyph=glyph;FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;
        SetStyle(ControlStyles.Opaque|ControlStyles.OptimizedDoubleBuffer|ControlStyles.UserPaint,true);
        UseVisualStyleBackColor=false;BackColor=Glass.Field;Cursor=Cursors.Hand;
    }
    protected override void OnMouseEnter(EventArgs e){hot=true;Invalidate();base.OnMouseEnter(e);}
    protected override void OnMouseLeave(EventArgs e){hot=false;pressed=false;Invalidate();base.OnMouseLeave(e);}
    protected override void OnMouseDown(MouseEventArgs e){pressed=true;Invalidate();base.OnMouseDown(e);}
    protected override void OnMouseUp(MouseEventArgs e){pressed=false;Invalidate();base.OnMouseUp(e);}
    protected override void OnPaint(PaintEventArgs e) {
        var g=e.Graphics;GlassWindow.PaintUnder(this,g);Glass.Prepare(g);
        float scale=DeviceDpi/96f,w=Width/scale,h=Height/scale;g.ScaleTransform(scale,scale);
        Color ink=Enabled?Glass.White:Glass.Muted;
        bool action=Glyph=="overlay"||Glyph=="record";
        bool bare=Glyph=="close"||Glyph=="min"||Glyph=="plus";
        bool primary=Glyph=="new";
        float radius=action?Glass.PanelRadius:Glass.ControlRadius;
        float bx=action?5:2,by=action?3:2,bw=w-2*bx,bh=h-(action?11:4);
        if(action) {
            bool active=Text.StartsWith("Stop") || Text=="End session",blue=Glyph=="overlay";
            Glass.Pane(g,bx,by,bw,bh,radius,false,raised:true);
            Glass.Jewel(g,21,h/2-26,48,!blue,active);
            Glass.Icon(g,active?"stop":Glyph,32,h/2-15,26,ink);
            float kw=KeyText.Length<=3?38:KeyText.Length<12?82:100;
            Glass.Label(g,Text,81,18,w-kw-105,28,KeyText.Length>11?15.5f:18,ink,true);
            Glass.Label(g,Detail,81,45,w-kw-102,24,KeyText.Length>11?11.5f:13,Glass.A(226),false);
            var keyFill=Glass.C(0x414758);
            Glass.Box(g,w-kw-23,h/2-16,kw,27,Glass.InsetRadius,Glass.Matte?keyFill:Glass.A(32,0x10121f),Glass.Matte?keyFill:Glass.A(64,0x10121f),Glass.A(75));
            Glass.Label(g,KeyText,w-kw-23,h/2-17,kw,27,KeyText.Length<=3?13:11,ink,true,StringAlignment.Center);
        } else {
            if(!bare) Glass.Pane(g,bx,by,bw,bh,radius,false,primary,primary,raised:true);
            if(string.IsNullOrEmpty(Text))Glass.Icon(g,Glyph,w/2-9,h/2-9,18,ink);
            else {
                string icon=primary?"plus":Glyph;
                Glass.Icon(g,icon,13,h/2-9,18,ink);
                Glass.Label(g,Text,33,-1,w-37,h,13.5f,ink,true,StringAlignment.Center);
            }
        }
        if(Enabled && (hot || pressed)) {
            Color tint=pressed?Glass.A(39,0x16152a):Glyph=="close"?Glass.A(135,0xe74e6b):Glass.A(24);
            Glass.Box(g,bx,by,bw,bh,radius,tint,tint,Glass.A(0));
        }
        if(Focused && ShowFocusCues) Glass.Box(g,bx+2,by+2,bw-4,bh-4,radius-2,Glass.A(0),Glass.A(0),Glass.A(168));
    }
}
internal sealed class ModeButton:RadioButton {
    public ModeButton() {
        Appearance=Appearance.Button;FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;
        SetStyle(ControlStyles.UserPaint|ControlStyles.Opaque|ControlStyles.OptimizedDoubleBuffer,true);
        BackColor=Glass.Field;Cursor=Cursors.Hand;
    }
    protected override void OnPaint(PaintEventArgs e) {
        var g=e.Graphics;GlassWindow.PaintUnder(this,g);Glass.Prepare(g);float s=DeviceDpi/96f,w=Width/s,h=Height/s;g.ScaleTransform(s,s);
        if(Checked)Glass.Pane(g,1.5f,1.5f,w-3,h-3,Glass.InsetRadius,false,false,true);
        var ink=Enabled?(Checked?Glass.White:Glass.Muted):Glass.C(0x9196a6);
        Glass.Icon(g,Text.StartsWith("Timed")?"clock":"infinity",16,h/2-9,18,ink);
        Glass.Label(g,Text,39,0,w-39,h-1,14,ink,true);
        if(Focused && ShowFocusCues)Glass.Box(g,2,2,w-4,h-4,Glass.InsetRadius-.5f,Glass.A(0),Glass.A(0),Glass.Ice);
    }
}
internal sealed class ThemeOption:RadioButton {
    public ThemeOption(string name) {
        Text=name;AccessibleName=name+" theme";Appearance=Appearance.Button;
        FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;Cursor=Cursors.Hand;
        SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer,true);
        BackColor=Glass.Field;
    }
    protected override void OnPaint(PaintEventArgs e) {
        var g=e.Graphics;Glass.Prepare(g);float s=DeviceDpi/96f,w=Width/s,h=Height/s;g.ScaleTransform(s,s);
        g.Clear(Glass.Field);
        if(Checked) Glass.Pane(g,1.5f,1.5f,w-3,h-3,Glass.InsetRadius,false,false,true);
        else if(Enabled && ClientRectangle.Contains(PointToClient(MousePosition)))
            Glass.Box(g,1,1,w-2,h-2,Glass.InsetRadius,Glass.A(16),Glass.A(16),Glass.A(0));
        Glass.Label(g,Text,0,0,w,h-1,13,Enabled?(Checked?Glass.White:Glass.Muted):Glass.A(140),Checked,StringAlignment.Center);
        if(Focused && ShowFocusCues) Glass.Box(g,2,2,w-4,h-4,Glass.InsetRadius-.5f,Glass.A(0),Glass.A(0),Glass.Ice);
    }
    protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);Invalidate();}
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);Invalidate();}
}
internal sealed class Switch:CheckBox {
    readonly string glyph;
    public Switch(string glyph,string title,string detail){
        this.glyph=glyph;AccessibleName=title;AccessibleDescription=detail;
        Appearance=Appearance.Button;FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;
        SetStyle(ControlStyles.UserPaint|ControlStyles.Opaque|ControlStyles.OptimizedDoubleBuffer,true);
        BackColor=Glass.Field;Cursor=Cursors.Hand;
    }
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;GlassWindow.PaintUnder(this,g);Glass.Prepare(g);float s=DeviceDpi/96f,w=Width/s,h=Height/s;g.ScaleTransform(s,s);
        Glass.Icon(g,glyph,0,h/2-11,22,Glass.Muted);
        Glass.Label(g,AccessibleName,32,0,w-90,26,14,Glass.White,true);
        Glass.Label(g,AccessibleDescription,32,23,w-90,21,12.5f,Glass.Muted);
        Glass.Box(g,w-46,h/2-12,45,24,12,Checked?Glass.C(0x497eff):Glass.A(48,0),Checked?Glass.C(0xa66bff):Glass.A(28),Focused && ShowFocusCues?Glass.Ice:Glass.A(55),12);
        using(var b=new SolidBrush(Enabled?Glass.White:Glass.Muted))g.FillEllipse(b,w-(Checked?22:43),h/2-9,18,18);
    }
}
internal sealed class SecondsBox:NumericUpDown {
    public SecondsBox(){
        BorderStyle=BorderStyle.None;BackColor=Glass.Field;ForeColor=Glass.White;
        Font=new Font("Segoe UI Semibold",11);TextAlign=HorizontalAlignment.Center;
    }
    // Native UpDownBase repositions the editor after layout and on handle creation.
    // Our +/- buttons live outside this control, so let the editor fill its bounds.
    void FitEditor() {
        foreach(Control item in Controls){
            if(item is TextBox)item.SetBounds(0,0,ClientSize.Width,ClientSize.Height);
            else item.Visible=false;
        }
    }
    protected override void OnLayout(LayoutEventArgs e) {base.OnLayout(e);FitEditor();}
    protected override void OnHandleCreated(EventArgs e) {base.OnHandleCreated(e);FitEditor();}
    protected override void OnResize(EventArgs e) {base.OnResize(e);FitEditor();}
    protected override void OnPaint(PaintEventArgs e) {e.Graphics.Clear(Glass.Field);}
}
internal sealed class ProcessBox:ComboBox {
    public ProcessBox() {
        BackColor=Glass.Field;ForeColor=Glass.White;FlatStyle=FlatStyle.Flat;
        Font=new Font("Segoe UI",11);DropDownHeight=254;DrawMode=DrawMode.OwnerDrawFixed;
    }
    protected override void OnDrawItem(DrawItemEventArgs e) {
        if(e.Index<0 || e.Index>=Items.Count)return;
        var bg=(e.State&DrawItemState.Selected)!=0?Glass.C(0x545d97):Glass.Field;
        using(var b=new SolidBrush(bg))e.Graphics.FillRectangle(b,e.Bounds);
        TextRenderer.DrawText(e.Graphics,Items[e.Index].ToString(),Font,e.Bounds,Glass.White,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis);
    }
    protected override void WndProc(ref Message m) {
        base.WndProc(ref m);
        if(m.Msg!=0xf && m.Msg!=0x318)return;
        using(var g=m.Msg==0x318 && m.WParam!=IntPtr.Zero?Graphics.FromHdc(m.WParam):CreateGraphics()){
            Glass.Prepare(g);
            int arrow=SystemInformation.VerticalScrollBarWidth+4;
            using(var b=new SolidBrush(Glass.Field)) g.FillRectangle(b,Width-arrow,0,arrow,Height);
            using(var p=new Pen(Glass.Field,3))g.DrawRectangle(p,0,0,Width-1,Height-1);
            Glass.Icon(g,"down",Width-arrow,(Height-arrow)/2,arrow,Glass.Muted);
        }
    }
}
}
