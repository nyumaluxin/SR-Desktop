using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;
using System.Security.Cryptography;
using System.Windows.Forms;
using Microsoft.Win32;

// Only constants, numeric measurements and validated event codes enter the report.
// Never pass window captions, command lines, raw Android output or exception messages.
internal static class DesktopLog {
    static readonly Stopwatch clock=Stopwatch.StartNew();
    static readonly object gate=new object(), sampling=new object();
    static readonly Queue<string> recent=new Queue<string>(), errors=new Queue<string>();
    static readonly List<string> startup=new List<string>();
    static readonly Dictionary<int,string> children=new Dictionary<int,string>();
    static readonly int own=CurrentId();
    static int CurrentId() { using(var p=Process.GetCurrentProcess()) return p.Id; }
    static long peakPrivate;
    static string lastSample="no process sample";
    static readonly string header="SR Desktop | runtime 1.1.0 | log v1 | "+
        DateTime.UtcNow.ToString("o")+" UTC | elapsed_ms | memory MiB | CPU ms cumulative";
    static volatile string machine="PC pending";
    static string incident="", folder;
    static int serial;
    static long dropped, faults, lastWrite=-10000;
    static bool active, dirty;
    static System.Threading.Timer timer;
    static LogShortcut shortcut;

    [StructLayout(LayoutKind.Sequential)]
    struct Memory {
        public uint size,load;
        public ulong total,free,commitLimit,commitFree,virtualSize,virtualFree,extended;
    }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref Memory m);
    internal static bool PhysicalMemory(out ulong total,out ulong used) {
        var m=new Memory {size=(uint)Marshal.SizeOf(typeof(Memory))};
        total=used=0;
        if(!GlobalMemoryStatusEx(ref m) || m.total==0 || m.free>m.total) return false;
        total=m.total;
        used=m.total-m.free;
        return true;
    }
    [DllImport("kernel32.dll")] static extern bool IsProcessorFeaturePresent(uint feature);
    [DllImport("kernel32.dll")] static extern bool GetPhysicallyInstalledSystemMemory(out ulong kb);
    internal static ulong InstalledMiB() {
        ulong kb;
        if(GetPhysicallyInstalledSystemMemory(out kb)) return kb>>10;
        var m=new Memory {size=(uint)Marshal.SizeOf(typeof(Memory))};
        return GlobalMemoryStatusEx(ref m)?m.total>>20:0;
    }
    static string Ram() {
        var m=new Memory {size=(uint)Marshal.SizeOf(typeof(Memory))};
        return GlobalMemoryStatusEx(ref m) ? "ram="+(m.total>>20)+" available="+(m.free>>20)+
            " load_pct="+m.load+" commit_free="+(m.commitFree>>20) : "ram=unavailable";
    }
    static void Identify() {
        const string os=@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        const string cpu=@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0";
        try {
            int build=Convert.ToInt32(Registry.GetValue(os,"CurrentBuildNumber",0));
            var model=Convert.ToString(Registry.GetValue(cpu,"ProcessorNameString",""));
            model=new string(model.Take(100).Where(c=>c>=' ' && c<='~').ToArray());
            machine="Windows build="+build+"."+Convert.ToInt32(Registry.GetValue(os,"UBR",0))+
                " x64="+Environment.Is64BitOperatingSystem+" CLR="+Environment.Version+
                " logical_cpu="+Environment.ProcessorCount+" cpu="+model+
                " MHz="+Convert.ToInt32(Registry.GetValue(cpu,"~MHz",0))+
                " SSE42="+IsProcessorFeaturePresent(38)+" firmware_virtualization="+IsProcessorFeaturePresent(21);
        } catch(Exception e) { machine="PC unavailable hr="+e.HResult; }
    }
    internal static void Start(string root) {
        folder=Path.Combine(root,"diagnostics");
        Event("launcher build="+typeof(DesktopLog).Assembly.ManifestModule.ModuleVersionId+" "+Ram());
        AppDomain.CurrentDomain.UnhandledException+=Unhandled;
        try { shortcut=new LogShortcut(); }
        catch(Exception e) { Event("shortcut_unavailable hr="+e.HResult); }
        active=true;
        timer=new System.Threading.Timer(delegate {
            if(machine=="PC pending") Identify();
            Sample();
            Flush(false);
#if SR_PROFILES
            Checkpoint();
#endif
        },null,0,30000);
    }
    internal static void Save() {
        if(shortcut!=null) shortcut.Save();
        else MessageBox.Show("Не удалось подключить сохранение журнала. Перезапустите SR Desktop.");
    }
    static void Unhandled(object sender,UnhandledExceptionEventArgs args) {
        Fault("unhandled",args.ExceptionObject as Exception);
#if SR_PROFILES
        Checkpoint();
#endif
        Flush(true);
    }
    internal static void Stop(int result) {
        if(!active) return;
        AppDomain.CurrentDomain.UnhandledException-=Unhandled;
        timer.Dispose();
#if SR_PROFILES
        EndSession();
#endif
        if(shortcut!=null) shortcut.Dispose();
        Event("launcher exit="+result);
        Flush(true);
        active=false;
    }
    internal static void Event(string code) {
        lock(gate) {
            string line=clock.ElapsedMilliseconds+" "+code;
            if(line.Length>512) line=line.Substring(0,512);
            if(startup.Count<48) startup.Add(line);
            else {
                if(recent.Count==512) { recent.Dequeue(); dropped++; }
                recent.Enqueue(line);
            }
        }
    }
    internal static void Fault(string stage,Exception ex=null) {
        string detail=stage;
        // Stack locations from this assembly only, without source paths or arguments.
        for(int i=0;ex!=null && i<3;i++,ex=ex.InnerException) {
            detail+=" "+ex.GetType().Name+" hr=0x"+ex.HResult.ToString("X8");
            var frames=new StackTrace(ex,false).GetFrames();
            if(frames!=null) foreach(var f in frames.Take(16)) {
                var method=f.GetMethod();
                if(method!=null && method.DeclaringType!=null && method.Module.Assembly==typeof(DesktopLog).Assembly)
                    detail+=" "+method.DeclaringType.Name+"."+method.Name+"+"+f.GetILOffset();
            }
        }
        lock(gate) {
            Event("ERROR "+detail);
            if(errors.Count==24) errors.Dequeue();
            errors.Enqueue((recent.Count==0?startup.Last():recent.Last()));
            faults++;
            incident=Ram()+Environment.NewLine+lastSample+Environment.NewLine+String.Join(Environment.NewLine,recent.Skip(Math.Max(0,recent.Count-64)));
            if(!dirty && active && clock.ElapsedMilliseconds-lastWrite>=10000) ThreadPool.QueueUserWorkItem(delegate { Sample(); Flush(false); });
            dirty=true;
        }
    }
    internal static string Track(Process process,string role) {
        lock(gate) {
            string label=role+"#"+(++serial);
            children[process.Id]=label;
            Event(label+" start");
            return label;
        }
    }
    internal static void End(Process process,bool unexpected) {
        lock(gate) {
            string label;
            if(!children.TryGetValue(process.Id,out label)) return;
            children.Remove(process.Id);
            if(!process.HasExited) { Event(label+" detached"); return; }
            string code=label+" exit=0x"+process.ExitCode.ToString("X8");
            if(unexpected || process.ExitCode!=0) Fault(code); else Event(code);
        }
    }
    internal static bool Owns(int pid) {
        lock(gate) return pid==own || children.ContainsKey(pid);
    }
    internal static void SampleSoon() {
        if(active) ThreadPool.QueueUserWorkItem(delegate {
            Sample();
#if SR_PROFILES
            Checkpoint();
#endif
        });
    }
    static void Sample() {
        lock(sampling) {
            KeyValuePair<int,string>[] list;
            lock(gate) list=children.ToArray();
            Event("sample "+Ram()+" children="+list.Length);
            long working=0,priv=0;
            int count=0;
            foreach(var pair in list.Concat(new[]{new KeyValuePair<int,string>(own,"launcher")})) {
                try {
                    using(var p=Process.GetProcessById(pair.Key)) {
                        if(p.HasExited || !Owns(pair.Key)) continue;
                        long ws=p.WorkingSet64, bytes=p.PrivateMemorySize64;
                        Event(pair.Value+" working="+(ws>>20)+" private="+(bytes>>20)+
                            " peak_working="+(p.PeakWorkingSet64>>20)+" cpu_ms="+(long)p.TotalProcessorTime.TotalMilliseconds+
                            " threads="+p.Threads.Count+" handles="+p.HandleCount);
                        working+=ws; priv+=bytes; count++;
                    }
                } catch(Exception e) { Event(pair.Value+" metrics_unavailable hr="+e.HResult); }
            }
            lock(gate) {
                peakPrivate=Math.Max(peakPrivate,priv);
                lastSample="sum processes="+count+" working="+(working>>20)+" private="+(priv>>20)+
                    " peak_sampled_private="+(peakPrivate>>20);
                Event(lastSample);
            }
        }
    }
    internal static string Report() {
        lock(gate) return String.Join(Environment.NewLine,new[]{
            header,machine,"[startup]",String.Join(Environment.NewLine,startup),
            "[recent] dropped="+dropped,String.Join(Environment.NewLine,recent),
            "[errors] total="+faults,String.Join(Environment.NewLine,errors),
            "[last error context]",incident});
    }
    // A single local recovery copy survives an error followed by a restart.
    // Coalesce bursts and replace atomically. Manual exports belong to the user.
    static readonly object disk=new object();
#if SR_PROFILES
    // Only a protected snapshot from the interrupted run can be offered.
    // last-error.log also contains handled errors and is never an upload source.
    static readonly byte[] purpose=Encoding.UTF8.GetBytes("SR Desktop crash v1");
    static string session;
    internal static string TakeInterrupted(out DateTime when) {
        when=DateTime.Now;
        lock(disk) {
            string path=Path.Combine(folder,"session.bin");
            try {
                if(!File.Exists(path)) return null;
                byte[] bytes;
                using(var stream=File.OpenRead(Trial110.Safe(path))) {
                    if(stream.Length<1 || stream.Length>1024*1024) return null;
                    bytes=new BinaryReader(stream).ReadBytes((int)stream.Length);
                }
                var plain=ProtectedData.Unprotect(bytes,purpose,DataProtectionScope.CurrentUser);
                var stamp=new DateTime(BitConverter.ToInt64(plain,0),DateTimeKind.Utc);
                if(stamp<DateTime.UtcNow.AddDays(-7) || stamp>DateTime.UtcNow.AddMinutes(1)) return null;
                var report=new UTF8Encoding(false,true).GetString(plain,8,plain.Length-8);
                if(!report.StartsWith("SR Desktop | ",StringComparison.Ordinal)) return null;
                when=stamp.ToLocalTime();
                return report+Environment.NewLine+"[previous session interrupted]";
            } catch(Exception ex) {
                Event("session unavailable hr="+ex.HResult);
                return null;
            } finally { ClearSession(path); }
        }
    }
    static void ClearSession(string path) {
        try { if(File.Exists(path)) File.Delete(Trial110.Safe(path)); }
        catch(Exception ex) { Event("session cleanup hr="+ex.HResult); }
    }
    internal static void BeginSession() {
        if(machine=="PC pending") Identify();
        lock(disk) {
            session=Path.Combine(folder,"session.bin");
            Checkpoint();
        }
    }
    internal static void EndSession() {
        lock(disk) {
            if(session!=null) {
                ClearSession(session);
                ClearSession(session+".tmp");
            }
            session=null;
        }
    }
    static void Checkpoint() {
        lock(disk) {
            if(session==null) return;
            string tmp=session+".tmp";
            try {
                EnsureFolder();
                ClearSession(tmp);
                var data=BitConverter.GetBytes(DateTime.UtcNow.Ticks).Concat(Encoding.UTF8.GetBytes(Report())).ToArray();
                var bytes=ProtectedData.Protect(data,purpose,DataProtectionScope.CurrentUser);
                using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    stream.Write(bytes,0,bytes.Length);
                if(File.Exists(session)) File.Replace(Trial110.Safe(tmp),Trial110.Safe(session),null);
                else File.Move(Trial110.Safe(tmp),session);
            } catch(Exception ex) {
                Event("session write hr="+ex.HResult);
                ClearSession(tmp);
            }
        }
    }
#endif
    static void EnsureFolder() {
        string root=Path.GetDirectoryName(folder);
        string parent=Path.GetDirectoryName(root);
        Trial110.Safe(Path.GetDirectoryName(parent));
        Directory.CreateDirectory(parent);
        Trial110.Safe(parent);
        Directory.CreateDirectory(root);
        Trial110.Safe(root);
        Directory.CreateDirectory(folder);
        Trial110.Safe(folder);
    }
    static void Flush(bool force) {
        lock(disk) {
            try {
                string path=Path.Combine(folder,"last-error.log");
                if(Directory.Exists(folder)) Trial110.Safe(folder);
                if(File.Exists(path)
                    && File.GetLastWriteTimeUtc(Trial110.Safe(path))<DateTime.UtcNow.AddDays(-7))
                    File.Delete(Trial110.Safe(path));
                lock(gate) {
                    if(!dirty || (!force && clock.ElapsedMilliseconds-lastWrite<10000)) return;
                    lastWrite=clock.ElapsedMilliseconds; dirty=false;
                }
                EnsureFolder();
                string tmp=Path.Combine(Trial110.Safe(folder),"last-error.tmp");
                if(File.Exists(tmp)) File.Delete(Trial110.Safe(tmp));
                Write(tmp,Report());
                if(File.Exists(path)) File.Replace(Trial110.Safe(tmp),Trial110.Safe(path),null);
                else File.Move(Trial110.Safe(tmp),path);
            } catch(Exception e) {
                lock(gate) {
                    if(faults>0) dirty=true;
                    Event("recovery_unavailable hr="+e.HResult);
                }
            }
        }
    }
    internal static void Write(string path,string report) {
        using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        using(var writer=new StreamWriter(stream,Encoding.UTF8)) writer.Write(report);
    }
    internal static void Export(string path) {
        Sample();
        Write(path,Report());
    }
}

// Android has a separate message loop. Register only while one of our windows
// is foreground, and recheck ownership when Windows delivers WM_HOTKEY.
internal sealed class LogShortcut : NativeWindow, IDisposable {
    delegate void Foreground(IntPtr hook,uint ev,IntPtr window,int obj,int child,uint thread,uint time);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint first,uint last,IntPtr module,Foreground callback,uint pid,uint thread,uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out int pid);
    [DllImport("user32.dll",SetLastError=true)] static extern bool RegisterHotKey(IntPtr h,int id,uint modifiers,uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h,int id);
    readonly Foreground callback;
    readonly IntPtr hook;
    readonly System.Windows.Forms.Timer retry=new System.Windows.Forms.Timer {Interval=500};
    bool registered,saving,failed,disposed;
    internal LogShortcut() {
        CreateHandle(new CreateParams {Parent=new IntPtr(-3)});
        callback=delegate { Update(); };
        hook=SetWinEventHook(3,3,IntPtr.Zero,callback,0,0,0);
        retry.Tick+=delegate { Update(); };
        retry.Start();
        Update();
    }
    static bool Focused() {
        int pid;
        return GetWindowThreadProcessId(GetForegroundWindow(),out pid)!=0 && DesktopLog.Owns(pid);
    }
    void Update() {
        if(disposed) return;
        bool want=!saving && Focused();
        if(registered==want) return;
        if(!want) { UnregisterHotKey(Handle,1); registered=false; return; }
        registered=RegisterHotKey(Handle,1,0x4002,0x53);
        if(!registered && !failed) DesktopLog.Event("shortcut_unavailable win32="+Marshal.GetLastWin32Error());
        failed=!registered;
    }
    protected override void WndProc(ref Message m) {
        if(m.Msg==0x312 && m.WParam.ToInt32()==1) {
            if(registered && Focused()) Save();
            return;
        }
        base.WndProc(ref m);
    }
    internal async void Save() {
        if(saving || disposed) return;
        saving=true;
        Update();
        try {
            using(var dialog=new SaveFileDialog {
                Title="Сохранить журнал SR Desktop",Filter="Журнал (*.log)|*.log",
                FileName="SR-Desktop-"+DateTime.Now.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture)+".log",
                RestoreDirectory=true,CreatePrompt=false,OverwritePrompt=false
            }) {
                if(dialog.ShowDialog()!=DialogResult.OK || disposed) return;
                string path=dialog.FileName;
                await Task.Run(()=>DesktopLog.Export(path));
                if(!disposed) MessageBox.Show("Журнал сохранён в файл "+Path.GetFileName(path),"SR Desktop");
            }
        } catch(Exception e) {
            if(disposed) return;
            DesktopLog.Event("export_failed hr="+e.HResult);
            MessageBox.Show("Не удалось сохранить журнал. Нажмите Ctrl+S и выберите другое имя или папку с правом записи. Код "+e.HResult,"SR Desktop");
        } finally { saving=false; Update(); }
    }
    public void Dispose() {
        disposed=true;
        retry.Dispose();
        if(hook!=IntPtr.Zero) UnhookWinEvent(hook);
        if(registered) UnregisterHotKey(Handle,1);
        DestroyHandle();
    }
}
