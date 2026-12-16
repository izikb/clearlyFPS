using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace clearlyFPS {
// Common shell, browser and launcher processes can present frames without being a game.
internal static class GameTarget {
    static readonly HashSet<string> desktop=new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        "clearlyFPS","clearlyFPSCheck","FrameLedger","PresentMon","explorer","dwm","ShellExperienceHost",
        "StartMenuExperienceHost","SearchHost","SearchApp","SystemSettings","TextInputHost","Taskmgr",
        "wallpaper32","wallpaper64","wallpaperui","wallpaperservice32","wallpaperservice64",
        "wallpaper_engine","webwallpaper32","webwallpaper64",
        "WindowsTerminal","cmd","conhost","powershell","pwsh","LockApp","ApplicationFrameHost",
        "chrome","msedge","msedgewebview2","firefox","brave","opera","vivaldi","Discord","Teams","ms-teams",
        "Code","devenv","notepad","steam","steamwebhelper","EpicGamesLauncher","EpicWebHelper","Battle.net",
        "GalaxyClient","UbisoftConnect","EADesktop","XboxPcApp","GameBar","GameBarFTServer","NVIDIA Overlay","vlc","mpv","MPC-HC","mpc-hc64","obs64","obs32","Spotify","Photos",
        "Microsoft.Media.Player","Video.UI","blender","Photoshop","AfterFX","Resolve","WINWORD","EXCEL","POWERPNT",
        "Unity","UnrealEditor","GodotEditor","Telegram","Zoom","Slack","WhatsApp","Codex","ChatGPT","msedgewebview2"
    };
    public static bool Allowed(string processName)=>!string.IsNullOrWhiteSpace(processName) && !desktop.Contains(processName);
    public const int MinimumFrames=8;
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd,out Rectangle rect);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd,uint command);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")] static extern IntPtr GetStyle(IntPtr hwnd,int index);
    public static bool WindowCandidate(IntPtr hwnd) {
        return hwnd!=IntPtr.Zero && IsWindowVisible(hwnd) && !IsIconic(hwnd) &&
            !IsWindowVisible(GetWindow(hwnd,4)) && GetClientRect(hwnd,out var size) &&
            size.Width>=480 && size.Height>=270;
    }
    public static bool LooksLikeGame(Process process,string path,IntPtr hwnd) {
        bool borderless=(GetStyle(hwnd,-16).ToInt64() & 0x00c00000)==0;
        return Match(path,borderless,process.Modules.Cast<ProcessModule>().Select(m=>m.ModuleName));
    }
    internal static bool Wallpaper(string path)=>path!=null && path.IndexOf(@"\wallpaper_engine\",StringComparison.OrdinalIgnoreCase)>=0;
    internal static bool Match(string path,bool borderless,IEnumerable<string> names) {
        if(Wallpaper(path))return false;
        var modules=new HashSet<string>(names,StringComparer.OrdinalIgnoreCase);
        bool Has(params string[] choices)=>choices.Any(modules.Contains);
        bool library=new[]{@"\steamapps\common\",@"\Epic Games\",@"\XboxGames\",@"\GOG Games\",@"\Ubisoft Game Launcher\games\"}
            .Any(folder=>path.IndexOf(folder,StringComparison.OrdinalIgnoreCase)>=0);
        bool engine=Has("UnityPlayer.dll","GameAssembly.dll","CrySystem.dll","bink2w64.dll","binkw64.dll",
            "nvngx_dlss.dll","fmodstudio.dll","steam_api.dll","steam_api64.dll") ||
            path.EndsWith("-Shipping.exe",StringComparison.OrdinalIgnoreCase);
        if(!engine && (Has("chrome_elf.dll","libcef.dll","WebView2Loader.dll","msedge_elf.dll","libEGL.dll",
            "libvlc.dll","obs.dll","wpfgfx_cor3.dll","wpfgfx_v0400.dll","Microsoft.UI.Xaml.dll") ||
            path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows)+@"\",StringComparison.OrdinalIgnoreCase)))return false;
        bool graphics=Has("d3d9.dll","d3d10.dll","d3d11.dll","d3d12.dll","vulkan-1.dll","opengl32.dll");
        bool input=Has("xinput1_4.dll","xinput1_3.dll","xinput9_1_0.dll","dinput8.dll","GameInput.dll","SDL2.dll","SDL3.dll");
        return graphics && (engine || library || input || borderless);
    }
}

internal sealed partial class Dashboard {
    readonly HashSet<string> known=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    static string GamesFile=>Path.Combine(clearlyFPS.Capture.Home,"games.txt");
    readonly ContextMenuStrip menu=new ContextMenuStrip();
    readonly ToolStripMenuItem stopItem=new ToolStripMenuItem();
    readonly ToolStripMenuItem gamesItem=new ToolStripMenuItem("Forget a game");
    NotifyIcon tray;
    bool inTray,autoStarted;
    readonly bool startInTray;
    string targetName;
    readonly Dictionary<int,DateTime> muted=new Dictionary<int,DateTime>();
    delegate void ForegroundEvent(IntPtr hook,uint evt,IntPtr window,int id,int child,uint thread,uint time);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint first,uint last,IntPtr module,
        ForegroundEvent callback,uint process,uint thread,uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    ForegroundEvent callback;
    IntPtr hook;
    readonly Timer fallback=new Timer{Interval=2000};
    readonly Timer settle=new Timer(),verify=new Timer{Interval=350};
    internal Func<IntPtr> Foreground=GetForegroundWindow;
    IntPtr pendingWindow;
    int attempts;
    Game trial;
    long trialStart;

    void LoadPreferences() {
        try {
            if(File.Exists(GamesFile)) foreach(string path in File.ReadLines(GamesFile))
                if(path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) && Path.IsPathRooted(path))known.Add(path);
        } catch(Exception){state.Text="Could not read remembered games.";}
        game.SelectionChangeCommitted+=(s,e)=>BeginInvoke((Action)(()=>{
            if(!closing && live==null && game.SelectedItem is Game)Toggle(true,false,null,true);
        }));
    }
    void Remember(string path,bool add) {
        if(closing || IsDisposed || string.IsNullOrEmpty(path))return;
        if(!(add?known.Add(path):known.Remove(path)))return;
        UpdateWatcher();
        try {
            Directory.CreateDirectory(clearlyFPS.Capture.Home);
            File.WriteAllLines(GamesFile,known.OrderBy(x=>x));
        } catch(Exception){state.Text="Could not save the list of games.";}
    }
    void UpdateWatcher() {
        if(tray==null)return;
        bool watch=!closing;
        if(!watch) {
            if(hook!=IntPtr.Zero)UnhookWinEvent(hook);
            hook=IntPtr.Zero;fallback.Stop();
        } else if(hook==IntPtr.Zero && !fallback.Enabled) {
            // EVENT_SYSTEM_FOREGROUND, out of context. Include our own windows so the overlay hides immediately.
            callback=(h,e,w,i,c,t,ms)=>{
                if(!closing && IsHandleCreated && !IsDisposed && w!=IntPtr.Zero)
                    BeginInvoke((Action)CheckForeground);
            };
            hook=SetWinEventHook(3,3,IntPtr.Zero,callback,0,0,0);
            if(hook==IntPtr.Zero)fallback.Start();
        }
    }
    void TrackFocus(Capture capture,IntPtr window) {
        if(capture==null || capture.ActivePid==0 || window==IntPtr.Zero)return;
        GetWindowThreadProcessId(window,out int owner);
        if(owner!=0)capture.SetFocus(owner==capture.ActivePid);
    }
    internal void CheckForeground() {
        if(closing || IsDisposed)return;
        var window=Foreground();
        TrackFocus(live,window);
        strip?.RefreshStrip();
        if(pendingWindow==window && settle.Enabled)return;
        settle.Stop();attempts=0;pendingWindow=window;
        if(window==IntPtr.Zero || choosing || live?.Recording==true || live?.Saving==true)return;
        GetWindowThreadProcessId(window,out int pid);
        if(pid==live?.ActivePid || pid==0)return;
        // Let rapid Alt-Tab transitions and transient launch windows settle first.
        settle.Interval=550;settle.Start();
    }
    void InspectWindow() {
        settle.Stop();
        if(closing || IsDisposed || choosing || Foreground()!=pendingWindow)return;
        GetWindowThreadProcessId(pendingWindow,out int pid);
        if(!ConsiderGame(pid,pendingWindow) && attempts<4) {
            // A game may create its window before the renderer is initialized.
            settle.Interval=1500<<attempts++;settle.Start();
        }
    }
    void CheckActivity() {
        if(trial==null || closing || live==null) {verify.Stop();return;}
        GetWindowThreadProcessId(Foreground(),out int pid);
        var samples=live.Feed?.Snapshot();
        if(pid==trial.Id && samples!=null && samples.Count>=GameTarget.MinimumFrames &&
            samples.Series.Sum(ms=>Math.Min(ms,100))>=450 && Stopwatch.GetTimestamp()-samples.Last<2*Stopwatch.Frequency) {
            var path=trial.Name;
            EndTrial();
            Remember(path,true);
            UpdateStrip();SyncControls();
        } else if(pid!=trial.Id || Stopwatch.GetTimestamp()-trialStart>10*Stopwatch.Frequency) {
            EndTrial();
            if(!live.Recording && !live.Saving)live.Stop();
        }
    }
    void EndTrial() {verify.Stop();trial=null;}
    bool Muted(int pid,DateTime? since) {
        if(!muted.TryGetValue(pid,out var when))return false;
        if(!since.HasValue || when==since.Value)return true;
        muted.Remove(pid);return false;
    }
    // False means a possible game is still initializing. Retry only while it has focus.
    bool ConsiderGame(int pid,IntPtr hwnd) {
        if(pid<=0 || closing || choosing || IsDisposed || game.DroppedDown ||
            live?.ActivePid==pid || live?.Recording==true || live?.Saving==true)return true;
        DateTime since;
        string path;
        bool remembered;
        try {
            using(var p=Process.GetProcessById(pid)) {
                if(!GameTarget.Allowed(p.ProcessName))return true;
                since=p.StartTime;
                if(Muted(pid,since))return true;
                string filter=game.Text.Trim();
                if(filter!=Auto) {
                    if(game.SelectedItem is Game selected && filter==selected.ToString()) {
                        if(selected.Id!=pid || (selected.Since.HasValue && selected.Since!=since))return true;
                    } else if(!string.Equals(filter,p.ProcessName,StringComparison.OrdinalIgnoreCase) &&
                              !string.Equals(filter,p.ProcessName+".exe",StringComparison.OrdinalIgnoreCase))return true;
                }
                if(!GameTarget.WindowCandidate(hwnd))return false;
                path=p.MainModule.FileName;
                if(GameTarget.Wallpaper(path))return true;
                remembered=known.Contains(path);
                if(!remembered && !GameTarget.LooksLikeGame(p,path,hwnd))return false;
            }
        } catch(Exception){return true;} // Protected process or already gone.
        if(live!=null) {
            if(autoStarted && live.Feed!=null)live.Stop();
            return true; // Recheck the foreground once the old trace closes.
        }
        var found=new Game{Id=pid,Since=since,Name=path};
        if(!remembered) {
            trial=found;trialStart=Stopwatch.GetTimestamp();verify.Start();
        }
        Toggle(true,true,found);
        return true;
    }
    void SetupTray() {
        menu.Items.Add("Open clearlyFPS",null,(s,e)=>RestoreWindow());
        stopItem.Click+=(s,e)=>{if(live?.Recording==true)Toggle(false,true);};
        menu.Items.Add(stopItem);
        menu.Items.Add(gamesItem);
        menu.Items.Add("Open logs",null,(s,e)=>OpenLogs());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit clearlyFPS",null,(s,e)=>{closing=true;Close();});
        menu.Opening+=(s,e)=>RefreshTrayMenu();
        tray=new NotifyIcon{Icon=Icon,ContextMenuStrip=menu,Text="clearlyFPS",Visible=true};
        tray.MouseClick+=(s,e)=>{if(e.Button==MouseButtons.Left)RestoreWindow();};
        fallback.Tick+=(s,e)=>CheckForeground();
        settle.Tick+=(s,e)=>InspectWindow();
        verify.Tick+=(s,e)=>CheckActivity();
        SyncTray();UpdateWatcher();
        if(startInTray)HideToTray(this);
        BeginInvoke((Action)CheckForeground);
    }
    internal void RefreshTrayMenu() {
        SyncTray();
        foreach(var old in gamesItem.DropDownItems.Cast<ToolStripItem>().ToArray())old.Dispose();
        foreach(var path in known.OrderBy(x=>Path.GetFileName(x))) {
            var item=gamesItem.DropDownItems.Add(Path.GetFileName(path).Replace("&","&&"),null,(o,a)=>Remember(path,false));
            item.ToolTipText=path;
        }
        gamesItem.Enabled=known.Count!=0;
    }
    void SyncTray() {
        if(tray==null)return;
        bool recording=live?.Recording==true;
        stopItem.Text=session.Checked?"End session":"Stop recording";
        stopItem.Enabled=recording;
        tray.Text="clearlyFPS"+(recording?" · Recording":live?.Saving==true?" · Saving":
            live?.Feed!=null?" · Overlay active":"");
    }
    void HideToTray(Form window) {
        inTray=true;
        window.Hide();
    }
    bool HandleWindowClose(Form window,FormClosingEventArgs e) {
        // Leave explicit Exit, Windows shutdown and internal report replacement alone.
        if(closing || switching || tray==null || e.CloseReason!=CloseReason.UserClosing)return false;
        e.Cancel=true;
        HideToTray(window);
        return true;
    }
    internal void RestoreWindow() {
        if(closing || IsDisposed)return;
        ShowWindowFromTray(report??this);
    }
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr handle,int command);
    void ShowWindowFromTray(Form window) {
        inTray=false;
        window.Show();
        if(window.WindowState==FormWindowState.Minimized)ShowWindow(window.Handle,9); // SW_RESTORE
        window.WindowState=FormWindowState.Normal;
        window.Activate();
    }
    protected override void Dispose(bool disposing) {
        if(disposing && !IsDisposed) {
            closing=true;
            UpdateWatcher();
            fallback.Dispose();settle.Dispose();verify.Dispose();
            tray?.Dispose();tray=null;
            menu.Dispose();
        }
        base.Dispose(disposing);
    }
}
}
