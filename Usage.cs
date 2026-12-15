using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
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
    readonly HashSet<string> graphics=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public string Adapter {get;private set;}
    public bool GraphicsSilent {get;private set;}
    public double GamePeak {get;private set;}=-1;
    public GpuEngines(int pid) {prefix="pid_"+pid.ToString(CultureInfo.InvariantCulture)+"_";}
    public void Clear() {totals.Clear();game.Clear();graphics.Clear();}
    public void Add(string instance,double usage) {
        if(string.IsNullOrEmpty(instance) || !(usage>=0) || double.IsInfinity(usage))return;
        int start=instance.IndexOf("_luid_",StringComparison.OrdinalIgnoreCase);
        int end=instance.IndexOf("_engtype_",StringComparison.OrdinalIgnoreCase);
        if(start<0 || end<=start)return;
        string key=instance.Substring(start,end-start);
        totals.TryGetValue(key,out double prior);
        totals[key]=prior+usage;
        bool render=instance.IndexOf("_engtype_3d",StringComparison.OrdinalIgnoreCase)>=0 ||
                    instance.IndexOf("_engtype_graphics",StringComparison.OrdinalIgnoreCase)>=0 ||
                    instance.IndexOf("_engtype_high priority 3d",StringComparison.OrdinalIgnoreCase)>=0;
        if(render)graphics.Add(key);
        if(instance.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)) {
            // Prefer a rendering engine over a copy engine on a hybrid laptop.
            game[key]=Math.Min(100,usage)+(render && usage>0?101:0);
        }
    }
    public int Read() {
        GamePeak=-1;Adapter=null;GraphicsSilent=false;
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
        selected=Adapter=adapter;
        // A valid PDH status can still accompany a stuck zero graphics clock.
        // Check all processes on this GPU before consulting a driver sensor.
        foreach(string key in graphics)if(key.StartsWith(adapter,StringComparison.OrdinalIgnoreCase)) {
            if(totals[key]>0){GraphicsSilent=false;break;}
            if(game.ContainsKey(key))GraphicsSilent=true;
        }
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

// Read-only fallback for AMD drivers reporting zero 3D time through Windows.
// Resolve the exact PCI address of the selected Windows LUID. Never assume
// adapter zero is the discrete GPU, or credit adapter load to a single PID.
internal sealed class AmdActivity:IDisposable {
    [StructLayout(LayoutKind.Sequential)] struct Open {public uint Low,High,Handle;}
    [StructLayout(LayoutKind.Sequential)] struct Query {public uint Handle,Type;public IntPtr Data;public uint Size;}
    [DllImport("gdi32.dll")] static extern int D3DKMTOpenAdapterFromLuid(ref Open open);
    [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref Query query);
    [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref uint handle);
    const string Driver="atiadlxx.dll";
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr Allocate(int bytes);
    static readonly Allocate allocate=Marshal.AllocHGlobal;
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Driver)]
    static extern int ADL2_Main_Control_Create(Allocate memory,int connectedOnly,out IntPtr context);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Driver)]
    static extern int ADL2_Main_Control_Destroy(IntPtr context);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Driver)]
    static extern int ADL2_Adapter_NumberOfAdapters_Get(IntPtr context,out int count);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Driver)]
    static extern int ADL2_Adapter_AdapterInfo_Get(IntPtr context,IntPtr data,int size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Driver)]
    static extern int ADL2_New_QueryPMLogData_Get(IntPtr context,int index,[In,Out] int[] data);
    IntPtr context;
    string selected;
    int index=-1;
    readonly int[] metrics=new int[1+256*2];
    static bool Address(string adapter,out int bus,out int device,out int function) {
        bus=device=function=-1;
        var parts=adapter.Split('_');
        if(parts.Length!=7 || parts[5]!="0" || !parts[2].StartsWith("0x") || !parts[3].StartsWith("0x"))return false;
        var open=new Open{Low=Convert.ToUInt32(parts[3],16),High=Convert.ToUInt32(parts[2],16)};
        if(D3DKMTOpenAdapterFromLuid(ref open)!=0)return false;
        var q=new Query{Handle=open.Handle,Type=6,Size=12}; // KMTQAITYPE_ADAPTERADDRESS
        try {
            q.Data=Marshal.AllocHGlobal(12);
            if(D3DKMTQueryAdapterInfo(ref q)!=0)return false;
            bus=Marshal.ReadInt32(q.Data);device=Marshal.ReadInt32(q.Data,4);function=Marshal.ReadInt32(q.Data,8);
            return bus>=0 && device>=0 && function>=0;
        } finally {Marshal.FreeHGlobal(q.Data);D3DKMTCloseAdapter(ref open.Handle);}
    }
    int Find(string adapter) {
        if(!File.Exists(Path.Combine(Environment.SystemDirectory,Driver)) ||
           !Address(adapter,out int bus,out int device,out int function))return -1;
        if(ADL2_Main_Control_Create(allocate,1,out context)!=0 || context==IntPtr.Zero)return -1;
        if(ADL2_Adapter_NumberOfAdapters_Get(context,out int n)!=0 || n<1 || n>256)return -1;
        // AMD ADL SDK AdapterInfo on Windows: six 256-byte strings and nine ints.
        const int stride=1572;
        var data=Marshal.AllocHGlobal(n*stride);
        try {
            if(ADL2_Adapter_AdapterInfo_Get(context,data,n*stride)!=0)return -1;
            for(int i=0;i<n;i++) {
                var p=IntPtr.Add(data,i*stride);
                if(Marshal.ReadInt32(p,264)==bus && Marshal.ReadInt32(p,268)==device &&
                   Marshal.ReadInt32(p,272)==function && Marshal.ReadInt32(p,276)==1002 &&
                   Marshal.ReadInt32(p,792)!=0)return Marshal.ReadInt32(p,4);
            }
        } finally {Marshal.FreeHGlobal(data);}
        return -1;
    }
    internal int Read(string adapter) {
        try {
            if(adapter!=selected) {
                Dispose();selected=adapter;index=Find(adapter);
                if(index<0)Dispose();
            }
            if(index<0)return -1;
            const int gfx=1+19*2; // ADL_PMLOG_INFO_ACTIVITY_GFX: supported, value
            metrics[0]=metrics.Length*4;metrics[gfx]=0;
            if(ADL2_New_QueryPMLogData_Get(context,index,metrics)!=0 || metrics[gfx]!=1)return -1;
            int value=metrics[gfx+1];
            return value>=0 && value<=100?value:-1;
        } catch(Exception) {Dispose();return -1;}
    }
    public void Dispose() {
        if(context!=IntPtr.Zero)try {ADL2_Main_Control_Destroy(context);}catch(EntryPointNotFoundException){}
        index=-1;context=IntPtr.Zero;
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
        public readonly bool Amd;
        public readonly double GameCpu,GameGpu;
        public readonly long From,To;
        public Reading(int cpu,int gpu,double gameCpu=-1,double gameGpu=-1,long from=0,long to=0,bool amd=false) {
            Cpu=cpu;Gpu=gpu;GameCpu=gameCpu;GameGpu=gameGpu;From=from;To=to;
            Amd=amd;
        }
        public static readonly Reading Empty=new Reading(-1,-1);
    }
    readonly object gate=new object();
    readonly GpuEngines engines;
    readonly AmdActivity sensor=new AmdActivity();
    string fallback;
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
        bool amd=false;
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
            if(gpu>=0) {
                if(!engines.GraphicsSilent || fallback!=engines.Adapter)fallback=null;
                if(engines.GraphicsSilent) {
                    int hardware=sensor.Read(engines.Adapter);
                    // Cross-check independent readings, then stay on the same
                    // sensor through light scenes until Windows 3D time returns.
                    if(hardware>gpu+10)fallback=engines.Adapter;
                    if(fallback!=null){gpu=hardware;amd=true;}
                }
            }
        } catch(Exception) {
            // GPU performance counters can be unavailable or disabled by policy.
            CloseQuery();retryAfter=Stopwatch.GetTimestamp()+30*Stopwatch.Frequency;
        } finally {
            var reading=new Reading(cpu,gpu,gameCpu,gpu>=0 && !amd?engines.GamePeak:-1,from,now,amd);
            lastTime=now;
            if(from>0)Sampled?.Invoke(reading);
            lock(gate) {
                busy=false;
                if(disposed){CloseQuery();target.Dispose();sensor.Dispose();}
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
            if(!busy){CloseQuery();target.Dispose();sensor.Dispose();}
        }
    }
}
}
