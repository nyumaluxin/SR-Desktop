using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// External test driver only. Never linked into Desktop. The desktop assembly
// runs its usual entry point, including its mutex, permissions and update checks.
class ManualProbe {
    const BindingFlags S=BindingFlags.NonPublic|BindingFlags.Static;
    const BindingFlags I=BindingFlags.NonPublic|BindingFlags.Instance;
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h,out int pid);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h,int cmd);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h,int msg,int w,int l);
    static Type desktop,push;
    static object stability;
    static bool asked,accepted,welcome,back,download,approved,done,failed;
    static string last,runtime;
    static Stopwatch clock=Stopwatch.StartNew();
    static object Field(object o,string key) {return o.GetType().GetField(key,I).GetValue(o);}
    static object Call(string key,params object[] args) {return desktop.GetMethod(key,S).Invoke(null,args);}
    static void Drive(Form f) {
        var host=(Form)Field(f,"host");
        if(host==null || !host.Visible || host.Opacity!=1) return;
        var surface=(IntPtr)Field(f,"hostHandle");
        var child=GetWindow(surface,5);
        int pid;
        if(child==IntPtr.Zero || GetWindowThreadProcessId(child,out pid)==0) return;
        using(var store=Process.GetProcessById(pid)) {
            if(!String.Equals(store.MainModule.FileName,Path.Combine(runtime,@"Win.apk\bin\winapk-runtime.exe"),
                              StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
            var prompt=(IntPtr)Call("Helper",store);
            var h=prompt==IntPtr.Zero?child:prompt;
            var frame=Call("ReadStore",h,h!=child);
            string state=(string)Field(frame,"Result");
            if(last!=state) {last=state;Console.WriteLine("RuStore "+state);}
            if(!(bool)stability.GetType().GetMethod("Observe",I).Invoke(stability,new object[]{frame,true})) return;
            int kind=(int)Field(frame,"Kind");
            if(store.HasExited || GetWindow(surface,5)!=child || (IntPtr)Call("Helper",store)!=prompt) return;
            if(h==child && !download) {
                if(kind==6 && !back && (int)Field(Call("ReadStore",child,false),"Kind")==6) {
                    back=true;
                    PostMessage(child,256,27,0x10001);
                    PostMessage(child,257,27,unchecked((int)0xC0010001));
                }
                if((kind==1 && !welcome) || kind==2) {
                    var click=desktop.GetMethod("SelectAction",I);
                    if(!(bool)click.Invoke(f,new object[]{store,h,frame,180,kind==1?724:205,null})) return;
                    if(kind==1) welcome=true; else download=true;
                    Console.WriteLine(kind==1?"Accepted store terms":"Selected verified download card");
                }
            } else if(download && !approved && h!=child && kind==3 &&
                      (int)Field(Call("ReadStore",h,true),"Kind")==3 && (IntPtr)Call("Helper",store)==h) {
                // Only the exact 440x221 installation question, never a generic prompt.
                int pos=(189<<16)+250;
                approved=PostMessage(h,513,1,pos) && PostMessage(h,514,0,pos);
                Console.WriteLine("Confirmed verified installation prompt "+approved);
            }
        }
    }
    static void Step() {
        if(!failed && clock.Elapsed.TotalMinutes>=12) throw new TimeoutException();
        foreach(var f in Application.OpenForms.Cast<Form>().ToArray()) {
            if(f.IsDisposed || !f.Visible) continue;
            if(failed) {
                if(f.GetType()==desktop || f.GetType().Name=="DesktopFrame") f.Close();
                continue;
            }
            if(f.GetType()==desktop) {
                if(f.Text=="Обновление Smart Reserve" && asked && !accepted) {
                    var open=f.Controls.OfType<Button>().Single(x=>x.Text=="Открыть RuStore");
                    accepted=true;
                    open.PerformClick();
                    Console.WriteLine("Accepted manual fallback");
                } else if(accepted && f.Text=="Обновляем Smart Reserve") Drive(f);
            }
            if(f.GetType().Name!="DesktopFrame") continue;
            object active=push.GetField("trayOwner",S).GetValue(null);
            if(active==null || (IntPtr)push.GetProperty("AppWindow",I).GetValue(active,null)==IntPtr.Zero) continue;
            var proc=(Process)push.GetProperty("Child",I).GetValue(active,null);
            var permission=(IntPtr)Call("Helper",proc);
            if(permission!=IntPtr.Zero) {PostMessage(permission,16,0,0);continue;}
            if(!asked && f.Text.Contains("2.16.2")) {
                var icon=(NotifyIcon)Field(active,"icon");
                asked=true;
                icon.ContextMenuStrip.Items.Cast<ToolStripItem>().Single(x=>x.Text=="Проверить обновления СмартРезерва…").PerformClick();
                Console.WriteLine("Requested update from tray");
            } else if(accepted && download && !done && !f.Text.Contains("2.16.2")) {
                done=true;
                PostMessage(f.Handle,16,0,0);
            }
        }
    }
    [STAThread] static int Main(string[] args) {
        string id=Environment.GetEnvironmentVariable("SR_API_TEST_ID");
        if(!System.Text.RegularExpressions.Regex.IsMatch(id,@"\A[a-f0-9]{8}\z")) return 2;
        var assembly=TestPackage.Open(args[0]);
        assembly.GetType("ProfileBook",true).GetMethod("LongPaths",S).Invoke(null,null);
        var trial=assembly.GetType("Trial110",true);
        string home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SmartReserveLab","DesktopApi-"+id);
        if((string)trial.GetField("BaseHome",S).GetValue(null)!=home) return 2;
        string marker=(string)trial.GetMethod("Safe",S).Invoke(null,new object[]{Path.Combine(home,"update-probe.v1")});
        if(File.ReadAllText(marker)!=id) return 2;
        runtime=(string)trial.GetField("Root",S).GetValue(null);
        desktop=assembly.GetType("Desktop",true);
        push=assembly.GetType("Push110",true);
        stability=Activator.CreateInstance(desktop.GetNestedType("StoreStability",BindingFlags.NonPublic),true);
        Environment.SetEnvironmentVariable("SR_API_TEST_OFFLINE","1");
        using(var timer=new Timer{Interval=250}) {
            timer.Tick+=delegate {
                timer.Stop();
                try {Step();}
                catch(Exception e) {
                    if(!failed) Console.Error.WriteLine("Manual probe failed: "+e.GetBaseException().GetType().Name);
                    failed=true;
                }
                timer.Start();
            };
            timer.Start();
            int code=(int)Call("Main",(object)new string[0]);
            return !failed && done && code==0?0:4;
        }
    }
}
