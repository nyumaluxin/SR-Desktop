using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using System.Text;

// Runs the actual bootstrap. Only synthetic A/B profiles created here are driven.
class SessionProbe {
    delegate bool Visit(IntPtr h,IntPtr arg);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visit cb,IntPtr arg);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent,Visit cb,IntPtr arg);
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h,out int pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h,int msg,int a,int b);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,StringBuilder s,int n);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h,int msg,int n,StringBuilder data,int flags,int ms,out IntPtr result);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,[Out]int[] rect);
    static string Text(IntPtr h,bool cls=false) {
        var s=new StringBuilder(256);
        if(cls) GetClassName(h,s,256);
        else { IntPtr r; SendMessageTimeout(h,13,256,s,2,250,out r); }
        return s.ToString();
    }
    static List<IntPtr> Windows(IntPtr parent) {
        var list=new List<IntPtr>();
        Visit cb=delegate(IntPtr h,IntPtr arg){
            int id; GetWindowThreadProcessId(h,out id);
            if(id==shell.Id && IsWindowVisible(h)) list.Add(h);
            return true;
        };
        if(parent==IntPtr.Zero) EnumWindows(cb,parent); else EnumChildWindows(parent,cb,parent);
        return list;
    }
    static int[] Rect(IntPtr h) {var r=new int[4];GetWindowRect(h,r);return r;}
    static Process shell;
    static string root,phase;
    static Stopwatch t=Stopwatch.StartNew();
    static long next;
    static Dictionary<int,string> roles=new Dictionary<int,string>();
    static string Role(Process p) {
        if(p.ProcessName=="Win.apk") return "helper";
        if(p.ProcessName=="msedgewebview2") return "webview";
        using(var q=new ManagementObjectSearcher(new ManagementScope(),new ObjectQuery(
            "SELECT CommandLine FROM Win32_Process WHERE ProcessId="+p.Id),new EnumerationOptions{Timeout=TimeSpan.FromSeconds(2)}))
        using(var rows=q.Get()) foreach(ManagementObject row in rows) using(row) {
            var cmd=row["CommandLine"] as string;
            if(cmd==null) break;
            if(cmd.Contains(" --cds-dump ") || cmd.EndsWith(" --cds-prepare",StringComparison.Ordinal)) return "cds-helper";
            if(p.ProcessName=="java" && cmd.Contains("-Xshare:dump")) return "cds";
            if(cmd.Contains("com.macapk.dex.Main ")) return "dex";
            if(cmd.Contains("com.winapk.tools.AppInstall ")) return "app-install";
            if(p.ProcessName=="java") return cmd.Contains("RuStoreTransport ")?"transport":"java-tool";
            if(cmd.Contains("--gms token-service")) return "gms";
            if(cmd.Contains("PushProbe")) return "receiver";
            if(cmd.Contains("--install-only") || cmd.Contains("--verify-apk")) return "installer";
            if(cmd.Contains("RuStore.apk")) return "store";
            return cmd.Contains(" --apk ")?"app":"runtime-tool";
        }
        return "unknown";
    }
    static void Emit(string role,Process p) {
        Console.WriteLine("{0},{1},{2},{3},{4},{5},{6}",t.ElapsedMilliseconds,phase,role,p.WorkingSet64,p.PrivateMemorySize64,(long)p.TotalProcessorTime.TotalMilliseconds,p.HandleCount);
    }
    static void Sample() {
        if(t.ElapsedMilliseconds<next) return;
        // Process.Start can block for several seconds on first launch.
        // Never backfill missed intervals with duplicate observations.
        next+=1000*((t.ElapsedMilliseconds-next)/1000+1);
        Console.WriteLine("{0},{1},tick,0,0,0,0",t.ElapsedMilliseconds,phase);
        if(!shell.HasExited) {shell.Refresh(); Emit("shell",shell);}
        if(phase=="download" && Windows(IntPtr.Zero).SelectMany(Windows).Any(h=>Text(h)=="Понятно")) {
            Mark("manual-store-prompt");
            throw new InvalidOperationException("API installation unavailable");
        }
        var live=new Dictionary<int,string>();
        var web=new HashSet<int>();
        using(var q=new ManagementObjectSearcher(new ManagementScope(),new ObjectQuery(
            "SELECT ProcessId FROM Win32_Process WHERE Name='msedgewebview2.exe' AND CommandLine LIKE '%"+Path.GetFileName(root)+"%'"),
            new EnumerationOptions{Timeout=TimeSpan.FromSeconds(2)}))
        using(var rows=q.Get()) foreach(ManagementObject row in rows) using(row) web.Add((int)(uint)row["ProcessId"]);
        foreach(string name in new[]{"winapk-runtime","Win.apk","java","msedgewebview2"})
        foreach(var p in Process.GetProcessesByName(name)) using(p) {
            try {
                string role;
                if(name=="msedgewebview2") {
                    // WebView binaries live outside the runtime. Require this lab's data path.
                    if(!web.Contains(p.Id)) continue;
                } else if(!p.MainModule.FileName.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase)) continue;
                if(!roles.TryGetValue(p.Id,out role) || role=="unknown") role=Role(p);
                live[p.Id]=role;
                Emit(role,p);
                if(role=="helper" && Text(p.MainWindowHandle,true)=="WinApkPrompt" &&
                   (p.MainWindowTitle=="SmartReserve" || p.MainWindowTitle=="СмартРезерв"))
                    PostMessage(p.MainWindowHandle,16,0,0);
            } catch(InvalidOperationException) {if(!p.HasExited) throw;}
              catch(System.ComponentModel.Win32Exception) {if(!p.HasExited && roles.ContainsKey(p.Id)) throw;}
        }
        roles=live;
    }
    static void Mark(string value) {
        phase=value;
        Console.WriteLine("{0},{1},event,0,0,0,0",t.ElapsedMilliseconds,value);
    }
    static void Wait(Func<bool> done,int seconds=100) {
        long limit=t.ElapsedMilliseconds+seconds*1000;
        while(!done()) {
            Sample();
            if(t.ElapsedMilliseconds>limit || shell.HasExited) {
                // The shell may have exited normally during the WMI sample.
                if(done()) return;
                throw new Exception("Stopped at "+phase);
            }
            Thread.Sleep(80);
        }
    }
    static void Pause(int seconds) {
        long end=t.ElapsedMilliseconds+seconds*1000;
        Wait(()=>t.ElapsedMilliseconds>=end,seconds+5);
    }
    static void SetMinimized(IntPtr frame,bool minimized) {
        Mark(minimized?"minimizing":"restoring");
        long retryAt=0;
        Wait(()=>{
            if(IsIconic(frame)==minimized) return true;
            if(t.ElapsedMilliseconds>=retryAt) {
                if(!PostMessage(frame,274,minimized?0xf020:0xf120,0))
                    throw new InvalidOperationException("Window command failed");
                retryAt=t.ElapsedMilliseconds+1000;
            }
            return false;
        },5);
    }
    static IntPtr Find(string caption) {
        return Windows(IntPtr.Zero).FirstOrDefault(h=>Text(h).StartsWith(caption,StringComparison.Ordinal));
    }
    static IntPtr AppWindow(IntPtr frame) {
        IntPtr window=IntPtr.Zero;
        EnumChildWindows(frame,delegate(IntPtr h,IntPtr unused) {
            if(IsWindowVisible(h) && Text(h,true)=="WinApkAppWindow") window=h;
            return window==IntPtr.Zero;
        },IntPtr.Zero);
        return window;
    }
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h,[Out]int[] rect);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h,IntPtr dc,int flags);
    // Only the synthetic 1280x800 fixture. Check the two different button widths
    // and the embedded browser. Never enter credentials or persist the frame.
    static bool LoginScreen(IntPtr app,bool passport) {
        bool web=false;
        EnumChildWindows(app,delegate(IntPtr h,IntPtr unused) {
            if(IsWindowVisible(h) && Text(h,true)=="WinApkWebViewHost") web=true;
            return !web;
        },IntPtr.Zero);
        if(web!=passport) return false;
        using(var image=new System.Drawing.Bitmap(1280,800))
        using(var graphics=System.Drawing.Graphics.FromImage(image)) {
            var dc=graphics.GetHdc();
            try { if(!PrintWindow(app,dc,3)) return false; }
            finally { graphics.ReleaseHdc(dc); }
            Func<int,int,bool> white=(x,y)=>{
                var c=image.GetPixel(x,y);
                return c.R>235 && c.G>235 && c.B>235;
            };
            return passport ? white(525,470) && white(755,470) && !white(465,447)
                            : white(465,447) && white(810,447) && !white(465,500);
        }
    }
    static void CheckPassport(IntPtr frame) {
        var app=AppWindow(frame);
        int pid;
        GetWindowThreadProcessId(app,out pid);
        using(var child=Process.GetProcessById(pid)) {
            var size=new int[4];
            if(child.ProcessName!="winapk-runtime" || !child.MainModule.FileName.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase)
               || !GetClientRect(app,size) || size[2]!=1280 || size[3]!=800)
                throw new InvalidDataException("Expected 1280x800 synthetic runtime");
            Action<int,int,int> send=(msg,key,data)=>{
                if(child.HasExited || AppWindow(frame)!=app || !PostMessage(app,msg,key,data))
                    throw new InvalidOperationException("Lost test window");
            };
            Wait(()=>LoginScreen(app,false),40);
            for(int i=0;i<2;i++) {
                Mark("passport-open");
                int point=(447<<16)|640;
                send(512,0,point);
                send(513,1,point);
                send(514,0,point);
                Wait(()=>LoginScreen(app,true),40);
                Mark("passport-cancel");
                for(int back=0;back<2 && !LoginScreen(app,false);back++) {
                    send(256,27,0x10001);
                    send(257,27,unchecked((int)0xc0010001));
                    long until=t.ElapsedMilliseconds+2000;
                    Wait(()=>LoginScreen(app,false) || t.ElapsedMilliseconds>=until,5);
                }
                Wait(()=>LoginScreen(app,false),15);
            }
        }
    }
    [DllImport("kernel32.dll")] static extern IntPtr OpenThread(int access,bool inherit,int id);
    [DllImport("kernel32.dll")] static extern uint SuspendThread(IntPtr thread);
    [DllImport("kernel32.dll")] static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll")] static extern int GetProcessIdOfThread(IntPtr thread);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    static IntPtr Dialog(string prefix) {
        return Windows(IntPtr.Zero).FirstOrDefault(h=>Text(h,true)=="#32770" &&
            Windows(h).Any(c=>Text(c).StartsWith(prefix,StringComparison.Ordinal)));
    }
    static bool unexpectedPrompt;
    static IntPtr Recovery(IntPtr frame,bool accept,bool blocked=false) {
        var app=AppWindow(frame);
        int pid;
        int tid=GetWindowThreadProcessId(app,out pid);
        using(var p=Process.GetProcessById(pid)) {
            if(p.ProcessName!="winapk-runtime" || !p.MainModule.FileName.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase)
                || Role(p)!="app") throw new InvalidOperationException();
            var thread=OpenThread(0x802,false,tid);
            if(thread==IntPtr.Zero) throw new InvalidOperationException();
            try {
                if(GetProcessIdOfThread(thread)!=pid || p.HasExited || AppWindow(frame)!=app ||
                   SuspendThread(thread)==uint.MaxValue) throw new InvalidOperationException();
                try {
                    Mark(accept?"stall-accept":"stall-decline");
                    IntPtr prompt=IntPtr.Zero;
                    Wait(()=>(prompt=Dialog("СмартРезерв не отвечает"))!=IntPtr.Zero,48);
                    PostMessage(prompt,273,accept?6:7,0);
                    Wait(()=>!IsWindowVisible(prompt),5);
                    if(accept && !blocked) Pause(13);
                } finally {
                    if(ResumeThread(thread)==uint.MaxValue) throw new InvalidOperationException();
                }
            } finally {CloseHandle(thread);}
            Mark("resumed");
            if(!accept) {
                Pause(12);
                if(p.HasExited || AppWindow(frame)!=app) throw new InvalidOperationException();
                return frame;
            }
            Wait(()=>p.HasExited,20);
            if(blocked) {
                IntPtr error=IntPtr.Zero;
                Wait(()=>(error=Dialog("Этот профиль уже используется"))!=IntPtr.Zero,20);
                PostMessage(Windows(error).Single(h=>Text(h,true)=="Button"),245,0,0);
                Wait(()=>shell.HasExited,20);
                if(shell.ExitCode!=4) throw new InvalidOperationException();
                Mark("reopen-blocked");
                return IntPtr.Zero;
            }
            IntPtr nextFrame=IntPtr.Zero;
            Wait(()=>{
                var warning=Dialog("Окно профиля ещё открыто");
                if(warning!=IntPtr.Zero) {
                    unexpectedPrompt=true;
                    PostMessage(Windows(warning).Single(h=>Text(h,true)=="Button"),245,0,0);
                }
                var crash=Dialog("Окно СмартРезерва неожиданно");
                if(crash!=IntPtr.Zero) {
                    unexpectedPrompt=true;
                    Mark("unexpected-crash-prompt");
                    PostMessage(crash,273,6,0);
                }
                nextFrame=Find("СмартРезерв · A ·");
                return nextFrame!=IntPtr.Zero && AppWindow(nextFrame)!=IntPtr.Zero && nextFrame!=frame;
            },60);
            return nextFrame;
        }
    }
    static void Update216(IntPtr frame,int choice) {
        Mark(choice==0?"later":choice==1?"decline-install":"retry-update");
        var old=AppWindow(frame);
        var proof=File.ReadAllBytes(Path.Combine(root,"code.v1"));
        if(!Text(frame).Contains("2.16.2")) throw new InvalidDataException();
        IntPtr button=IntPtr.Zero;
        Wait(()=>{
            var icons=Windows(frame).Where(h=>Text(h,true).Contains("BUTTON") && Text(h)=="" &&
                Rect(h)[2]-Rect(h)[0]==Rect(h)[3]-Rect(h)[1]).OrderBy(h=>Rect(h)[1]).Take(3).ToArray();
            if(icons.Length!=3 || icons.Any(h=>Rect(h)[1]!=Rect(icons[0])[1])) return false;
            button=icons.OrderBy(h=>Rect(h)[0]).First();
            return true;
        },40);
        PostMessage(button,245,0,0);
        IntPtr offer=IntPtr.Zero,action=IntPtr.Zero;
        Wait(()=> (offer=Find("Обновление Smart Reserve"))!=IntPtr.Zero &&
            (action=Windows(offer).FirstOrDefault(h=>Text(h)==(choice==0?"Позже":"Обновить")))!=IntPtr.Zero,12);
        PostMessage(action,245,0,0);
        Wait(()=>!IsWindowVisible(offer),5);
        if(choice!=0) {
            IntPtr confirm=IntPtr.Zero;
            Wait(()=>(confirm=Dialog("Версия "))!=IntPtr.Zero,420);
            if(AppWindow(frame)!=old || !Windows(confirm).Any(h=>Text(h).Contains("установить обновление"))) throw new InvalidDataException();
            PostMessage(confirm,273,choice==1?7:6,0);
            Wait(()=>!IsWindowVisible(confirm),5);
        }
        if(choice==2) {
            Wait(()=>!IsWindowVisible(frame),40);
            Wait(()=>Find("СмартРезерв · Основной профиль ·")!=IntPtr.Zero,240);
            Mark("updated");
        } else {
            Wait(()=>!Directory.EnumerateDirectories(root,"download-*").Any(),10);
            if(AppWindow(frame)!=old || !proof.SequenceEqual(File.ReadAllBytes(Path.Combine(root,"code.v1"))) ||
                Directory.Exists(Path.Combine(root,"api.pending"))) throw new InvalidDataException();
            Mark("retained");
        }
    }
    static int Main(string[] args) {
        if(args.Length>0 && args[0]=="permission-fixture") {
            Console.ReadLine();
            return 0;
        }
        try { Run(args); return 0; }
        catch(Exception error) {
            Console.Error.WriteLine("Session failed at {0}: {1}",phase,error.GetType().Name);
            return 1;
        }
    }
    static void Run(string[] args) {
        bool checkCds=Environment.GetEnvironmentVariable("SR_PROBE_CHECK_CDS")=="1";
        Environment.SetEnvironmentVariable("SR_PROBE_CHECK_CDS",null);
        var file=args[0];
        int switches=int.Parse(args[1]),idle=int.Parse(args[2]),tail=int.Parse(args[3]);
        bool reuse=args.Length==7;
        bool passport=Environment.GetEnvironmentVariable("SR_PROBE_PASSPORT")=="1";
        Environment.SetEnvironmentVariable("SR_PROBE_PASSPORT",null);
        if(passport && (!reuse || switches!=0)) throw new InvalidDataException("Use synthetic profile A");
        bool blocked=Environment.GetEnvironmentVariable("SR_PROBE_RECOVERY")=="blocked";
        bool recovery=blocked || Environment.GetEnvironmentVariable("SR_PROBE_RECOVERY")=="1";
        Environment.SetEnvironmentVariable("SR_PROBE_RECOVERY",null);
        if(recovery && reuse) throw new InvalidDataException();
        string id=reuse?args[6]:Guid.NewGuid().ToString("N").Substring(0,8);
        if(!System.Text.RegularExpressions.Regex.IsMatch(id,@"\A[a-f0-9]{8}\z")) throw new InvalidDataException();
        bool store=FileVersionInfo.GetVersionInfo(file).Comments=="SharedStore";
        string folder=(store?"SharedStore-":"DesktopApi-")+id;
        Environment.SetEnvironmentVariable(store?"SR_STORE_TEST_ID":"SR_API_TEST_ID",id);
        root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SmartReserveLab",folder);
        var r=TestPackage.Open(file).GetType("Trial110",true);
        var flags=BindingFlags.Static|BindingFlags.NonPublic;
        if((string)r.GetField("BaseHome",flags).GetValue(null)!=root || Directory.Exists(root)!=reuse) throw new InvalidDataException();
        if(recovery) {
            var method=r.Assembly.GetType("Profiles",true).GetMethod("RequirePermissionAnswer",flags);
            Func<bool> pending=()=>{
                var task=(System.Threading.Tasks.Task)method.Invoke(null,new object[]{Process.GetCurrentProcess().Id});
                try {
                    if(!task.Wait(8000)) throw new TimeoutException();
                    return false;
                } catch(AggregateException error) {
                    if(!(error.GetBaseException() is InvalidDataException)) throw;
                    return true;
                }
            };
            var start=new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,"permission-fixture") {
                UseShellExecute=false,RedirectStandardInput=true,CreateNoWindow=true
            };
            using(var helper=Process.Start(start)) {
                try {if(!pending()) throw new InvalidOperationException();}
                finally {helper.StandardInput.Close();}
                if(!helper.WaitForExit(5000) || pending()) throw new InvalidOperationException();
            }
            Console.Error.WriteLine("OK synthetic permission helper detected and released");
        }
        if(reuse) r.GetMethod("Safe",flags).Invoke(null,new object[]{root});
        bool manual=Environment.GetEnvironmentVariable("SR_PROBE_UPDATE216")=="manual";
        bool update=Environment.GetEnvironmentVariable("SR_PROBE_UPDATE216")=="1";
        if(store && (manual || update || checkCds || Environment.GetEnvironmentVariable("SR_PROBE_CANCEL_PREPARE")=="1"))
            throw new InvalidDataException("API-only probe");
        Environment.SetEnvironmentVariable("SR_PROBE_UPDATE216",null);
        if((update || manual) && (!reuse || switches!=2)) throw new InvalidDataException();
        var marker=Path.Combine(root,update || manual?"update-probe.v1":"session-probe.v1");
        if(reuse) {
            r.GetMethod("Safe",flags).Invoke(null,new object[]{marker});
            if(File.ReadAllText(marker)!=id) throw new InvalidDataException();
        }
        r.GetMethod("RequireLayout",flags).Invoke(null,new object[]{root});
        Console.Error.WriteLine(folder);
        if(!reuse) {
            File.WriteAllText(marker,id);
            File.WriteAllText(Path.Combine(root,"settings.v2"),args[4]+":0:55");
            File.WriteAllText(Path.Combine(root,"restaurants.v1"),"main\n0\nmain\tA\n"+(switches==0?"":Guid.NewGuid().ToString("N")+"\tB\n"));
        }
        if(File.ReadAllText(Path.Combine(root,"settings.v2"))!=args[4]+":0:55" ||
            File.ReadAllLines(Path.Combine(root,"restaurants.v1")).Length!=(switches==0?3:4))
            throw new InvalidDataException("Unexpected lab settings");
        Console.WriteLine("ms,phase,role,ws,private,cpu_ms,handles");
        t.Restart();
        string archive=null;
        DateTime archiveStamp=DateTime.MinValue;
        int last=blocked?2:int.Parse(args[5]);
        bool cancel=Environment.GetEnvironmentVariable("SR_PROBE_CANCEL_PREPARE")=="1";
        Environment.SetEnvironmentVariable("SR_PROBE_CANCEL_PREPARE",null);
        if(cancel && reuse) throw new InvalidDataException();
        for(int run=cancel?-1:reuse?1:0;run<=last;run++) {
            var runtime=(string)r.GetField("Root",flags).GetValue(null);
            Mark(run==0?"cold":Directory.Exists(runtime)?"warm":"prepare");
            using(shell=Process.Start(new ProcessStartInfo(file){UseShellExecute=false,RedirectStandardError=true,RedirectStandardOutput=true})) try {
                shell.BeginErrorReadLine();
                shell.BeginOutputReadLine();
                if(run<=0) {
                    IntPtr button=IntPtr.Zero;
                    Wait(()=> (button=Windows(IntPtr.Zero).SelectMany(Windows).FirstOrDefault(h=>Text(h)=="Установить"))!=IntPtr.Zero);
                    Mark("download");
                    PostMessage(button,245,0,0);
                    if(store) {
                        var runtimePath=(string)r.GetField("Root",flags).GetValue(null);
                        Wait(()=>File.Exists(Path.Combine(runtimePath,"RuStore.apk")),230);
                    } else {
                    Wait(()=>Directory.GetDirectories(root,"download-*").Any() || Find("СмартРезерв ·")!=IntPtr.Zero,120);
                    Wait(()=>File.Exists(Path.Combine(root,"code.v1")) ||
                        Directory.GetDirectories(root,"download-*").Any(d=>File.Exists(Path.Combine(d,"app.apk"))),240);
                    if(run<0) {
                        Mark("cancel-prepare");
                        Wait(()=>roles.ContainsValue("cds") && roles.ContainsValue("cds-helper"),90);
                        shell.Refresh();
                        if(!shell.CloseMainWindow()) throw new InvalidOperationException();
                        Wait(()=>shell.HasExited,20);
                        if(shell.ExitCode!=0 || Directory.EnumerateDirectories(root,"download-*").Any() ||
                           Directory.Exists(Path.Combine(root,"api.pending")) || File.Exists(Path.Combine(root,"code.v1")))
                            throw new InvalidDataException("Interrupted installation was not cleaned up");
                        Mark("cancelled");
                        continue;
                    }
                    }
                    Mark("install");
                    Wait(()=>File.Exists(Path.Combine(root,"code.v1")),store?480:180);
                    if(!store && r.Assembly.GetType("StoreDownload")!=null) {
                        var api=r.Assembly.GetType("RuStoreApi",true);
                        var owner=(string)r.Assembly.GetType("SharedProbe",true).GetField("Store",flags).GetValue(null);
                        var origin=(string)api.GetField("Origin",flags).GetRawConstantValue();
                        if(File.Exists(Path.Combine(runtime,"RuStore.apk")) ||
                           File.ReadAllText(Path.Combine(owner,"installer-of-record.properties"))!=origin)
                            throw new InvalidDataException("Expected API installation without the store app");
                        Console.Error.WriteLine("Verified API source, no RuStore app downloaded");
                    }
                    Mark("first");
                }
                IntPtr frame=IntPtr.Zero;
                for(int step=0;step<=(update?4:run==last?switches:0);step++) {
                    if(step>0) {
                        var buttons=Windows(frame).Where(h=>Text(h,true).Contains("BUTTON") && Text(h)=="" && Rect(h)[2]-Rect(h)[0]>120).OrderBy(h=>Rect(h)[1]).ToArray();
                        if(buttons.Length!=2) throw new Exception("Profile buttons "+buttons.Length);
                        PostMessage(buttons[step%2],245,0,0);
                        IntPtr dialog=IntPtr.Zero;
                        Wait(()=> (dialog=Find("SR Desktop"))!=IntPtr.Zero && Text(dialog,true)=="#32770" &&
                            Windows(dialog).Any(h=>Text(h).StartsWith("Переключиться на профиль")),8);
                        Mark("switch");
                        PostMessage(dialog,273,6,0);
                    }
                    string title="СмартРезерв · "+(step%2==0?(update || manual?"Основной профиль":"A"):"B")+" ·";
                    Wait(()=> (frame=Find(title))!=IntPtr.Zero);
                    Mark("window");
                    IntPtr result;
                    Wait(()=>{
                        var child=AppWindow(frame);
                        return child!=IntPtr.Zero && SendMessageTimeout(child,0,0,null,2,250,out result)!=IntPtr.Zero;
                    });
                    Mark("responsive");
                    if(passport) CheckPassport(frame);
                    if(update && step==0) {Update216(frame,0); Update216(frame,1);}
                    if(update && step==2) {
                        Update216(frame,2);
                        Wait(()=> (frame=Find(title))!=IntPtr.Zero && AppWindow(frame)!=IntPtr.Zero);
                    }
                    if(manual && Text(frame).Contains("2.16.2")) throw new InvalidDataException();
                    if(update && Text(frame).Contains("2.16.2")!=(step<2)) throw new InvalidDataException();
                    if(checkCds) {
                        var cache=Path.Combine(root,"cds-"+Path.GetFileName(runtime));
                        var path=Directory.GetFiles(cache,"framework-*.jsa").Single();
                        if(archive==null) {
                            archive=path;
                            archiveStamp=File.GetLastWriteTimeUtc(path);
                        }
                        if(path!=archive || File.GetLastWriteTimeUtc(path)!=archiveStamp ||
                           File.ReadAllText(Path.ChangeExtension(path,".ok")).Trim()!="mapped" ||
                           Directory.EnumerateFiles(cache,"*.classlist").Any())
                            throw new InvalidDataException("Framework archive not reused");
                    }
                    if(run==1 && step==0) {
                        Pause(idle);
                        SetMinimized(frame,true);
                        Mark("minimized");Pause(3);
                        SetMinimized(frame,false);
                        Mark("restored");
                        if(recovery) {
                            Pause(4);
                            if(blocked) {
                                // Simulate an occupied profile for CheckIdle without opening its data.
                                string fixture=Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location),"winapk-runtime.exe");
                                File.Copy(Assembly.GetExecutingAssembly().Location,fixture);
                                var start=new ProcessStartInfo(fixture,"permission-fixture \""+Path.Combine(root,"Win.apk")+"\"") {
                                    UseShellExecute=false,RedirectStandardInput=true,CreateNoWindow=true
                                };
                                using(var blocker=Process.Start(start)) {
                                    try {Recovery(frame,true,true);}
                                    finally {blocker.StandardInput.Close();blocker.WaitForExit(5000);}
                                }
                                break;
                            }
                            frame=Recovery(frame,false);
                            frame=Recovery(frame,true);
                            Mark("reopened");
                        }
                    }
                    Pause(idle==0 && run!=0?5:7);
                }
                if(blocked && run==1) continue;
                Mark("closing");
                PostMessage(frame,16,0,0);
                Wait(()=>shell.HasExited,35);
                if(shell.ExitCode!=0) throw new Exception("Exit "+shell.ExitCode);
                Mark("exit");
                if(unexpectedPrompt) throw new InvalidOperationException("Repeated restart prompt");
                next=t.ElapsedMilliseconds;
                long end=next+(run==last?tail:0)*1000;
                while(next<=end) {Sample();Thread.Sleep(50);}
            } finally {
                if(!shell.HasExited && (!shell.CloseMainWindow() || !shell.WaitForExit(15000)))
                    Console.Error.WriteLine("Test window still open at "+phase);
            }
        }
    }
}
