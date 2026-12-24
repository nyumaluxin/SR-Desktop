using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

partial class SharedProbe {
    // The unmodified launcher looks up its caller through the local library.
    // Expose only the genuine files of this installation for the lifetime of the job.
    sealed class AccessLinks : IDisposable {
        readonly List<KeyValuePair<string,string>> links=new List<KeyValuePair<string,string>>();
        readonly string store;
        string library;
        internal AccessLinks(string source) {store=source;}

        static uint[] Identity(string path) {
            Safe(path);
            using(var stream=File.OpenRead(path)) {
                var info=new uint[13];
                if(!GetFileInformationByHandle(stream.SafeFileHandle,info))
                    throw new System.ComponentModel.Win32Exception();
                return info;
            }
        }
        internal static void RequireIdle(string root,string app) {
            // Only the installer's own base.apk may alias the library APK.
            if(Identity(Path.Combine(root,"installed_apps.json"))[10]!=1 ||
               Identity(app)[10]!=2 || Identity(Path.ChangeExtension(app,".package"))[10]!=1 ||
               Identity(Path.ChangeExtension(app,".label"))[10]!=1)
                throw new InvalidDataException("Unexpected installation links before update");
        }
        static void SameFile(string source,string target) {
            var a=Identity(source);
            var b=Identity(target);
            if(a[7]!=b[7] || a[11]!=b[11] || a[12]!=b[12])
                throw new InvalidDataException("Unexpected library file");
        }
        internal void Attach(string data,bool receiver=false) {
            Safe(data);
            string dir=Path.Combine(data,"library");
            var names=new List<string>{"installed_apps.json"};
            if(!receiver) foreach(string ext in new[]{".apk",".package",".label"})
                names.Add(Path.Combine("library",Package+ext));
            // A terminated job can leave any subset of these links. Check the entire
            // set before adopting one. Never replace stale files or unrelated data.
            if(Directory.Exists(dir)) {
                Safe(dir);
                foreach(string entry in Directory.EnumerateFileSystemEntries(dir))
                    if(!names.Contains(Path.Combine("library",Path.GetFileName(entry))))
                        throw new InvalidDataException("Unexpected local library");
            }
            foreach(string name in names) {
                string source=Path.Combine(store,name), target=Path.Combine(data,name);
                Safe(source);
                if(File.Exists(target)) SameFile(source,target);
                if(Directory.Exists(target)) throw new InvalidDataException();
            }
            if(!receiver) {
                Directory.CreateDirectory(dir);
                Safe(dir);
                library=dir;
            }
            foreach(string name in names) {
                string source=Path.Combine(store,name), target=Path.Combine(data,name);
                if(!File.Exists(target) && !CreateHardLink(target,source,IntPtr.Zero))
                    throw new System.ComponentModel.Win32Exception();
                SameFile(source,target);
                links.Add(new KeyValuePair<string,string>(source,target));
            }
        }
        public void Dispose() {
            foreach(var entry in links) {
                SameFile(entry.Key,entry.Value);
                File.Delete(entry.Value);
            }
            if(library!=null) Directory.Delete((string)Safe(library));
        }
    }

#if !SR_PILOT
    // No runtime receives these plain text fixtures.
    static void CheckAccessLinks() {
        string dir=Path.Combine(Lab,Guid.NewGuid().ToString("N"));
        string source=Path.Combine(dir,"source"),data=Path.Combine(dir,"reader");
        string library=Path.Combine(data,"library");
        Directory.CreateDirectory(library);
        Directory.CreateDirectory(Path.Combine(source,"library"));
        File.WriteAllText(Path.Combine(source,"installed_apps.json"),"sample");
        foreach(string ext in new[]{".apk",".package",".label"})
            File.WriteAllText(Path.Combine(source,"library",Package+ext),"sample");
        string target=Path.Combine(library,Package+".label");
        string original=Path.Combine(source,"library",Package+".label");
        string registry=Path.Combine(data,"installed_apps.json");
        string app=Path.ChangeExtension(original,".apk");
        if(!CreateHardLink(Path.Combine(source,"base.apk"),app,IntPtr.Zero))
            throw new System.ComponentModel.Win32Exception();
        AccessLinks.RequireIdle(source,app);
        using(var links=new AccessLinks(source)) {
            links.Attach(data,true);
            try {
                AccessLinks.RequireIdle(source,app);
                throw new InvalidOperationException("Update accepted a receiver");
            } catch(InvalidDataException) {
                Console.WriteLine("OK: receiver link blocks update");
            }
            if(!File.Exists(registry) || Directory.GetFileSystemEntries(library).Length!=0)
                throw new InvalidDataException();
        }
        AccessLinks.RequireIdle(source,app);
        if(File.Exists(registry)) throw new InvalidDataException();
        if(!CreateHardLink(target,original,IntPtr.Zero)) throw new System.ComponentModel.Win32Exception();
        using(var links=new AccessLinks(source)) links.Attach(data);
        if(Directory.Exists(library) || File.Exists(Path.Combine(data,"installed_apps.json")) ||
           File.ReadAllText(original)!="sample") throw new InvalidDataException();
        Directory.CreateDirectory(library);
        File.WriteAllText(target,"sample");
        try {
            using(var links=new AccessLinks(source)) links.Attach(data);
            throw new InvalidOperationException("Accepted independent file");
        } catch(InvalidDataException) {
            if(File.ReadAllText(target)!="sample" || File.Exists(Path.Combine(data,"installed_apps.json")))
                throw new InvalidOperationException("Changed unrelated file");
        }
        Console.WriteLine("OK: recovered interrupted links and refused unrelated files");
    }

    // Test-only endpoint of desktop_helper.py's first POST_NOTIFICATIONS question.
    sealed class NotificationAnswer : Form {
        internal StoreJob Job;
        internal bool Answered;
        readonly string helper;
        readonly bool allow;
        internal NotificationAnswer(string engine,bool grant) {
            helper=Path.Combine(engine,@"Win.apk\Win.apk.exe");
            allow=grant;
        }
        [DllImport("ntdll.dll")]
        static extern int NtQueryInformationProcess(IntPtr process,int info,[Out] IntPtr[] data,int size,out int used);
        protected override void WndProc(ref Message m) {
            if(m.Msg!=0x8210) {base.WndProc(ref m);return;}
            m.Result=IntPtr.Zero;
            long pid=m.LParam.ToInt64();
            if(Answered || Job==null || Job.Child.HasExited || m.WParam.ToInt64()!=Job.Child.Id ||
               pid<=0 || pid>int.MaxValue) return;
            try {
                if(!Job.HasWriter((int)pid)) return;
                using(var p=Process.GetProcessById((int)pid)) {
                    int used;
                    var data=new IntPtr[6];
                    if(!helper.Equals(p.MainModule.FileName,StringComparison.OrdinalIgnoreCase) ||
                       NtQueryInformationProcess(p.Handle,0,data,6*IntPtr.Size,out used)!=0 ||
                       used!=6*IntPtr.Size || data[5].ToInt64()!=Job.Child.Id) return;
                    Answered=true;
                    m.Result=new IntPtr(allow?1:2);
                    Console.WriteLine(allow?"notification allow":"notification deny");
                }
            } catch(ArgumentException) {return;}
              catch(InvalidOperationException) {return;}
              catch(System.ComponentModel.Win32Exception) {return;}
        }
    }
#endif
}
