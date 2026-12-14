using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace clearlyFPS {
// Resolve only when details are requested. No directories are watched during gameplay.
internal static class AutoPair {
    internal static bool Eligible(string game)=>string.Equals(game,"leila.exe",StringComparison.OrdinalIgnoreCase)
        || string.Equals(game,"leila",StringComparison.OrdinalIgnoreCase);

    [DataContract] sealed class Paths {
        [DataMember] public string installDir {get;set;}
        [DataMember] public string logsFolder {get;set;}
    }
    static bool Local(string path) {
        return !string.IsNullOrEmpty(path) && path.Length>2 && path[1]==':' && (path[2]=='\\' || path[2]=='/') &&
            new DriveInfo(path.Substring(0,1)).DriveType==DriveType.Fixed;
    }
    internal static IEnumerable<string> LogFolders(string exe) {
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string path) {
            if(Local(path))paths.Add(Path.GetFullPath(path).TrimEnd('\\'));
        }
        void FromExe(string file) {
            if(!Local(file) || !Eligible(Path.GetFileName(file)))return;
            var dir=Path.GetDirectoryName(file);
            Add(Path.Combine(dir,"logs"));
            if(Path.GetFileName(dir).Equals("engine",StringComparison.OrdinalIgnoreCase))
                Add(Path.Combine(dir,"..","logs"));
        }
        FromExe(exe);
        string known=Path.Combine(Capture.Home,"games.txt");
        if(File.Exists(known))foreach(var file in File.ReadLines(known).Take(512))FromExe(file);
        foreach(var name in new[]{"Leila","Leila Test","Leila-Test"}) {
            Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),name,"logs"));
            string config=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),name,"config.json");
            if(!File.Exists(config))continue;
            try {
                using(var stream=File.OpenRead(config)) {
                    if(stream.Length>1024*1024)continue;
                    var settings=(Paths)new DataContractJsonSerializer(typeof(Paths)).ReadObject(stream);
                    if(settings==null)continue;
                    Add(settings.logsFolder);
                    if(Local(settings.installDir))Add(Path.Combine(settings.installDir,"logs"));
                }
            } catch(Exception e) when(e is IOException || e is UnauthorizedAccessException || e is SerializationException || e is ArgumentException) {}
        }
        return paths.Where(Directory.Exists);
    }
    static List<LogWindow> Game(string path) {
        if(!File.Exists(path) || new FileInfo(path).Length>256L*1024*1024)return null;
        using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
        using(var reader=new StreamReader(stream)) {
            bool recognized=false;
            IEnumerable<string> Lines() {
                string line;
                while((line=reader.ReadLine())!=null) {
                    if(line.Contains("leila_gpu::host") && line.Contains("times between presents over "))recognized=true;
                    yield return line;
                }
            }
            var data=LogImport.ParseGame(Lines());
            if(data.Count>0)data[0].Source=path;
            return recognized && data.Count>0?data:null;
        }
    }
    static bool Anchor(string csv,out DateTime start,out bool precise,out double duration) {
        start=default;precise=false;duration=0;
        string file=Path.Combine(Path.GetDirectoryName(csv),"summary.txt");
        if(!File.Exists(csv) || !File.Exists(file) || !Path.GetFileName(csv).Equals("frames.csv",StringComparison.OrdinalIgnoreCase))return false;
        var lines=File.ReadLines(file).Take(5).ToArray();
        if(lines.Length<3 || lines[0].IndexOf("leila.exe",StringComparison.OrdinalIgnoreCase)<0)return false;
        start=CaptureArchive.Start(lines,out precise);
        const string label="Measured present time";
        var line=lines.FirstOrDefault(s=>s.StartsWith(label,StringComparison.Ordinal));
        if(line!=null && TimeSpan.TryParse(line.Substring(label.Length).Trim(),CultureInfo.InvariantCulture,out var span))
            duration=span.TotalSeconds;
        return start!=default;
    }
    static Result Find(Result original,string root,IEnumerable<string> locations) {
        if(original.Data.Linked || original.Data.Draw!=null && !original.Data.Windowed)return null;
        string frames=original.Frames;
        DateTime start=default;bool precise=false;
        var candidates=new List<List<LogWindow>>();
        if(frames!=null && Eligible(original.Game)) {
            if(!Anchor(frames,out start,out precise,out _))return null;
            var end=start.ToUniversalTime().AddMilliseconds(original.Presents.Total+2000);
            foreach(var folder in locations??LogFolders(original.Executable)) {
                foreach(string file in Directory.EnumerateFiles(folder,"game-*.log")) {
                    if(File.GetLastWriteTimeUtc(file)<start.ToUniversalTime())continue;
                    string name=Path.GetFileNameWithoutExtension(file);
                    if(long.TryParse(name.Substring(5),out long unix) && unix>new DateTimeOffset(end).ToUnixTimeSeconds())continue;
                    var rows=Game(file);
                    if(rows!=null && rows.Last().End.ToUniversalTime()>=start.ToUniversalTime() && rows.First().End.ToUniversalTime()<=end.AddSeconds(6))
                        candidates.Add(rows);
                }
            }
        } else if(original.GameLog!=null && Directory.Exists(root)) {
            var rows=Game(original.GameLog);
            if(rows==null)return null;
            var begin=rows[0].End.ToUniversalTime().AddMilliseconds(-rows[0].Duration-1500);
            var end=rows.Last().End.ToUniversalTime();
            foreach(var folder in Directory.EnumerateDirectories(root)) {
                string csv=Path.Combine(folder,"frames.csv");
                if(!Anchor(csv,out var t,out var exact,out var seconds))continue;
                if(t.ToUniversalTime()<begin || t.ToUniversalTime()>=end || seconds<=0)continue;
                // More than one recording in this game session needs an explicit choice.
                if(frames!=null)return null;
                frames=csv;start=t;precise=exact;
            }
            candidates.Add(rows);
        }
        if(frames==null || candidates.Count==0)return null;
        string paired=Path.Combine(original.Folder,"paired");
        var report=Reports.Save(paired,"Capture",0,start,"Paired capture","",frames,candidates.ToArray(),precise,automatic:true);
        File.WriteAllBytes(Path.Combine(paired,"draw-ranges.png"),DetailPlot.Render(report,true));
        File.WriteAllBytes(Path.Combine(paired,"time-ranges.png"),DetailPlot.Render(report,false));
        return report;
    }
    internal static Result TryFind(Result original,string root,IEnumerable<string> folders=null) {
        try{return Find(original,root,folders);}
        catch(Exception e) when(e is IOException || e is InvalidDataException || e is UnauthorizedAccessException ||
            e is ArgumentException || e is FormatException || e is OverflowException) {return null;}
    }
}
}
