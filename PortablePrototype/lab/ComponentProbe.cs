using System;
using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

class ComponentProbe {
    [StructLayout(LayoutKind.Sequential)]
    struct Region {
        public long address, allocation;
        public uint protection;
        public long length;
        public uint state, access, type;
    }
    [DllImport("kernel32.dll")] static extern int VirtualQuery(long p, out Region r, int size);
    [DllImport("psapi.dll", SetLastError=true)]
    static extern bool QueryWorkingSet(IntPtr process, [Out] long[] pages, int bytes);
    static readonly long[] pages=new long[262144];
    static readonly Process self=Process.GetCurrentProcess();
    static void Sample(string phase,long ms) {
        self.Refresh();
        long ws=self.WorkingSet64, commit=self.PrivateMemorySize64, peak=self.PeakWorkingSet64;
        var cpu=self.TotalProcessorTime.TotalMilliseconds;
        if(!QueryWorkingSet(self.Handle,pages,pages.Length*8)) throw new System.ComponentModel.Win32Exception();
        int image=0,mapped=0,own=0;
        Array.Sort(pages,1,(int)pages[0]);
        Region region=new Region();
        for(int i=1;i<=pages[0];i++) {
            long address=pages[i]&~4095L;
            if(address>=region.address+region.length &&
               VirtualQuery(address,out region,Marshal.SizeOf(typeof(Region)))==0) throw new InvalidOperationException();
            if(region.type==0x1000000) image++;
            if(region.type==0x40000) mapped++;
            if((pages[i]&256)==0) own++;
        }
        Console.WriteLine("{0} {1} {2:F1} {3:F1} {4:F1} {5:F1} {6:F1} {7:F1} {8:F0}",
            phase,ms,ws/1048576d,own/256d,commit/1048576d,peak/1048576d,image/256d,mapped/256d,cpu);
    }
    static void CheckBounds(Type desktop) {
        var type=desktop.GetNestedType("PayloadStream",BindingFlags.NonPublic);
        if(type==null) return; // Original comparison build.
        using(var stream=(Stream)Activator.CreateInstance(type,true)) {
            if(stream.CanWrite || stream.Position!=0 || stream.ReadByte()!=80 || stream.ReadByte()!=75)
                throw new InvalidDataException("Bad ZIP start");
            stream.Seek(-1,SeekOrigin.End);
            if(stream.Read(new byte[8],0,8)!=1 || stream.ReadByte()!=-1)
                throw new InvalidDataException("Read outside ZIP");
            foreach(long position in new[]{-1L,stream.Length+1}) {
                try { stream.Position=position; }
                catch(InvalidDataException) { continue; }
                throw new Exception("Seek outside ZIP");
            }
        }
    }
    [STAThread] static int Main(string[] args) {
        try {
            Thread.CurrentThread.CurrentCulture=System.Globalization.CultureInfo.InvariantCulture;
            var asm=TestPackage.Open(args[0]);
            const BindingFlags fields=BindingFlags.Static|BindingFlags.NonPublic;
            const BindingFlags methods=BindingFlags.Instance|BindingFlags.NonPublic;
            var runtime=asm.GetType("Trial110",true);
            var desktop=asm.GetType("Desktop",true);
            string home=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"fixture");
            string root=Path.Combine(home,"engine");
            runtime.GetField("BaseHome",fields).SetValue(null,home);
            runtime.GetField("Root",fields).SetValue(null,root);
            if((string)runtime.GetProperty("Home",fields).GetValue(null,null)!=home ||
               (string)runtime.GetField("Root",fields).GetValue(null)!=root) throw new InvalidOperationException();
            bool cold=!Directory.Exists(root);
            using(var form=(IDisposable)Activator.CreateInstance(desktop,methods,null,new object[]{true,null,false},null)) {
                Sample("before",0);
                var timer=Stopwatch.StartNew();
                try { desktop.GetMethod("Components",methods).Invoke(form,null); }
                catch(TargetInvocationException e) {
                    if(args[1]=="reject" && e.InnerException is InvalidDataException) {
                        CheckBounds(desktop);
                        return 0;
                    }
                    throw;
                }
                if(args[1]=="reject") throw new Exception("Accepted damaged file");
                Sample(cold?"cold":"warm",timer.ElapsedMilliseconds);
                if(args[1]=="idle") { Thread.Sleep(60000); Sample("idle",timer.ElapsedMilliseconds); }
            }
            return 0;
        } catch(Exception e) {Console.Error.WriteLine(e);return 1;}
    }
}
