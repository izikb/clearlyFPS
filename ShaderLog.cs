using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace clearlyFPS {
// One process per phase. A replacement and its translated shader can have the
// same hash. Cache lookups and pipeline counters do not identify shader results.
internal sealed class ShaderLog {
    internal sealed class Event {
        public string Status,Id,Stage,Name,Reason,Time;
        public int Line,Count;
    }
    internal sealed class Prep {
        public string Time;
        public int Frames,Draws;
        public double Ms;
    }
    public readonly List<Prep> Windows=new List<Prep>();
    readonly Dictionary<string,Event> rows=new Dictionary<string,Event>(StringComparer.OrdinalIgnoreCase);
    public IEnumerable<Event> Rows=>rows.Values.OrderBy(r=>r.Line);
    public int Unique(string status)=>rows.Values.Where(r=>r.Status==status).Select(r=>r.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count();
    public int Passed=>rows.Values.Where(r=>r.Status=="Translated" || r.Status=="Replaced").Select(r=>r.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count();
    public int Known,Line;
    public bool Recognized,Complete;
    public string Build,Commit,Gpu,Driver,FileName;
    public DateTimeOffset? First,Workers,Ready,FirstHeavy;
    public double Elapsed=-1,Progress=-1,Target=-1;
    readonly Dictionary<string,double> stats=new Dictionary<string,double>();
    public double this[string key]=>stats.TryGetValue(key,out var v)?v:-1;
    static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
    static readonly Regex Colors=new Regex(@"\x1b\[[\d;]*m");
    static readonly Regex Hash=new Regex(@"\b[0-9a-fA-F]{16}\b");
    static readonly Regex Fields=new Regex(@"\b([a-z_0-9]+)=(?:\x22([^\x22]*)\x22|([^\s]+))");
    static readonly Regex Timing=new Regex(@"times between presents over (\d+) frames");
    static readonly Regex Prepare=new Regex(@"\(([\d.]+) ms preparing:[^)]*\), (\d+) draws/frame");
    static readonly Regex KnownGroup=new Regex(@"shader: (\d+) of the title's \d+ compute programs without a DXIL part did not translate");
    static readonly Regex ProgressLine=new Regex(@"^(\d+) of (\d+), ([\d.]+) s");
    static readonly Regex Finished=new Regex(@"^pipelines\s+(\d+) of (\d+) made before the game");
    static readonly Regex Failure=new Regex(@"([A-Za-z0-9_.-]+) shader failed to compile");
    static readonly Regex Skip=new Regex(@"\bskipped shader ([0-9a-fA-F]{16})\b");
    string time;
    int frames;
    static string Clean(string value) {
        value=Regex.Replace(value??"", @"(?:[a-zA-Z]:[\\/]|\\\\)[^\r\n]*[\\/]", "");
        return new string(value.Where(c=>!char.IsControl(c)).Take(320).ToArray()).Trim();
    }
    static double Num(string v)=>double.TryParse(v,NumberStyles.AllowDecimalPoint,Inv,out var n) && n>=0 && n<=1e12?n:-1;
    void Add(string status,string id,string stage,string name,string why) {
        if(string.IsNullOrWhiteSpace(id))id=string.IsNullOrWhiteSpace(name)?"line "+Line:name;
        id=Clean(id);
        string key=status+"|"+id+"|"+name;
        if(!rows.TryGetValue(key,out var row)) {
            if(rows.Count>=200000)throw new InvalidDataException("Too many shader records. Choose one session.");
            rows.Add(key,row=new Event{Status=status,Id=id,Name=Clean(name),Stage=Clean(stage),Reason=Clean(why),Time=time,Line=Line});
        }
        row.Count++;
    }
    public void Read(TextReader reader) {
        string raw;
        while((raw=reader.ReadLine())!=null) {
            Line++;
            if(raw.Length>1024*1024)throw new InvalidDataException("A diagnostic line exceeds 1 MiB.");
            string s=raw.IndexOf('\x1b')<0?raw:Colors.Replace(raw,"");
            if(s.Length==0)continue;
            if(s.StartsWith("gpu ",StringComparison.Ordinal)) {
                var gpu=Regex.Match(s,@"^gpu\s+(.+?) \(vendor .*?driver ([^,]+)");
                if(gpu.Success){Gpu=Clean(gpu.Groups[1].Value);Driver=Clean(gpu.Groups[2].Value);}
            }
            if(s.StartsWith("leila ",StringComparison.Ordinal) && s.Contains("commit "))Commit=Regex.Match(s,@"commit ([a-f0-9]+)").Groups[1].Value;
            if(char.IsDigit(s[0]) && s.Contains(" of ") && s.EndsWith(" s",StringComparison.Ordinal)) {
                var p=ProgressLine.Match(s);
                if(p.Success) { Progress=Num(p.Groups[1].Value);Target=Num(p.Groups[2].Value);Elapsed=Num(p.Groups[3].Value); }
                continue;
            }
            if(s.StartsWith("pipelines ",StringComparison.Ordinal)) {
                var p=Finished.Match(s);
                if(p.Success) {
                    Progress=Num(p.Groups[1].Value);Target=Num(p.Groups[2].Value);
                    Complete=Progress>=0 && Progress==Target;Recognized=true;
                }
            }
            if(s.Contains("leila_gpu::"))Recognized=true;
            var split=s.IndexOf(' ');
            DateTimeOffset? at=null;
            if(split>=19 && split<40 && s[4]=='-' && DateTimeOffset.TryParse(s.Substring(0,split),Inv,DateTimeStyles.AssumeUniversal,out var dt)) {
                at=dt;First=First??dt;
            }
            time=at?.UtcDateTime.ToString("O",Inv)??"";
            if(s.Contains("times between presents over ")) {
                int.TryParse(Timing.Match(s).Groups[1].Value,out frames);continue;
            }
            if(s.Contains("draws/frame")) {
                var m=Prepare.Match(s);
                if(m.Success && frames>0 && frames<=100000 && int.TryParse(m.Groups[2].Value,out var draws) && Num(m.Groups[1].Value)>=0) {
                    Windows.Add(new Prep{Time=time,Ms=Num(m.Groups[1].Value),Frames=frames,Draws=draws});
                    if(draws>=2500)FirstHeavy=FirstHeavy??at;
                }
                frames=0;continue;
            }
            if(!(s.Contains("shader") || s.Contains("pipeline") || s.Contains("leila build ")))continue;
            var fields=new Dictionary<string,string>();
            foreach(Match pair in Fields.Matches(s)) {
                string key=pair.Groups[1].Value;
                if(!fields.ContainsKey(key))fields[key]=pair.Groups[2].Success?pair.Groups[2].Value:pair.Groups[3].Value;
            }
            string Get(string k)=>fields.TryGetValue(k,out var value)?value:"";
            void Save(string keys,string prefix="") {
                foreach(string k in keys.Split(' '))if(Num(Get(k))>=0)stats[prefix+k]=Num(Get(k));
            }
            if(s.Contains("leila build "))Build=Clean(Get("build"));
            if(s.Contains("host pipeline workers: started")){Workers=Workers??at;Save("workers");}
            if(s.Contains("every queued one is made")) {
                Ready=Ready??at;
                Save("made loaded_with_blob skipped_with_blob created_without_blob manifest_skipped shader_cache_hits shader_cache_misses translating_s waiting_for_translations_s pipeline_queue_peak");
            }
            if(s.Contains("held until every queued pipeline"))Save("ms","hold_");
            if(s.Contains("shader replacements: folder read"))Save("usable refused","files_");
            if(s.Contains("pipeline blobs since the start"))Save("loaded_with_blob made_without no_entry damaged refused write_failed","blobs_");
            if(s.Contains("blocked_ms_total="))Save("blocked_ms_total created_in_play created_in_play_compiled compiled_longest_ms created_in_play_from_blob short_wait_episodes");
            if(s.Contains("waited for its pipeline in play")) {
                Add("Pipeline wait",Get("pso"),"","Frame "+Get("frame"),Get("ms")+" ms wait, "+Get("driver_ms")+
                    " ms driver, "+Get("translations_ms")+" ms translation, "+Get("blob_read_ms")+" ms blob read");
                continue;
            }
            if(s.Contains("pipeline: left out")) {
                var reason=Get("reason");
                Add("Excluded pipeline",Get("pipeline"),"","",reason);
                if(reason.StartsWith("AMD amdxc64 breakable-glass prepass crash workaround",StringComparison.Ordinal))
                    Add("Mapped exclusion","cad3ecfdcdcf2a7d","pixel","Breakable-glass alpha prepass","Kern 6 source mapping from pipeline reason. Translation outcome unknown.");
                continue;
            }
            var skip=Skip.Match(s);
            if(skip.Success){Add("Skipped",skip.Groups[1].Value,Get("stage"),Get("name"),"Explicit shader skip in draw log");continue;}
            if(s.Contains("without a DXIL part did not translate")) {
                if(int.TryParse(KnownGroup.Match(s).Groups[1].Value,out var n) && n<=100000)Known+=n;
                continue;
            }
            string id=Get("hash"),stage=Get("stage"),name=Get("name");
            if(id.Equals("191ecaed66eea3b1",StringComparison.OrdinalIgnoreCase) && s.Contains("shader replacement skipped")) {
                stage="compute";name="Shadow replacement";
            }
            if(s.Contains(" file=")) {
                var path=Regex.Match(s,@" file=\x22?(.+?)(?:\x22| size=| hash=| stage=|$)").Groups[1].Value;
                name=path.Substring(Math.Max(path.LastIndexOf('/'),path.LastIndexOf('\\'))+1);
                if(id=="")id=Hash.Match(name).Value;
                if(stage=="")stage=Regex.Match(name,@"\.([a-z]+)\.dxil").Groups[1].Value;
            }
            if(s.Contains("shader: translated"))Add("Translated",id,stage,name,"Translation succeeded");
            else if(s.Contains("shader replaced "))Add("Replaced",id,stage,name,"Replacement applied");
            else if(s.Contains("shader: does not translate")) {
                string reason=s.Contains(" error=")?s.Substring(s.IndexOf(" error=",StringComparison.Ordinal)+7):"Translation failed";
                Add(s.Contains("replacement is used without")?"Fallback":s.Contains("known, harmless")?"Known failure":"Failed",id,stage,name,reason);
            } else if(s.Contains("shader replacement") && (s.Contains("refused:") || s.Contains("shader replacement skipped") || s.Contains("shader replacement not used"))) {
                string reason=s.Substring(s.IndexOf("shader replacement",StringComparison.Ordinal));
                int cut=reason.IndexOfAny(new[]{'\r','\n'});
                foreach(var k in new[]{" file="," hash="," stage="}) {
                    int i=reason.IndexOf(k,StringComparison.Ordinal);
                    if(i>=0 && (cut<0 || i<cut))cut=i;
                }
                Add(reason.Contains("refused:")?"Refused replacement":"Skipped replacement",id,stage,name,cut<0?reason:reason.Substring(0,cut));
            } else if(s.Contains("shader failed to compile")) {
                string shader=Failure.Match(s).Groups[1].Value;
                Add("Failed",id,stage,shader,"Compilation failed");
            }
        }
    }
}
}
