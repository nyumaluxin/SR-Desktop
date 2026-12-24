using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Threading;

partial class SharedProbe {
    static bool Monitoring(object book) {
        return (bool)book.GetType().GetProperty("Monitor",I).GetValue(book,null);
    }

    // The test fixture replaces only the Java entry point for controlled dispatch.
    // The other mode invokes the packaged receiver without test arguments.
    static bool Listen(object book,object item,string app,bool fixture,Action<object,Process> exercise) {
        if(!Monitoring(book)) return false;
        string slot=Field(item,"Name");
        var start=(ProcessStartInfo)Call(runtime.Assembly.GetType("Profiles"),"ReceiverStart",item,app);
        var env=start.EnvironmentVariables;
        string data=Path.Combine(env["LOCALAPPDATA"],"Win.apk");
        string prefix="--data \""+data+"\" --java-test . ";
        if(start.Arguments!=prefix+"com.macapk.gms.PushProbe" || !start.RedirectStandardInput)
            throw new InvalidDataException();
        env["SR_PROBE_PROFILE"]="desktop-"+SlotId("permission-"+slot);
        env["MACAPK_PM_REGISTRY_FILE"]=Path.Combine(Store,"installed_apps.json");
        env["MACAPK_INSTALLER_RECORD_FILE"]=Path.Combine(Store,"installer-of-record.properties");
        if(fixture) {
            start.WorkingDirectory=Path.Combine(Lab,"fixture");
            start.Arguments=prefix+"com.macapk.loader.SharedAccessTest \""+data+"\" "+
                (slot=="B"?"granted":"denied")+" listen";
        }
        using(var links=new AccessLinks(Store)) {
            links.Attach(data,true);
            var type=runtime.Assembly.GetType("Push110",true);
            using(var session=(IDisposable)Activator.CreateInstance(type,I,null,
                    new object[]{start,item,true,book,IntPtr.Zero,null},null)) {
                var child=(Process)type.GetField("child",I).GetValue(session);
                try {
                    exercise(session,child);
                } finally {
                    Invoke(session,"RequestStop");
                    if(!(bool)Invoke(session,"WaitForStop")) {
                        if(!child.HasExited) child.Kill();
                        if(!child.WaitForExit(5000)) throw new TimeoutException();
                        throw new TimeoutException("Receiver stop");
                    }
                }
                if(child.ExitCode!=0 || Count(session,"READ_ERROR")!=0) throw new InvalidDataException();
            }
        }
        if(File.Exists(Path.Combine(data,"installed_apps.json"))) throw new InvalidDataException();
        return true;
    }

    static int Count(object session,string key) {return (int)Invoke(session,"Read",key);}
    static void Dispatch(object session,Process child,int round,bool allowed) {
        child.StandardInput.Write("E");
        child.StandardInput.Flush();
        if(!SpinWait.SpinUntil(()=>child.HasExited ||
            Count(session,allowed?"FCM_CANCEL":"BLOCKED")>=(allowed?round:2*round),20000))
            throw new TimeoutException("Dispatch");
        Invoke(session,"Collect");
        Invoke(session,"Collect");
        object item=session.GetType().GetField("Item",I).GetValue(session);
        int expected=allowed?round:0;
        if(child.HasExited || Count(session,"DISPATCH")!=round*2 ||
            Count(session,"FCM_NEW")!=expected || Count(session,"FCM_CANCEL")!=expected ||
            Count(session,"BLOCKED")!=(allowed?0:round*2) ||
            (int)item.GetType().GetField("Bookings",I).GetValue(item)!=expected)
            throw new InvalidDataException("Receiver isolation");
    }

    static void CheckReceivers(string app) {
        string root=Path.Combine(Lab,"permissions");
        Bind(root,"main");
        var type=runtime.Assembly.GetType("ProfileBook",true);
        var book=Activator.CreateInstance(type,I,null,new object[]{root},null);
        var items=(IList)type.GetField("Items",I).GetValue(book);
        if(items.Count!=2 || Field(items[0],"Name")!="A" || Field(items[1],"Name")!="B" ||
           Monitoring(book) || Listen(book,items[1],app,false,null)) throw new InvalidDataException();
        Console.WriteLine("OFF no receiver");
        try {
            Invoke(book,"Configure",false,true,0,100);
            foreach(object item in items) {
                if(!Listen(book,item,app,false,delegate(object s,Process child) {
                    if(!SpinWait.SpinUntil(()=>child.HasExited || Count(s,"READY")>0,20000))
                        throw new TimeoutException("Registration");
                    if(child.HasExited && !(bool)Invoke(s,"WaitForStop")) throw new TimeoutException();
                    string state=Count(s,"READY")==1?"READY":
                        Count(s,"BLOCKED")==1?"BLOCKED":"UNKNOWN";
                    string slot=Field(item,"Name");
                    Console.WriteLine(slot+" "+state);
                    if(state!=(slot=="A"?"BLOCKED":"READY")) throw new InvalidDataException();
                    if(slot=="B") {
                        if(!SpinWait.SpinUntil(()=>child.HasExited || Count(s,"LOGIN")>0,30000) ||
                           child.HasExited) throw new TimeoutException("Receiver login");
                        int disconnects=Count(s,"DISCONNECTED");
                        using(var links=new AccessLinks(Store)) Run("A",app,links);
                        if(child.HasExited || Count(s,"DISCONNECTED")!=disconnects ||
                           !(bool)s.GetType().GetField("online",I).GetValue(s))
                            throw new InvalidDataException("Lost B during A");
                        Console.WriteLine("B online across A start and stop");
                        using(var links=new AccessLinks(Store)) Run("A",app,links,delegate {
                            if(child.HasExited) throw new InvalidOperationException();
                            Invoke(s,"RequestStop");
                            if(!(bool)Invoke(s,"WaitForStop") || child.ExitCode!=0) throw new InvalidOperationException();
                        });
                        Console.WriteLine("A survived B stop");
                    }
                })) throw new InvalidOperationException();
            }
            if(!Listen(book,items[1],app,true,delegate(object b,Process pb) {
                Dispatch(b,pb,1,true);
                if(!Listen(book,items[0],app,true,(a,pa)=>Dispatch(a,pa,1,false)))
                    throw new InvalidOperationException();
                Dispatch(b,pb,2,true);
                using(var links=new AccessLinks(Store)) Run("A",app,links);
                Dispatch(b,pb,3,true);
            })) throw new InvalidOperationException();
            Console.WriteLine("A blocked twice, B counted three after receiver and app stop");
        } finally {Invoke(book,"Configure",false,false,0,100);}
    }
}
