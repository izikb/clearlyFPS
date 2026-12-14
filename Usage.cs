using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;

namespace clearlyFPS {
// Windows exposes engine utilization per process. Sum processes sharing each
// physical engine, then take the busiest engine of the game's adapter.
internal sealed class GpuEngines {
    readonly string prefix;
    readonly Dictionary<string,double> totals=new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,double> game=new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase);
    string selected;
    public double GamePeak {get;private set;}=-1;
    public GpuEngines(int pid) {prefix="pid_"+pid.ToString(CultureInfo.InvariantCulture)+"_";}
    public void Clear() {totals.Clear();game.Clear();}
    public void Add(string instance,double usage) {
        if(string.IsNullOrEmpty(instance) || !(usage>=0) || double.IsInfinity(usage))return;
        int start=instance.IndexOf("_luid_",StringComparison.OrdinalIgnoreCase);
        int end=instance.IndexOf("_engtype_",StringComparison.OrdinalIgnoreCase);
        if(start<0 || end<=start)return;
        string key=instance.Substring(start,end-start);
        totals.TryGetValue(key,out double prior);
        totals[key]=prior+usage;
        if(instance.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)) {
            // Prefer a rendering engine over a copy engine on a hybrid laptop.
            bool render=instance.IndexOf("_engtype_3d",StringComparison.OrdinalIgnoreCase)>=0 ||
                        instance.IndexOf("_engtype_graphics",StringComparison.OrdinalIgnoreCase)>=0;
            game[key]=usage+(render && usage>0?101:0);
        }
    }
    public int Read() {
        GamePeak=-1;
        string adapter=null;
        double score=-1;
        bool ambiguous=false;
        foreach(var pair in game) {
            int cut=pair.Key.LastIndexOf("_eng_",StringComparison.OrdinalIgnoreCase);
            if(cut<0)continue;
            string id=pair.Key.Substring(0,cut+1);
            if(pair.Value>score) {score=pair.Value;adapter=id;ambiguous=false;}
            else if(pair.Value==score && id!=adapter)ambiguous=true;
        }
        if(adapter==null)return -1;
        if(ambiguous) {
            if(selected==null || !gameContains(selected))return -1;
            adapter=selected;
        }
        selected=adapter;
        foreach(var pair in game)
            if(pair.Key.StartsWith(adapter,StringComparison.OrdinalIgnoreCase))
                GamePeak=Math.Max(GamePeak,Math.Min(100,pair.Value>=101?pair.Value-101:pair.Value));
        double peak=0;
        foreach(var pair in totals)
            if(pair.Key.StartsWith(adapter,StringComparison.OrdinalIgnoreCase))peak=Math.Max(peak,pair.Value);
        return (int)Math.Min(100,Math.Round(peak));
    }
    bool gameContains(string id) {
        foreach(string key in game.Keys)if(key.StartsWith(id,StringComparison.OrdinalIgnoreCase))return true;
        return false;
    }
}

internal sealed class UsageSampler:IDisposable {
    [DllImport("kernel32.dll")] static extern Microsoft.Win32.SafeHandles.SafeProcessHandle OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32.dll")] static extern bool GetProcessTimes(Microsoft.Win32.SafeHandles.SafeProcessHandle process,out long creation,out long exit,out long kernel,out long user);
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle,out long kernel,out long user);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] static extern uint PdhOpenQueryW(string source,IntPtr context,out IntPtr query);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] static extern uint PdhAddEnglishCounterW(IntPtr query,string path,IntPtr context,out IntPtr counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll",ExactSpelling=true)] static extern uint PdhGetFormattedCounterArrayW(IntPtr counter,uint format,ref uint size,out uint count,IntPtr values);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr query);
    internal sealed class Reading {
        public readonly int Cpu,Gpu;
        public readonly double GameCpu,GameGpu;
        public readonly long From,To;
        public Reading(int cpu,int gpu,double gameCpu=-1,double gameGpu=-1,long from=0,long to=0) {
            Cpu=cpu;Gpu=gpu;GameCpu=gameCpu;GameGpu=gameGpu;From=from;To=to;
        }
        public static readonly Reading Empty=new Reading(-1,-1);
    }
    readonly object gate=new object();
    readonly GpuEngines engines;
    readonly Microsoft.Win32.SafeHandles.SafeProcessHandle target;
    long lastTime,lastGame=-1;
    public Action<Reading> Sampled;
    readonly WaitCallback sample;
    bool busy,disposed;
    long previousIdle,previousTotal,lastRequest,retryAfter;
    IntPtr query,counter,buffer;
    uint capacity;
    Reading latest=Reading.Empty;
    public UsageSampler(int pid) {
        engines=new GpuEngines(pid);sample=Collect;
        target=OpenProcess(0x1000,false,pid); // PROCESS_QUERY_LIMITED_INFORMATION
    }
    // Shared by recording and overlay. Never queue work behind a slow driver.
    public Reading Refresh() {
        lock(gate) {
            long now=Stopwatch.GetTimestamp();
            if(!disposed && !busy && now-lastRequest>=Stopwatch.Frequency*95/100) {
                if(now-lastRequest>Stopwatch.Frequency*5/2) {
                    previousTotal=lastTime=0;lastGame=-1;latest=Reading.Empty;
                }
                lastRequest=now;busy=true;
                ThreadPool.QueueUserWorkItem(sample);
            }
            return latest;
        }
    }
    internal static int CpuPercent(long idle,long total) =>
        total<=0 || idle<0 || idle>total ? -1 : (int)Math.Round(100.0*(total-idle)/total);
    internal static double ProcessPercent(long used,long capacity) =>
        used<0 || capacity<=0 ? -1 : Math.Min(100,used*100.0/capacity);
    void Collect(object unused) {
        int cpu=-1,gpu=-1;
        long now=Stopwatch.GetTimestamp(),from=lastTime;
        double gameCpu=-1;
        try {
            bool warm=previousTotal==0;
            if(GetSystemTimes(out long idle,out long kernel,out long user)) {
                long total=kernel+user; // Kernel time includes idle time.
                if(!warm)cpu=CpuPercent(idle-previousIdle,total-previousTotal);
                if(!target.IsInvalid && GetProcessTimes(target,out _,out _,out long k,out long u)) {
                    if(!warm && lastGame>=0)gameCpu=ProcessPercent(k+u-lastGame,total-previousTotal);
                    lastGame=k+u;
                } else lastGame=-1;
                previousIdle=idle;previousTotal=total;
            } else previousTotal=0;
            if(Stopwatch.GetTimestamp()>=retryAfter)gpu=ReadGpu(warm);
        } catch(Exception) {
            // GPU performance counters can be unavailable or disabled by policy.
            CloseQuery();retryAfter=Stopwatch.GetTimestamp()+30*Stopwatch.Frequency;
        } finally {
            var reading=new Reading(cpu,gpu,gameCpu,gpu>=0?engines.GamePeak:-1,from,now);
            lastTime=now;
            if(from>0)Sampled?.Invoke(reading);
            lock(gate) {
                busy=false;
                if(disposed){CloseQuery();target.Dispose();}
                else latest=reading;
            }
        }
    }
    int ReadGpu(bool warm) {
        if(query==IntPtr.Zero) {
            if(PdhOpenQueryW(null,IntPtr.Zero,out query)!=0 ||
               PdhAddEnglishCounterW(query,@"\GPU Engine(*)\Utilization Percentage",IntPtr.Zero,out counter)!=0)
                throw new InvalidOperationException("GPU counters unavailable");
            warm=true;
        }
        if(PdhCollectQueryData(query)!=0)throw new InvalidOperationException("GPU sample unavailable");
        if(warm)return -1;
        const uint DoubleFormat=0x200,MoreData=0x800007D2;
        uint length=capacity;
        uint status=PdhGetFormattedCounterArrayW(counter,DoubleFormat,ref length,out uint count,buffer);
        if(status==MoreData) {
            if(length==0 || length>16*1024*1024)return -1;
            uint bytes=length+4096;
            var next=Marshal.AllocHGlobal((int)bytes);
            Marshal.FreeHGlobal(buffer);buffer=next;capacity=length=bytes;
            status=PdhGetFormattedCounterArrayW(counter,DoubleFormat,ref length,out count,buffer);
        }
        // x64 PDH_FMT_COUNTERVALUE_ITEM_W: name pointer, status, padding, double.
        if(status!=0 || count>capacity/24)return -1;
        engines.Clear();
        for(int i=0;i<count;i++) {
            var item=IntPtr.Add(buffer,i*24);
            if((uint)Marshal.ReadInt32(item,8)>1)continue;
            double value=BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item,16));
            engines.Add(Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)),value);
        }
        return engines.Read();
    }
    void CloseQuery() {
        if(query!=IntPtr.Zero)PdhCloseQuery(query);
        Marshal.FreeHGlobal(buffer);
        buffer=query=counter=IntPtr.Zero;capacity=0;
    }
    public void Dispose() {
        lock(gate) {
            disposed=true;
            if(!busy){CloseQuery();target.Dispose();}
        }
    }
}
}
