using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Windows.Forms;
using System.Collections;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Timer=System.Windows.Forms.Timer;

[assembly:System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

// Lab only. Load the exact Desktop core without running the Windows bootstrap.
partial class SharedProbe {
    const BindingFlags S=BindingFlags.Static|BindingFlags.NonPublic;
    const BindingFlags I=BindingFlags.Instance|BindingFlags.NonPublic;
    static readonly string Lab=AppDomain.CurrentDomain.BaseDirectory;
    static Type runtime,desktop;
    static string Store;
    const string Package="ru.yandex.smartreserve";
    static object Call(Type type,string name,params object[] args) {
        return type.GetMethod(name,S).Invoke(null,args);
    }
    static object Invoke(object obj,string name,params object[] args) {
        return obj.GetType().GetMethod(name,I).Invoke(obj,args);
    }
    static string Field(object item,string name) {
        return (string)item.GetType().GetField(name,I).GetValue(item);
    }
    static void Bind(string rootHome,string id,bool discover=false) {
        string root=Path.Combine(Lab,discover?"engine-pilot-check":"engine-p3");
        string home=id=="main"?rootHome:Path.Combine(rootHome,"p-"+id);
        runtime.GetField("BaseHome",S).SetValue(null,rootHome);
        runtime.GetField("Selected",S).SetValue(null,id);
        runtime.GetField("Root",S).SetValue(null,root);
        if((string)runtime.GetProperty("Home",S).GetValue(null,null)!=home ||
           (string)runtime.GetField("Root",S).GetValue(null)!=root) throw new InvalidOperationException();
    }
    static void Install() {
        if(Directory.Exists(Store)) throw new InvalidOperationException();
        desktop.GetMethod("SetProcessDPIAware",S).Invoke(null,null);
        Application.EnableVisualStyles();
        using(var form=(Form)Activator.CreateInstance(desktop,I,null,new object[]{false,null,false},null))
        using(var timer=new Timer {Interval=250}) {
            bool clicked=false;
            var elapsed=Stopwatch.StartNew();
            string last=null;
            timer.Tick+=delegate {
                var button=(Button)desktop.GetField("install",I).GetValue(form);
                if(!clicked && button.Visible && button.Enabled && button.Text=="Установить") {
                    clicked=true;
                    button.PerformClick();
                }
                string status=(string)desktop.GetField("status",I).GetValue(form);
                if(status!=last) {Console.WriteLine(status);last=status;}
                if((bool)desktop.GetField("failed",I).GetValue(form) || elapsed.Elapsed.TotalMinutes>35) {
                    Console.WriteLine(desktop.GetField("hint",I).GetValue(form));
                    timer.Stop();
                    form.Close();
                }
            };
            timer.Start();
            if(form.ShowDialog()!=DialogResult.OK || !clicked) {
                var trace=StoreEvents();
                Console.WriteLine("store verified={0} fallback={1} closing job={2}",
                    trace.Any(x=>x.EndsWith(" store installed")),
                    trace.Any(x=>x.EndsWith(" store manual restart")),
                    trace.Any(x=>x.EndsWith(" store closing job")));
                throw new InvalidDataException();
            }
            CheckOperations(1);
        }
    }
    static string[] StoreEvents() {
        var log=runtime.Assembly.GetType("DesktopLog",true);
        var gate=log.GetField("gate",S).GetValue(null);
        lock(gate) return new[]{"startup","recent"}.SelectMany(name=>
            ((IEnumerable)log.GetField(name,S).GetValue(null)).Cast<string>()).ToArray();
    }
    static void CheckOperations(int expected) {
        var lines=StoreEvents();
        int starts=lines.Count(x=>x.Contains(" store viewport="))+lines.Count(x=>x.EndsWith(" store manual restart"));
        int installs=lines.Count(x=>x.EndsWith(" store installed"));
        Console.WriteLine("store starts={0} verified installs={1}",starts,installs);
        if(starts!=expected || installs!=expected) throw new InvalidDataException();
    }
    // Pilot only. Check the store without accepting an update or refreshing code.v1.
    static void Discover() {
        WithCode(false,app=>AccessLinks.RequireIdle(Store,app));
        var record=Path.Combine(Lab,"code.v1");
        var before=File.ReadAllBytes(record);
        var versions=runtime.Assembly.GetType("StoreVersion",true);
        var current=Call(versions,"Read",Store);
        if(current==null) throw new InvalidDataException();
        Call(desktop,"SetProcessDPIAware");
        Application.EnableVisualStyles();
        using(var form=(Form)Activator.CreateInstance(desktop,I,null,new object[]{true,null,false},null))
        using(var timer=new Timer {Interval=250}) {
            var cancel=(System.Threading.CancellationTokenSource)desktop.GetField("stop",I).GetValue(form);
            var clock=Stopwatch.StartNew();
            var task=(Task)Invoke(form,"Discover",current);
            string last=null;
            timer.Tick+=delegate {
                var state=StoreEvents().LastOrDefault(x=>x.Contains(" store "));
                if(state!=last) {Console.WriteLine(state);last=state;}
                if(task.IsCompleted) {timer.Stop();Application.ExitThread();}
                else if(clock.Elapsed.TotalMinutes>6 && !cancel.IsCancellationRequested) cancel.Cancel();
            };
            timer.Start();
            Application.Run();
            if(!task.IsCompleted) throw new InvalidOperationException();
            task.GetAwaiter().GetResult();
            var offer=task.GetType().GetProperty("Result").GetValue(task,null);
            var events=StoreEvents();
            int retries=events.Count(x=>x.EndsWith(" store new card verification") || x.EndsWith(" store retry empty first screen"));
            int manual=events.Count(x=>x.EndsWith(" store manual restart"));
            Console.WriteLine("installed={0} offer={1} retries={2} manual={3} accountSheet={4} ms={5}",
                Field(current,"Name"),offer==null?"none":Field(offer,"Name"),retries,manual,
                events.Any(x=>x.Contains(" store screen=open_under_account")),clock.ElapsedMilliseconds);
            if(retries>1 || manual>1 || events.Any(x=>x.EndsWith(" store installed")) ||
               (offer==null && !events.Any(x=>x.EndsWith(" store open only") || x.EndsWith(" store package not newer"))) ||
               (offer!=null && !(bool)Invoke(offer,"Needed",current))) throw new InvalidDataException();
        }
        WithCode(false,app=>AccessLinks.RequireIdle(Store,app));
        if(!before.SequenceEqual(File.ReadAllBytes(record)) ||
           !(bool)Invoke(current,"Matches",Call(versions,"Read",Store))) throw new InvalidDataException();
        Console.WriteLine("OK: installation and proof unchanged");
    }
    // Only called by the explicit lab update command after all readers stopped.
    static bool Update() {
        var versions=runtime.Assembly.GetType("StoreVersion",true);
        var current=Call(versions,"Read",Store);
        if(current==null) throw new InvalidDataException();
        var target=Call(versions,"Fetch",System.Threading.CancellationToken.None);
        Console.WriteLine("local={0} offered={1}",Field(current,"Name"),Field(target,"Name"));
        if(!(bool)Invoke(target,"Needed",current)) {
            CheckOperations(0);
            return false;
        }
        Call(desktop,"SetProcessDPIAware");
        Application.EnableVisualStyles();
        using(var form=(Form)Activator.CreateInstance(desktop,I,null,new object[]{true,null,false},null))
        using(var timer=new Timer {Interval=250}) {
            Invoke(form,"StartBatch",target);
            Invoke(form,"Step","SmartReserve",1,1);
            var work=(Task<bool>)Invoke(form,"ApplyStoreUpdate",target);
            var elapsed=Stopwatch.StartNew();
            timer.Tick+=delegate {
                if(work.IsCompleted) { timer.Stop(); Application.ExitThread(); }
                else if(elapsed.Elapsed.TotalMinutes>35) form.Close();
            };
            timer.Start();
            Application.Run();
            if(!work.IsCompleted || !work.GetAwaiter().GetResult() ||
               !(bool)Invoke(target,"Matches",Call(versions,"Read",Store))) throw new InvalidDataException();
            CheckOperations(1);
            return true;
        }
    }
    static string SlotId(string slot) {
        return Guid.ParseExact(File.ReadAllText(Path.Combine(Lab,slot+".id")),"N").ToString("N");
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateHardLink(string name,string existing,IntPtr reserved);

    // Only disposable text fixtures, never the two live profiles or the real library.
    static void CheckDeletion() {
        var type=runtime.Assembly.GetType("ProfileBook",true);
        foreach(bool removeMain in new[]{false,true}) {
            string dir=Path.Combine(Lab,Guid.NewGuid().ToString("N"));
            string root=Path.Combine(dir,"profiles");
            Directory.CreateDirectory(dir);
            string common=Path.Combine(dir,"sample.txt");
            File.WriteAllText(common,"shared");
            var book=Activator.CreateInstance(type,I,null,new object[]{root},null);
            var items=(IList)type.GetField("Items",I).GetValue(book);
            Invoke(book,"Add","B","Lab-B",null);
            var victim=items[removeMain?0:1];
            var keep=items[removeMain?1:0];
            string survivor=null,removed=null;
            foreach(var item in items) {
                string home=(string)Call(type,"Folder",root,Field(item,"Id"));
                string data=Directory.CreateDirectory(Path.Combine(home,"Win.apk")).FullName;
                File.WriteAllText(Path.Combine(data,"private.txt"),Field(item,"Id"));
                if(!CreateHardLink(Path.Combine(data,"link.txt"),common,IntPtr.Zero))
                    throw new System.ComponentModel.Win32Exception();
                if(item==keep) survivor=data; else removed=data;
            }
            Invoke(book,"Select",Field(keep,"Id"),false);
            Invoke(book,"DeleteInactive",victim);
            if(Directory.Exists(removed) || File.ReadAllText(common)!="shared" ||
               File.ReadAllText(Path.Combine(survivor,"link.txt"))!="shared" ||
               File.ReadAllText(Path.Combine(survivor,"private.txt"))!=Field(keep,"Id"))
                throw new InvalidDataException();
        }
        Console.WriteLine("OK: deletion of main or B preserves shared file and survivor");
    }
    // Adapt the packaged runtime to the same verification code used in Pilot.
    static string Safe(string path) {return (string)Call(runtime,"Safe",path);}
    static ProcessStartInfo LaunchConverter(string path) {return (ProcessStartInfo)Call(runtime,"Launch",path);}
    static string LocalApp(string path) {return (string)Call(desktop,"LocalApp",path);}
    static void Run(string slot,string app,AccessLinks access=null,Action whenOpen=null) {
        string Profiles=Path.Combine(Lab,access==null?"readers":"permissions");
        var asm=runtime.Assembly;
        var bookType=asm.GetType("ProfileBook",true);
        Bind(Profiles,"main");
        var book=Activator.CreateInstance(bookType,I,null,new object[]{Profiles},null);
        var items=(IList)bookType.GetField("Items",I).GetValue(book);
        if(Field(items[0],"Name")!="A") {
            if(slot!="A" || items.Count!=1) throw new InvalidDataException();
            Invoke(book,"Configure",false,false,0,100);
            Invoke(book,"Rename",items[0],"A","Lab-A");
        }
        if(slot=="B" && items.Count==1) Invoke(book,"Add","B","Lab-B",null);
        var item=items[slot=="A"?0:1];
        string id=Field(item,"Id");
        if(Field(item,"Name")!=slot || Field(item,"Model")!="Lab-"+slot) throw new InvalidDataException();
        Invoke(book,"Select",id,false);
        runtime.GetField("Selected",S).SetValue(null,id);
        Call(runtime,"PrepareProfile");
        var start=(ProcessStartInfo)Call(runtime,"StartFor",id,app);
        var env=start.EnvironmentVariables;
        string home=id=="main"?Profiles:Path.Combine(Profiles,"p-"+id);
        string data=Path.Combine(home,"Win.apk");
        if(env["LOCALAPPDATA"]!=home || env["WEBVIEW2_USER_DATA_FOLDER"]!=Path.Combine(home,"WebViewSmartReserve")
            || start.Arguments!="--data \""+data+"\" --apk \""+app+"\"" || env["MACAPK_BROKER"]!="0"
            || env["WINAPK_PLAY_INSTALLER"]!="0") throw new InvalidOperationException();
        env["SR_DESKTOP_MODEL"]=Field(item,"Model");
        env["SR_PROBE_PROFILE"]="desktop-"+SlotId(access==null?slot:"permission-"+slot);
        string registry=Path.Combine(Store,"installed_apps.json");
        string source=Path.Combine(Store,"installer-of-record.properties");
        env["MACAPK_PM_REGISTRY_FILE"]=registry;
        env["MACAPK_INSTALLER_RECORD_FILE"]=source;
        start.Arguments+=" --sr-shared-code";
        if(access==null) Launch(start,slot,data,null);
        else {
            access.Attach(data);
            using(var answer=new NotificationAnswer(start.WorkingDirectory,slot=="B")) {
                env["SR_DESKTOP_WINDOW"]=answer.Handle.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture);
                Launch(start,slot,data,answer,whenOpen);
            }
        }
    }
    static void Launch(ProcessStartInfo start,string slot,string data,NotificationAnswer answer,Action whenOpen=null) {
        using(var job=StoreJob.Start(start)) {
            if(answer!=null) answer.Job=job;
            var p=job.Child;
            var clock=Stopwatch.StartNew();
            Console.WriteLine("start "+slot);
            string files=Path.Combine(data,@"android\data\data\ru.yandex.smartreserve");
            bool visible=false;
            while(clock.Elapsed.TotalSeconds<150 && !p.WaitForExit(250)) {
                if(answer!=null) Application.DoEvents();
                p.Refresh();
                if(!visible && (bool)Call(runtime.Assembly.GetType("Push110"),"IsAppWindow",p.MainWindowHandle,p.Id)) {
                    visible=true;
                    Console.WriteLine("window ms="+clock.ElapsedMilliseconds);
                }
                string keys=Path.Combine(files,".androidkeystore");
                if(answer!=null && !File.Exists(Path.Combine(data,@"appops\app-ops.json"))) continue;
                if(visible && Directory.Exists(keys) && Directory.EnumerateFiles(keys).Any()
                    && Directory.Exists(Path.Combine(files,"shared_prefs"))
                    && Directory.EnumerateFiles(Path.Combine(files,"shared_prefs"),"*.xml").Any()) {
                    if(whenOpen!=null) {
                        whenOpen();
                        p.Refresh();
                        if(p.HasExited || !(bool)Call(runtime.Assembly.GetType("Push110"),"IsAppWindow",p.MainWindowHandle,p.Id))
                            throw new InvalidOperationException("Lost application window");
                    }
                    if(!p.CloseMainWindow() || !p.WaitForExit(15000)) throw new TimeoutException();
                    Console.WriteLine("exit="+p.ExitCode);
                    if(p.ExitCode!=0 || !job.StopBeforeManual(5000)) throw new InvalidOperationException();
                    return;
                }
            }
            throw new InvalidOperationException("App closed or timed out");
        }
    }
    [STAThread] static int Main(string[] args) {
        try {
            if(new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
                throw new UnauthorizedAccessException();
            var asm=TestPackage.Open(args[0]);
            runtime=asm.GetType("Trial110",true);
            desktop=asm.GetType("Desktop",true);
            Call(asm.GetType("ProfileBook",true),"LongPaths");
            runtime.GetMethod("Safe",S).Invoke(null,new object[]{Lab});
            if(args[1]=="deletion") {CheckDeletion();CheckAccessLinks();return 0;}
            if(args[1]=="components") {
                Bind(Path.Combine(Lab,"validation"),"main");
                using(var form=(Form)Activator.CreateInstance(desktop,I,null,new object[]{true,null,false},null))
                    Invoke(form,"Components");
                return 0;
            }
            string storeId=SlotId("store");
            // Only one probe per lab. A competing update must fail before any network call.
            using(var gate=File.Open(Path.Combine(Lab,"store.id"),FileMode.Open,FileAccess.Read,FileShare.None)) {
                Bind(Lab.TrimEnd(Path.DirectorySeparatorChar),storeId,args[1]=="discover");
                Store=(string)runtime.GetProperty("Profile",S).GetValue(null,null);
                if(args[1]=="install") {
                    Install();
                    WithCode(true,delegate {});
                } else {
                    using(var form=(Form)Activator.CreateInstance(desktop,I,null,new object[]{true,null,false},null))
                        Invoke(form,"Components");
                    if(args[1]=="discover") {Discover();return 0;}
                    if(args[1]=="update") {
                        WithCode(false,app=>AccessLinks.RequireIdle(Store,app));
                        if(!Update()) return 0;
                        WithCode(true,delegate {});
                        return 10;
                    }
                    if(args[1]=="receivers") WithCode(false,CheckReceivers);
                    else if(args[1]=="verify") WithCode(false,delegate {});
                    else if(args[1]=="A" || args[1]=="B") WithCode(false,app=>Run(args[1],app));
                    else if(args[1]=="permission-A" || args[1]=="permission-B") {
                        using(var links=new AccessLinks(Store))
                            WithCode(false,app=>Run(args[1].Substring(11),app,links));
                    }
                    else throw new ArgumentException();
                }
            }
            return 0;
        } catch(Exception e) {
            Console.Error.WriteLine(e.GetBaseException().GetType().Name+" "+e.GetBaseException().StackTrace);
            return 1;
        }
    }
}
