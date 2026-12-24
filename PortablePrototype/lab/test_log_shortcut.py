"""Exercise the packaged shortcut in a temporary launcher window without opening Android."""
import os
import sys
from pathlib import Path
import subprocess
import tempfile
from build_winapk_110 import BASE

source = r'''
using System;
using System.IO;
using System.Windows.Forms;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

class ShortcutTest {
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h,StringBuilder title,int size);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h,int msg,IntPtr w,IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr GetDlgItem(IntPtr h,int id);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool SetWindowText(IntPtr h,string value);
    delegate bool Visit(IntPtr h,IntPtr arg);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h,Visit visit,IntPtr arg);
    [DllImport("user32.dll")] static extern int GetDlgCtrlID(IntPtr h);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,StringBuilder name,int size);
    [STAThread] static int Main(string[] args) {
        var type=TestPackage.Open(args[0]).GetType("DesktopLog");
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Static;
        Application.EnableVisualStyles();
        using(var form=new Form {Text="SmartReserve test", Width=300,Height=100})
        using(var timer=new Timer {Interval=100}) {
            type.GetMethod("Start",flags).Invoke(null,new object[]{Environment.CurrentDirectory});
            var key=(NativeWindow)type.GetField("shortcut",flags).GetValue(null);
            var field=key.GetType().GetField("registered",BindingFlags.NonPublic|BindingFlags.Instance);
            int state=0,ticks=0;
            string output=Path.Combine(Environment.CurrentDirectory,"Экспорт журнала.log");
            int self=System.Diagnostics.Process.GetCurrentProcess().Id;
            timer.Tick+=delegate {
                var h=GetForegroundWindow();
                int pid;
                GetWindowThreadProcessId(h,out pid);
                if(++ticks%30==0) Console.WriteLine("state={0}, foreground={1}, registered={2}",state,pid==self,field.GetValue(key));
                if(pid!=self) return;
                if(state==0 && h==form.Handle && (bool)field.GetValue(key)) {
                    state=1;
                    PostMessage(key.Handle,0x312,(IntPtr)1,(IntPtr)0x530002);
                } else if(state==1 && h!=form.Handle) {
                    var title=new StringBuilder(128);
                    GetWindowText(h,title,128);
                    if(title.ToString()!="Сохранить журнал SR Desktop") return;
                    state=2;
                    PostMessage(h,0x10,IntPtr.Zero,IntPtr.Zero);
                } else if(state==2 && h==form.Handle && (bool)field.GetValue(key)) {
                    state=3;
                    PostMessage(key.Handle,0x312,(IntPtr)1,(IntPtr)0x530002);
                } else if(state==3 && h!=form.Handle) {
                    var title=new StringBuilder(128);
                    GetWindowText(h,title,128);
                    if(title.ToString()!="Сохранить журнал SR Desktop") return;
                    IntPtr edit=IntPtr.Zero;
                    EnumChildWindows(h,delegate(IntPtr child,IntPtr arg) {
                        var cls=new StringBuilder(64);
                        GetClassName(child,cls,64);
                        if(cls.ToString()=="Edit" && GetDlgCtrlID(child)==1001) edit=child;
                        return true;
                    },IntPtr.Zero);
                    if(edit==IntPtr.Zero || !SetWindowText(edit,output)) return;
                    Console.WriteLine("filename set"); state=4;
                    PostMessage(h,0x111,(IntPtr)1,GetDlgItem(h,1));
                } else if(state==4 && File.Exists(output) && h!=form.Handle) {
                    var title=new StringBuilder(128);
                    GetWindowText(h,title,128);
                    if(title.ToString()!="SR Desktop") return;
                    state=5;
                    PostMessage(h,0x10,IntPtr.Zero,IntPtr.Zero);
                } else if(state==5 && h==form.Handle) {
                    form.Close();
                }
            };
            form.Shown+=delegate {System.Windows.Automation.AutomationElement.FromHandle(form.Handle).SetFocus();timer.Start();};
            Application.Run(form);
            type.GetMethod("Stop",flags).Invoke(null,new object[]{0});
            if(state!=5 || !File.ReadAllText(output).Contains("cpu_ms=")) return 1;
            Console.WriteLine("OK: foreground registration, WM_HOTKEY, save dialog, cancel, re-register and export");
            return 0;
        }
    }
}
'''
with tempfile.TemporaryDirectory(prefix="Проверка журнала ", dir=BASE) as folder:
    tmp = Path(folder)
    src = tmp/"ShortcutTest.cs"
    src.write_text(source,encoding="utf-8-sig")
    csc = Path(os.environ["SystemRoot"])/"Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    wpf=csc.parent/"WPF"
    subprocess.run([csc,"/nologo","/platform:x64",*["/r:"+str(wpf/(lib+".dll")) for lib in ("UIAutomationClient","UIAutomationTypes","WindowsBase")],src,Path(__file__).resolve().with_name("TestPackage.cs")],cwd=tmp,check=True,timeout=30)
    build="SR-Desktop" if "--feedback" in sys.argv else "DesktopProfilesLogs"
    exe = Path(sys.argv[2]).resolve(strict=True) if sys.argv[1:2]==["--exe"] else BASE/build/"SmartReserve.exe"
    subprocess.run([tmp/"ShortcutTest.exe",exe],
                   cwd=tmp,check=True,timeout=15)
