using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace clearlyFPS {
internal sealed partial class ShaderReport {
    static bool Issue(ShaderLog.Event e)=>e.Status!="Replaced" && e.Status!="Translated";
    public int Pages=>1+(Phases.Sum(s=>s.Rows.Count(Issue))+7)/8;
    public byte[] Render(int page=0) {
        using(var image=new Bitmap(4200,2400,PixelFormat.Format24bppRgb))
        using(var bytes=new MemoryStream()) {
            image.SetResolution(300,300);
            using(var g=Graphics.FromImage(image)) {
                g.PageUnit=GraphicsUnit.Pixel;g.ScaleTransform(5,5);
                Glass.Prepare(g);Glass.Backdrop(g,840,480);
                Draw(g,page);
            }
            image.Save(bytes,ImageFormat.Png);
            return bytes.ToArray();
        }
    }
    void Draw(Graphics g,int page) {
        var log=Main;
        var lilac=Glass.C(0xc8a7ff);
        void Label(string t,int x,int y,int width,float size,Color color,bool bold=false,bool end=false) =>
            Glass.Label(g,t,x,y,width,24,size,color,bold,end?StringAlignment.Far:StringAlignment.Near);
        Glass.Logo(g,24,14,32);
        Label(page==0?"Leila   /   Shader diagnostics":"Leila   /   Shader and pipeline events",68,6,390,18,Glass.White,true);
        Label((log.Gpu??"Adapter unavailable")+"   ·   "+(log.Driver??"Driver unavailable"),68,27,404,12,Glass.Muted);
        Label((log.Build??"Build unavailable")+(string.IsNullOrEmpty(log.Commit)?"":"   ·   "+log.Commit),462,6,355,14,Glass.White,true,true);
        Label(log.FileName,470,27,347,12,Glass.Muted,false,true);
        if(page>0) {
            Glass.Pane(g,20,60,800,382,dark:true);
            Label("Phase",34,69,70,12,Glass.Ice,true);
            Label("Outcome",110,69,150,12,Glass.Ice,true);
            Label("Shader or pipeline ID",267,69,272,12,Glass.Ice,true);
            Label("Name or file",540,69,245,12,Glass.Ice,true);
            Label("Hits",766,69,40,12,Glass.Ice,true,true);
            int j=0;
            foreach(var item in Phases.SelectMany(p=>p.Rows.Where(Issue).Select(r=>new{p,r})).Skip((page-1)*8).Take(8)) {
                int y=95+42*j++;
                var e=item.r;
                Label(Phase(item.p),34,y,74,12,Glass.Muted);
                Label(e.Status,110,y,154,12,lilac,true);
                Label(e.Id,267,y,270,12,Glass.White,true);
                Label(e.Name,540,y,222,12,Glass.White);
                Label(N(e.Count),762,y,44,12,Glass.White,true,true);
                Label((e.Stage.Length>0?e.Stage+"   ·   ":"")+e.Reason,110,y+17,695,11,Glass.Muted);
            }
            Label("Full reasons and source line numbers in shaders.csv",24,448,640,12,Glass.Muted);
            Label("Events   "+page+" / "+(Pages-1),670,448,143,12,Glass.White,true,true);
            return;
        }
        void Tile(int i,string key,string value,string sub,Color accent) {
            int x=20+i*202;
            Glass.Pane(g,x,60,194,84,raised:true);
            Label(key,x+13,65,170,13,accent,true);
            Glass.Label(g,value,x+12,87,170,30,24,Glass.White,true);
            Label(sub,x+13,115,172,11,Glass.Muted);
        }
        Tile(0,"Passed  ·  observed",log.Passed==0?"—":N(log.Passed),log.Unique("Translated")==0?
            N(log.Unique("Replaced"))+" replaced   /   no trace":N(log.Unique("Translated"))+" translated   /   "+N(log.Unique("Replaced"))+" replaced",Glass.Ice);
        Tile(1,"Failed  ·  unexpected",N(log.Unique("Failed")),"Known group   "+N(Math.Max(log.Known,log.Unique("Known failure"))),lilac);
        Tile(2,"Skipped  ·  explicit",N(log.Unique("Skipped")),"Mapped exclusions   "+N(log.Unique("Mapped exclusion")),Glass.Ice);
        Tile(3,"Pipelines excluded",N(log.Unique("Excluded pipeline")),"Cached skips   "+N(log["skipped_with_blob"]),lilac);
        void Section(int x,int y,string title,string[] keys,string[] values) {
            Glass.Pane(g,x,y,394,134,dark:true);
            Label(title,x+14,y+7,360,14,Glass.Ice,true);
            for(int i=0;i<keys.Length;i++) {
                Label(keys[i],x+14,y+32+i*23,215,12,Glass.Muted);
                Label(values[i],x+218,y+32+i*23,161,12,Glass.White,true,true);
            }
        }
        var p=Preload;
        Section(20,155,"Startup   /   Wall time",new[]{"Preload"+(Game!=null && p!=null?"  ·  inferred":""),"Pipeline workers to input ready","Render phase hold","First log to 2,500+ draw window"},
            new[]{p==null?"—":N(p.Elapsed," s")+(p.Complete?"":"  ·  incomplete"),Seconds(log.Workers,log.Ready),N(log["hold_ms"]," ms"),Seconds(log.First,log.FirstHeavy)});
        Section(426,155,"Shader cache   /   At input ready",new[]{"Cache hits  /  misses","Hit rate","Translation worker time","Peak pipeline queue"},
            new[]{N(log["shader_cache_hits"])+"   /   "+N(log["shader_cache_misses"]),Ratio(log),N(log["translating_s"]," s"),N(log["pipeline_queue_peak"])});
        var heavy=log.Windows.Where(w=>w.Draws>=2500).ToList();
        Section(20,300,"Preparation   /   Per frame",new[]{"Mean across logged frames","Mean at 2,500+ draws","Peak window at 2,500+ draws","Heavy windows  /  all windows"},
            new[]{Mean(log.Windows),Mean(heavy),Peak(heavy),N(heavy.Count)+"   /   "+N(log.Windows.Count)});
        Section(426,300,"Runtime   /   Last reported counters",new[]{"Pipelines created in play","Compiled in play","Pipeline blocking time","Replacements refused  /  skipped"},
            new[]{N(log["created_in_play"]),N(log["created_in_play_compiled"]),N(log["blocked_ms_total"]," ms"),N(log.Unique("Refused replacement"))+"   /   "+N(log.Unique("Skipped replacement"))});
        Label(Phase(log)+" counts use observed IDs. Release logs can omit translations. See shaders.csv for details.",23,443,798,12,Glass.Muted);
    }
}

internal sealed partial class Dashboard {
    internal static readonly Keys ShaderShortcut=Keys.Control|Keys.Shift|Keys.F10;
    internal Func<Form,string> PickShaderLog=owner=>{
        using(var pick=new OpenFileDialog{Title="Leila diagnostics   /   Select a game log, preload log or ZIP",
            Filter="Leila logs and ZIPs|*.log;*.zip;*.txt",CheckFileExists=true,RestoreDirectory=true,
            InitialDirectory=AutoPair.LogFolders(null).OrderByDescending(Directory.GetLastWriteTimeUtc).FirstOrDefault()})
            return pick.ShowDialog(owner)==DialogResult.OK?pick.FileName:null;
    };
    void EnableDiagnostics(Form window,Func<Result> current,Func<bool> busy) {
        window.KeyPreview=true;
        window.KeyDown+=(sender,key)=>{
            if(key.KeyData!=ShaderShortcut)return;
            key.SuppressKeyPress=true;
            if(!busy())OpenDiagnostics(window,current());
        };
    }
    internal Action<Form> DiagnosticPrepared;
    async void OpenDiagnostics(Form owner,Result source) {
        if(choosing || closing || live?.Recording==true || live?.Saving==true)return;
        choosing=true;
        var prior=owner.Cursor;
        try {
            owner.Cursor=Cursors.WaitCursor;
            if(source!=null && source.ShaderSource==null && source.GameLog==null && AutoPair.Eligible(source.Game))
                source=await Task.Run(()=>AutoPair.TryFind(source,clearlyFPS.Capture.Root))??source;
            if(owner.IsDisposed || closing)return;
            var path=source?.ShaderSource??source?.GameLog;
            string member=source?.ShaderMember;
            if(!File.Exists(path)){owner.Cursor=prior;path=PickShaderLog(owner);member=null;}
            if(path==null)return;
            owner.Cursor=Cursors.WaitCursor;
            var data=await Task.Run(()=>{
                var result=ShaderReport.Read(path,member);
                result.Export(Path.Combine(clearlyFPS.Capture.Root,"Diagnostics"));
                return result;
            });
            if(!owner.IsDisposed && !closing){owner.Cursor=prior;ShowDiagnostics(owner,data);}
        }catch(Exception ex) {
            if(!closing && !owner.IsDisposed)MessageBox.Show(owner,ex.Message,"Could not read Leila diagnostics",MessageBoxButtons.OK,MessageBoxIcon.Information);
        }finally{
            choosing=false;
            if(!owner.IsDisposed)owner.Cursor=prior;
        }
    }
    void ShowDiagnostics(Form owner,ShaderReport data) {
        using(var box=new GlassWindow(840,588){Text="Leila diagnostics",Icon=Icon,StartPosition=FormStartPosition.CenterParent}) {
            var title=TextAt(box,"Leila diagnostics",24,3,192,37,10,dim,true);
            TextAt(box,"4,200 × 2,400   ·   300 PPI",225,3,288,37,9.5f,dim);
            var picture=Put(box,new PictureBox{SizeMode=PictureBoxSizeMode.Zoom},0,44,840,480);
            var close=ActionAt(box,"",787,5,34,34,box.Close,"close");
            close.AccessibleName="Close diagnostics";box.CancelButton=close;
            int page=0,pages=data.Pages;
            byte[] bytes=null;
            GlassButton back=null,next=null;
            back=ActionAt(box,"Back",21,535,103,42,()=>Safe(()=>Show(page-1)),"min");
            next=ActionAt(box,"Events",133,535,113,42,()=>Safe(()=>Show(page+1)),"analysis");
            void Show(int index) {
                var png=index==0?File.ReadAllBytes(Path.Combine(data.Folder,"diagnostics.png")):data.Render(index);
                using(var input=new MemoryStream(png))
                using(var image=Image.FromStream(input)) {
                    var old=picture.Image;
                    picture.Image=new Bitmap(image,picture.Width,picture.Height);
                    old?.Dispose();
                }
                bytes=png;page=index;
                title.Text=index==0?"Leila diagnostics":"Events   "+index+" / "+(pages-1);
                next.Text=index==0?"Events":"Next";next.Enabled=index<pages-1;back.Enabled=index>0;
            }
            picture.Disposed+=(s,e)=>picture.Image?.Dispose();
            void Safe(Action action) {
                try{action();}catch(Exception e){MessageBox.Show(box,e.Message,"Diagnostics");}
            }
            ActionAt(box,"Copy image",264,535,134,42,()=>Safe(()=>{
                using(var stream=new MemoryStream(bytes))using(var img=Image.FromStream(stream))CopyReport(img);
            }),"copy");
            ActionAt(box,"Save image…",407,535,145,42,()=>Safe(()=>{
                var path=ChooseImagePath(box,page==0?"Leila-diagnostics.png":"Leila-events-"+page+".png");
                if(path!=null)File.WriteAllBytes(path,bytes);
            }),"save");
            ActionAt(box,"Open logs",561,535,134,42,()=>Safe(()=>Process.Start(new ProcessStartInfo(data.Folder){UseShellExecute=true})));
            ActionAt(box,"Done",704,535,113,42,box.Close,"close");
            box.ResumeLayout(true);
            Show(0);DiagnosticPrepared?.Invoke(box);box.ShowDialog(owner);
        }
    }
}
}
