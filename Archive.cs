using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace clearlyFPS {
internal static class CaptureArchive {
    static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
    internal static DateTime Start(IEnumerable<string> lines,out bool precise) {
        precise=false;
        var header=lines.Take(3).ToArray();
        if(header.Length<2 || !header[0].StartsWith("clearlyFPS",StringComparison.Ordinal))return default;
        const string prefix="Capture start UTC    ";
        if(header.Length>=3 && header[2].StartsWith(prefix,StringComparison.Ordinal) &&
            DateTime.TryParseExact(header[2].Substring(prefix.Length),"O",Inv,DateTimeStyles.RoundtripKind,out var utc)
            && utc.Kind==DateTimeKind.Utc) {
            precise=true;return utc.ToLocalTime();
        }
        return header[1].Length>=26 && DateTimeOffset.TryParseExact(header[1].Substring(0,26),"yyyy-MM-dd HH:mm:ss zzz",
            Inv,DateTimeStyles.None,out var time)?time.LocalDateTime:default;
    }
    // Read members in place. Archive names are never used as filesystem paths.
    internal sealed class Lines : TextReader {
        readonly StreamReader reader;
        readonly char[] buffer=new char[16384];
        int pos,length;
        long remaining;
        public Lines(ZipArchiveEntry entry) {
            remaining=entry.Length;
            reader=new StreamReader(entry.Open());
        }
        public override string ReadLine() {
            System.Text.StringBuilder tail=null;
            for(;;) {
                if(pos==length) {
                    pos=0;length=reader.Read(buffer,0,buffer.Length);
                    if(length==0)return tail?.ToString().TrimEnd('\r');
                    if((remaining-=length)<0)throw new InvalidDataException("Invalid ZIP member length.");
                }
                int end=Array.IndexOf(buffer,'\n',pos,length-pos);
                if(end>=0 && tail==null) {
                    var s=new string(buffer,pos,end-pos);pos=end+1;return s.TrimEnd('\r');
                }
                if(tail==null)tail=new System.Text.StringBuilder();
                tail.Append(buffer,pos,(end<0?length:end)-pos);
                if(tail.Length>1024*1024)throw new InvalidDataException("Log line exceeds 1 MiB.");
                if(end>=0){pos=end+1;return tail.ToString().TrimEnd('\r');}
                pos=length;
            }
        }
        public IEnumerable<string> All() {
            string line;while((line=ReadLine())!=null)yield return line;
        }
        protected override void Dispose(bool disposing){if(disposing)reader.Dispose();base.Dispose(disposing);}
    }
    public static Result Read(string path,string folder) {
        using(var stream=File.OpenRead(path))
        using(var zip=new ZipArchive(stream,ZipArchiveMode.Read)) {
            if(zip.Entries.Count>4096)throw new InvalidDataException("Too many entries. Zip just the capture and its game log.");
            string Key(ZipArchiveEntry e)=>e.FullName.Replace('\\','/').ToLowerInvariant();
            string Name(ZipArchiveEntry e)=>Key(e).Split('/').Last();
            var entries=zip.Entries.Where(e=>e.Length>0 && !Key(e).StartsWith("__macosx/") && !Name(e).StartsWith("._")).ToArray();
            var frames=entries.Where(e=>Name(e)=="frames.csv").ToArray();
            if(frames.Length!=1)throw new InvalidDataException("Include one clearlyFPS capture folder containing frames.csv and summary.txt.");
            var frame=frames[0];
            string dir=Key(frame).Substring(0,Key(frame).Length-"frames.csv".Length);
            var summaries=entries.Where(e=>Key(e)==dir+"summary.txt").ToArray();
            if(summaries.Length==0)summaries=entries.Where(e=>Name(e)=="summary.txt").ToArray();
            bool precise=false;
            DateTime start=default;
            if(summaries.Length>1)throw new InvalidDataException("Multiple summaries. Keep the matching summary.txt beside frames.csv.");
            if(summaries.Length==1) {
                using(var reader=new Lines(summaries[0]))start=Start(reader.All(),out precise);
            } else {
                string parent=dir.TrimEnd('/').Split('/').Last();
                if(parent.Length>=16 && parent[15]=='_')
                    DateTime.TryParseExact(parent.Substring(0,15),"yyyyMMdd-HHmmss",Inv,DateTimeStyles.AssumeLocal,out start);
            }
            if(summaries.Length==1 && start==default)throw new InvalidDataException("The summary has no valid capture time. Include the original clearlyFPS summary.txt.");
            var logs=entries.Where(e=>(Name(e).EndsWith(".log") || Name(e).EndsWith(".txt")) &&
                Name(e)!="summary.txt" && Name(e)!="engine.log").ToArray();
            long budget=1536L*1024*1024;
            var usage=entries.SingleOrDefault(e=>Key(e)==dir+"usage.csv");
            var focus=entries.SingleOrDefault(e=>Key(e)==dir+"focus.csv");
            foreach(var entry in logs.Append(frame).Concat(new[]{usage,focus}.Where(e=>e!=null)))
                if(entry.Length<0 || (budget-=entry.Length)<0)throw new InvalidDataException("Archive exceeds 1.5 GiB of log data. Include a single session.");
            var games=new List<List<LogWindow>>();
            foreach(var entry in logs) {
                using(var reader=new Lines(entry)) {
                    var rows=LogImport.ParseGame(reader.All());
                    if(rows.Count>0){rows[0].Source=path;rows[0].Member=entry.FullName;}
                    if(rows.Any(w=>w.End!=default && w.Draws>=0))games.Add(rows);
                }
            }
            if(games.Count==0)throw new InvalidDataException("Include the timestamped game log with frame timings and draw counts from the same session.");
            using(var counters=usage==null?null:new Lines(usage))
            using(var spans=focus==null?null:new Lines(focus))
            using(var reader=new Lines(frame)) {
                var data=Telemetry.Read(counters);
                data.ReadFocus(spans);
                var result=Reports.Save(folder,"Capture",0,start,"ZIP import","",null,games.ToArray(),precise,reader,frame.LastWriteTime.LocalDateTime,telemetry:data);
                DetailPlot.SaveRanges(result);
                return result;
            }
        }
    }

    sealed class Period {
        public int N,Draws;
        public double From,To,Busy;
    }
    // All comparisons use elapsed seconds from the UTC anchor, including across DST changes.
    internal static List<int> Align(List<double> times,ref DateTime started,bool precise,List<LogWindow>[] sources,ref string note,bool estimated,bool automatic=false,Action<LogWindow> onMatch=null,List<Telemetry.BusyWindow> busy=null) {
        for(int i=0;i<times.Count;i++)
            if(times[i]>31536000 || (i>0 && times[i]<times[i-1]))throw new InvalidDataException("The capture needs ordered frame timestamps.");
        if(times.Last()<=0)throw new InvalidDataException("No valid frame timestamps.");
        var anchor=started.ToUniversalTime();
        int After(double seconds) {
            int lo=0,hi=times.Count;
            while(lo<hi) {
                int mid=lo+(hi-lo)/2;
                if(times[mid]<=seconds+1e-8)lo=mid+1;else hi=mid;
            }
            return lo;
        }
        List<int> chosen=null;
        string info=null;
        double chosenOffset=0;
        foreach(var source in sources) {
            var periods=new List<Period>();
            foreach(var row in source.Where(w=>w.End!=default && w.Draws>=0).OrderBy(w=>w.End.ToUniversalTime())) {
                double end=(row.End.ToUniversalTime()-anchor).TotalSeconds;
                double begin=end-row.Duration/1000;
                if(end<=(estimated?-6:0) || begin>=times.Last()+(estimated?3:1))continue;
                if(periods.Count>0) {
                    double last=periods.Last().To;
                    // Rounded window FPS can leave millisecond gaps. Preserve genuine gaps.
                    if(Math.Abs(begin-last)<.015)begin=last;
                    if(begin<last-.015)throw new InvalidDataException("Overlapping windows in the game log. Use one unmodified session.");
                }
                periods.Add(new Period{From=begin,To=end,N=row.Count,Draws=row.Draws,Busy=row.Leila?row.Gpu:-1});
            }
            if(periods.Count==0)continue;
            double offset=0;
            // Older captures truncate the start time to a second. Compare only complete
            // windows common to every candidate offset. Do not move a precise anchor.
            var interior=periods.Where(p=>p.From>=(estimated?3:1) && p.To<=times.Last()-(estimated?6:0)).ToArray();
            if(estimated && interior.Length<12)continue;
            if(!precise && interior.Length>=5) {
                int stride=Math.Max(1,interior.Length/(estimated?100:400));
                int Score(double shift) {
                    int err=0;
                    for(int k=0;k<interior.Length;k+=stride) {
                        var p=interior[k];
                        int diff=After(p.To-shift)-After(p.From-shift)-p.N;
                        err+=Math.Min(10,Math.Abs(diff));
                    }
                    return err;
                }
                int initial=Score(0),best=initial;
                for(int ms=estimated?-5999:1;ms<(estimated?3000:1000);ms+=2) {
                    int score=Score(ms*.001);
                    if(score<best){offset=ms*.001;best=score;}
                }
                if(estimated) {
                    // ZIP timestamps have only two-second resolution and may reflect a copy.
                    // Reject an inconclusive match, including featureless constant-rate data.
                    int sampled=(interior.Length+stride-1)/stride;
                    if(best>sampled*.6 || Math.Min(Score(offset-.75),Score(offset+.75))<best+sampled)continue;
                } else if(initial-best<Math.Max(3,initial*.15))offset=0;
            }
            periods.RemoveAll(p=>p.To<=offset || p.From>=times.Last()+offset);
            if(periods.Count==0)continue;
            var starts=periods.Select(p=>After(p.From-offset)).ToArray();
            var ends=periods.Select(p=>After(p.To-offset)).ToArray();
            // Correct small boundary jitter only for uninterrupted runs whose two
            // outer timestamps independently agree with the sum of the frame counts.
            int corrected=0;
            for(int a=0;a<periods.Count;) {
                if(periods[a].From<offset){a++;continue;}
                int b=a,index=starts[a],maxError=0,diff=0;
                while(b<periods.Count && periods[b].To-offset<=times.Last() &&
                    (b==a || periods[b].From==periods[b-1].To)) {
                    index+=periods[b].N;
                    int error=Math.Abs(index-ends[b]);
                    if(error>0)diff++;
                    maxError=Math.Max(maxError,error);
                    b++;
                }
                if(b-a>=5 && index==ends[b-1] && maxError<=2 && diff<=(b-a)*.25) {
                    for(int k=a;k<b-1;k++)starts[k+1]=ends[k]=starts[k]+periods[k].N;
                    corrected+=diff;
                }
                a=Math.Max(a+1,b);
            }
            var draws=Enumerable.Repeat(-1,times.Count).ToList();
            var valid=new List<Telemetry.BusyWindow>();
            int tested=0,passed=0,matched=0;
            for(int k=0;k<periods.Count;k++) {
                var p=periods[k];
                double from=p.From-offset,to=p.To-offset;
                if(to<=0 || from>=times.Last())continue;
                int first=starts[k],end=ends[k];
                if(from>=-.00001 && to<=times.Last()+.00001) {
                    tested++;
                    if(Math.Abs(end-first-p.N)>Math.Max(3,p.N*.03))continue;
                    passed++;
                }
                if(busy!=null && p.Busy>=0 && p.Busy<=100 && first<end && from>=0 && to<=times.Last())
                    valid.Add(new Telemetry.BusyWindow{From=from,To=to,Percent=p.Busy,Draws=p.Draws});
                for(int i=first;i<end;i++){draws[i]=p.Draws;matched++;}
            }
            if(matched==0 || (tested>0 && passed<.8*tested))continue;
            if(automatic && (tested<1 || passed<.95*tested || matched<times.Count*.75))continue;
            if(chosen!=null)throw new InvalidDataException("Multiple game logs match this recording. Keep only the correct game log in the ZIP.");
            chosen=draws;chosenOffset=offset;
            busy?.AddRange(valid);
            onMatch?.Invoke(source[0]);
            info=string.Format(Inv,"Draw coverage    {0:N0} / {1:N0} intervals. Window-average draws, approximate alignment.\r\n"+
                "Timing    {2}. Alignment adjustment {3:+0;-0;0} ms. Compatible full windows {4} / {5}. Boundary corrections {6}.",
                matched,times.Count,precise?"Precise UTC anchor":estimated?"Estimated from archive time and frame counts":"Whole-second start",offset*1000,passed,tested,corrected);
        }
        if(chosen==null)throw new InvalidDataException(estimated?"Cannot reliably align these files. Include the original summary.txt beside frames.csv.":"No compatible session. Check timestamps and frame counts, then use the game log from the same run.");
        if(estimated)started=started.AddSeconds(chosenOffset);
        note=(note+"\r\n"+info).Trim();
        return chosen;
    }
}
}
