using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace clearlyFPS {
internal sealed partial class ShaderReport {
    public ShaderLog Game,Preload;
    public string Folder,PairNote="";
    public ShaderLog Main=>Game??Preload;
    internal IEnumerable<ShaderLog> Phases=>new[]{Game,Preload}.Where(s=>s!=null);
    static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
    static string N(double n,string units="")=>n<0?"—":n.ToString("#,0.###",Inv)+units;
    static string Seconds(DateTimeOffset? a,DateTimeOffset? b)=>a.HasValue && b.HasValue?N(Math.Round((b.Value-a.Value).TotalSeconds,2)," s"):"—";
    static string Stamp(string name,string kind) => Regex.Match(name,"^"+kind+@"-(\d{9,11})(?:\.err)?\.log$",RegexOptions.IgnoreCase).Groups[1].Value;
    sealed class Input {
        public string Name,Path;
        public ZipArchiveEntry Entry;
        public void Read(ShaderLog data) {
            const long limit=256L*1024*1024;
            if(Entry!=null) {
                if(Entry.Length>limit)throw new InvalidDataException("Each diagnostic log must be under 256 MiB.");
                using(var r=new CaptureArchive.Lines(Entry))data.Read(r);
            } else {
                using(var stream=new FileStream(Path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                using(var r=new StreamReader(stream)) {
                    if(stream.Length>limit)throw new InvalidDataException("Each diagnostic log must be under 256 MiB.");
                    data.Read(r);
                }
            }
        }
    }
    internal static ShaderReport Read(string path,string member=null) {
        var report=new ShaderReport();
        if(Path.GetExtension(path).Equals(".zip",StringComparison.OrdinalIgnoreCase)) {
            using(var stream=File.OpenRead(path))
            using(var zip=new ZipArchive(stream,ZipArchiveMode.Read)) {
                if(zip.Entries.Count>4096)throw new InvalidDataException("Choose a ZIP with one session.");
                var all=zip.Entries.Where(e=>e.Length>0 && !e.FullName.StartsWith("__MACOSX/"))
                    .Select(e=>new Input{Name=e.FullName.Replace('\\','/').Split('/').Last(),Entry=e}).ToList();
                var games=all.Where(f=>member!=null?f.Entry.FullName==member:Stamp(f.Name,"game")!="").ToArray();
                if(member==null && games.Length==0)games=all.Where(f=>f.Name.EndsWith(".log",StringComparison.OrdinalIgnoreCase)
                    && Stamp(f.Name,"preload")=="" && !f.Name.Equals("engine.log",StringComparison.OrdinalIgnoreCase)).ToArray();
                if(member==null && games.Length==0 && all.Where(f=>Stamp(f.Name,"preload")!="").Select(f=>Stamp(f.Name,"preload")).Distinct().Count()==1)
                    games=all.Where(f=>Stamp(f.Name,"preload")!="").Take(1).ToArray();
                if(games.Length!=1)throw new InvalidDataException("Use a ZIP with one game log or open the matched FPS report first.");
                report.Load(games[0],all);
            }
        } else {
            Input Local(string f)=>new Input{Name=Path.GetFileName(f),Path=f};
            var target=Local(Path.GetFullPath(path));
            var all=Directory.EnumerateFiles(Path.GetDirectoryName(target.Path),"*.log")
                .Select(Local).Where(f=>Stamp(f.Name,"preload")!="" || Stamp(f.Name,"game")!="").ToList();
            report.Load(target,all);
        }
        if(!report.Main.Recognized && !(report.Preload!=null && report.Game==null && report.Preload.Target>=0))
            throw new InvalidDataException("No Leila GPU events found. Select a Leila game log or preload log.");
        return report;
    }
    void Load(Input target,List<Input> all) {
        var stamp=Stamp(target.Name,"preload");
        ShaderLog Pair(string key) {
            var set=all.Where(f=>Stamp(f.Name,"preload")==key).OrderBy(f=>f.Name.EndsWith(".err.log",StringComparison.OrdinalIgnoreCase)).ToArray();
            if(set.Length==0 || set.GroupBy(f=>f.Name,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()>1))
                throw new InvalidDataException("Ambiguous preload logs. Keep one pair per timestamp.");
            var p=new ShaderLog{FileName=string.Join(" + ",set.Select(f=>f.Name))};
            foreach(var f in set){p.Line=0;f.Read(p);}
            return p;
        }
        if(stamp!=""){Preload=Pair(stamp);PairNote="Selected preload";return;}
        Game=new ShaderLog{FileName=target.Name};
        target.Read(Game);
        PairNote="No verified preload pair";
        if(!long.TryParse(Stamp(target.Name,"game"),out long launch) || Game["made"]<0)return;
        // Do not carry an old preload through a later launch. Require completion,
        // a close timestamp and the same pipeline count, even in copied ZIPs.
        var prior=all.Select(f=>long.TryParse(Stamp(f.Name,"preload"),out long n)?n:0)
            .Where(t=>t>0 && t<=launch && launch-t<=86400).DefaultIfEmpty().Max();
        if(prior==0 || all.Any(f=>long.TryParse(Stamp(f.Name,"game"),out long n) && n>=prior && n<launch))return;
        try {
            var p=Pair(prior.ToString(Inv));
            double gap=launch-prior-p.Elapsed;
            if(!p.Complete || p.Target!=Game["made"] || p.Elapsed<0 || gap< -2 || gap>120 ||
               (Game.Gpu!=null && p.Gpu!=null && Game.Gpu!=p.Gpu) ||
               (Game.Build!=null && p.Build!=null && Game.Build!=p.Build))return;
            Preload=p;PairNote="Inferred from launch time and pipeline count";
        } catch(Exception e) when(e is IOException || e is InvalidDataException || e is UnauthorizedAccessException) {
            PairNote="Companion preload unreadable or ambiguous";
        }
    }
    static string Cell(string s) {
        s=s??"";
        if(s.TrimStart().Length>0 && "=+-@".Contains(s.TrimStart()[0]))s="'"+s;
        return "\""+s.Replace("\"","\"\"")+"\"";
    }
    internal string Phase(ShaderLog s)=>s==Game?"Game":"Preload";
    static string Mean(IEnumerable<ShaderLog.Prep> rows) {
        double frames=rows.Sum(r=>(double)r.Frames);
        return frames>0?N(Math.Round(rows.Sum(r=>r.Ms*r.Frames)/frames,2)," ms"):"—";
    }
    static string Peak(IEnumerable<ShaderLog.Prep> rows)=>N(rows.Select(r=>r.Ms).DefaultIfEmpty(-1).Max()," ms");
    static string Ratio(ShaderLog log) {
        double h=log["shader_cache_hits"],m=log["shader_cache_misses"];
        return h<0 || m<0 || h+m==0?"—":N(Math.Round(h*100/(h+m),1),"%");
    }
    internal static IEnumerable<KeyValuePair<string,string>> Metrics(ShaderLog s) {
        var w=s.Windows;
        var heavy=w.Where(r=>r.Draws>=2500).ToList();
        return new Dictionary<string,string>{
            {"Build",s.Build??"—"},{"Commit",s.Commit??"—"},{"GPU",s.Gpu??"—"},{"Driver",s.Driver??"—"},
            {"Passed (observed unique translations or applied replacements)",N(s.Passed)},
            {"Translation successes logged",N(s.Unique("Translated"))},{"Applied replacements",N(s.Unique("Replaced"))},
            {"Failed (identified, excluding known group)",N(s.Unique("Failed"))},
            {"Known no-DXIL failures (reported group)",N(s.Known)},{"Known failures identified",N(s.Unique("Known failure"))},
            {"Shader skips (explicit)",N(s.Unique("Skipped"))},{"Refused replacements",N(s.Unique("Refused replacement"))},
            {"Skipped replacements",N(s.Unique("Skipped replacement"))},{"Fallbacks",N(s.Unique("Fallback"))},
            {"Excluded pipelines",N(s.Unique("Excluded pipeline"))},{"Mapped shader exclusions",N(s.Unique("Mapped exclusion"))},
            {"Preload progress",N(s.Progress)+" / "+N(s.Target)},{"Preload last progress",N(s.Elapsed," s")},
            {"Workers to input ready",Seconds(s.Workers,s.Ready)},{"First log to input ready",Seconds(s.First,s.Ready)},
            {"First log to first 2500+ draw window end",Seconds(s.First,s.FirstHeavy)},
            {"Shader cache hit rate at input ready",Ratio(s)},{"Prep mean per frame",Mean(w)},{"Prep peak window",Peak(w)},
            {"Prep mean at 2500+ draws",Mean(heavy)},{"Prep peak window at 2500+ draws",Peak(heavy)}
        };
    }
    public void Export(string root) {
        Folder=Path.Combine(root,"Leila-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N").Substring(0,8));
        Directory.CreateDirectory(Folder);
        using(var notes=new StreamWriter(Path.Combine(Folder,"diagnostics.txt"),false,Encoding.UTF8))
        using(var csv=new StreamWriter(Path.Combine(Folder,"shaders.csv"),false,Encoding.UTF8))
        using(var prep=new StreamWriter(Path.Combine(Folder,"preparation.csv"),false,Encoding.UTF8)) {
            notes.WriteLine("clearlyFPS   /   Leila GPU diagnostics     "+PairNote);
            notes.WriteLine("Whole source logs. Counts cover observed IDs per outcome. A zero means no such records were seen.");
            notes.WriteLine("Group totals can overlap named failures. Rejected replacements may still run translated code.");
            notes.WriteLine("Cache activity and excluded pipeline IDs are separate from individual shader outcomes.");
            notes.WriteLine("Frame preparation uses frame-weighted window means. Peaks are the longest window averages.");
            notes.WriteLine("Counters are last logged snapshots. Translation seconds are worker time.");
            notes.WriteLine("Pipeline waits are sampled by Leila. Repeated events show the first recorded reason and time.");
            csv.WriteLine("Phase,Outcome,HashOrID,Stage,NameOrFile,Reason,FirstUTC,FirstLine,Occurrences");
            prep.WriteLine("Phase,WindowEndUTC,Frames,DrawsPerFrame,MeanPreparationMs");
            foreach(var s in Phases) {
                notes.WriteLine("\r\n"+Phase(s)+"   /   "+s.FileName);
                foreach(var pair in Metrics(s))notes.WriteLine("{0,-52} {1}",pair.Key,pair.Value);
                foreach(string key in "workers files_usable files_refused made loaded_with_blob skipped_with_blob created_without_blob manifest_skipped shader_cache_hits shader_cache_misses translating_s waiting_for_translations_s pipeline_queue_peak hold_ms blobs_loaded_with_blob blobs_made_without blobs_no_entry blobs_damaged blobs_refused blobs_write_failed blocked_ms_total created_in_play created_in_play_compiled compiled_longest_ms created_in_play_from_blob short_wait_episodes".Split(' '))
                    if(s[key]>=0)notes.WriteLine("{0,-52} {1}",key,N(s[key]));
                foreach(var r in s.Rows)csv.WriteLine(string.Join(",",new[]{Phase(s),r.Status,r.Id,r.Stage,r.Name,r.Reason,r.Time}.Select(Cell))+","+r.Line+","+r.Count);
                foreach(var w in s.Windows)prep.WriteLine(string.Format(Inv,"{0},{1},{2},{3},{4}",Phase(s),w.Time,w.Frames,w.Draws,w.Ms));
            }
        }
        File.WriteAllBytes(Path.Combine(Folder,"diagnostics.png"),Render());
    }
}
}
