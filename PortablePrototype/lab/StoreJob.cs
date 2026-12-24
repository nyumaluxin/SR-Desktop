using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

// Windows 10+, x64. Assign the job at creation, even before the first thread
// starts. Process.Start followed by AssignProcessToJobObject leaves a crash gap.
internal sealed class StoreJob : IDisposable {
    internal readonly Process Child;
    readonly SafeFileHandle job;

    [StructLayout(LayoutKind.Sequential)]
    struct Startup {
        internal int size;
        internal IntPtr reserved, desktop, title;
        internal int x,y,width,height,columns,rows,fill,flags;
        internal short show,bytes;
        internal IntPtr reserved2,input,output,error,attributes;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Created {
        internal IntPtr process,thread;
        internal int pid,tid;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Limits {
        internal long perProcessTime,perJobTime;
        internal uint flags;
        internal UIntPtr minWorkingSet,maxWorkingSet;
        internal uint activeProcesses;
        internal UIntPtr affinity;
        internal uint priority,scheduling;
        internal ulong reads,writes,other,readBytes,writeBytes,otherBytes;
        internal UIntPtr processMemory,jobMemory,peakProcess,peakJob;
    }

    [DllImport("kernel32.dll",SetLastError=true)]
    static extern SafeFileHandle CreateJobObjectW(IntPtr security,IntPtr name);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool SetInformationJobObject(SafeFileHandle handle,int info,ref Limits limits,int bytes);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool InitializeProcThreadAttributeList(IntPtr list,int count,int flags,ref IntPtr bytes);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool UpdateProcThreadAttribute(IntPtr list,int flags,IntPtr key,ref IntPtr value,IntPtr size,IntPtr previous,IntPtr returned);
    [DllImport("kernel32.dll")]
    static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    static extern bool CreateProcessW(string file,StringBuilder command,IntPtr processSecurity,IntPtr threadSecurity,
        bool inherit,uint flags,byte[] environment,string directory,ref Startup startup,out Created created);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern uint ResumeThread(IntPtr thread);

    StoreJob(SafeFileHandle handle,Process child) {job=handle; Child=child;}

    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool AssignProcessToJobObject(SafeFileHandle handle,IntPtr process);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool IsProcessInJob(IntPtr process,SafeFileHandle handle,out bool inside);

    internal bool HasWriter(int pid) {
        if(pid<=0 || pid==Child.Id) return false;
        try {
            using(var writer=Process.GetProcessById(pid)) {
                bool inside;
                if(!IsProcessInJob(writer.Handle,job,out inside)) throw new Win32Exception();
                return inside && !writer.HasExited;
            }
        } catch(ArgumentException) {return false;}
          catch(InvalidOperationException) {return false;}
    }

    // One commit budget across all profile engines. Keep the UI and store
    // outside it so the user can still change settings after an allocation failure.
    internal static SafeFileHandle ProfileBudget(int gb) {
        if(gb==0) return null;
        const uint jobMemory=0x200;
        var limits=new Limits {flags=jobMemory,jobMemory=new UIntPtr((ulong)gb<<30)};
        var handle=CreateJobObjectW(IntPtr.Zero,IntPtr.Zero);
        if(!handle.IsInvalid && SetInformationJobObject(handle,9,ref limits,Marshal.SizeOf(typeof(Limits)))) return handle;
        var error=new Win32Exception();
        handle.Dispose();
        throw new InvalidDataException("Не удалось настроить лимит памяти.",error);
    }
    internal static Process StartProfile(ProcessStartInfo start,SafeFileHandle budget) {
        var child=Process.Start(start);
        try {
            if(budget!=null && !AssignProcessToJobObject(budget,child.Handle))
                throw new InvalidDataException("Не удалось применить лимит памяти.",new Win32Exception());
            return child;
        } catch {
            using(child) {
                try {if(!child.HasExited) child.Kill();}
                catch(InvalidOperationException) {if(!child.HasExited) throw;}
            }
            throw;
        }
    }

    internal static StoreJob Start(ProcessStartInfo start) {
        if(start.UseShellExecute || !Path.IsPathRooted(start.FileName) || !File.Exists(start.FileName))
            throw new InvalidDataException("Не найден файл запуска RuStore.");
        var job=CreateJobObjectW(IntPtr.Zero,IntPtr.Zero);
        try {
            const uint killOnClose=0x2000;
            var limits=new Limits {flags=killOnClose};
            if(job.IsInvalid || !SetInformationJobObject(job,9,ref limits,Marshal.SizeOf(typeof(Limits))))
                throw new Win32Exception();
            IntPtr bytes=IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero,1,0,ref bytes);
            if(bytes==IntPtr.Zero) throw new Win32Exception();
            IntPtr list=Marshal.AllocHGlobal(bytes);
            try {
                if(!InitializeProcThreadAttributeList(list,1,0,ref bytes)) throw new Win32Exception();
                try {
                    IntPtr handle=job.DangerousGetHandle();
                    const int jobList=0x2000D;
                    if(!UpdateProcThreadAttribute(list,0,(IntPtr)jobList,ref handle,(IntPtr)IntPtr.Size,IntPtr.Zero,IntPtr.Zero))
                        throw new Win32Exception();
                    return Launch(job,start,list);
                } finally {DeleteProcThreadAttributeList(list);}
            } finally {Marshal.FreeHGlobal(list);}
        } catch {
            job.Dispose();
            throw;
        }
    }
    static StoreJob Launch(SafeFileHandle job,ProcessStartInfo start,IntPtr list) {
        var env=start.EnvironmentVariables;
        var entries=env.Keys.Cast<string>().OrderBy(k=>k,StringComparer.OrdinalIgnoreCase).Select(k=>k+"="+env[k]);
        byte[] block=Encoding.Unicode.GetBytes(String.Join("\0",entries)+"\0\0");
        var command=new StringBuilder("\""+start.FileName+"\" "+start.Arguments);
        var info=new Startup {size=Marshal.SizeOf(typeof(Startup)),attributes=list};
        const uint extended=0x80000,unicode=0x400,noWindow=0x8000000,suspended=4;
        Created created;
        if(!CreateProcessW(start.FileName,command,IntPtr.Zero,IntPtr.Zero,false,
            extended|unicode|noWindow|suspended,block,start.WorkingDirectory,ref info,out created))
            throw new Win32Exception();
        using(var native=new SafeFileHandle(created.process,true))
        using(var thread=new SafeFileHandle(created.thread,true)) {
            var child=Process.GetProcessById(created.pid);
            try {
                // Acquire the managed handle before a fast exit can recycle the PID.
                if(child.Handle==IntPtr.Zero || ResumeThread(created.thread)==uint.MaxValue) throw new Win32Exception();
                return new StoreJob(job,child);
            } catch {
                child.Dispose();
                throw;
            }
        }
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool QueryInformationJobObject(SafeFileHandle handle,int info,byte[] buffer,int bytes,out int used);

    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool TerminateJobObject(SafeFileHandle handle,uint code);

    // Called only after taking the write gate and asking the store window to
    // close. A background service may outlive it. Keep the private job handle
    // until Windows confirms that no process can still access the profile.
    internal bool StopBeforeManual(int milliseconds) {
        if(!TerminateJobObject(job,0)) throw new Win32Exception();
        var watch=Stopwatch.StartNew();
        var accounting=new byte[48];
        do {
            int used;
            if(!QueryInformationJobObject(job,1,accounting,accounting.Length,out used) || used!=accounting.Length)
                throw new Win32Exception();
            if(Child.HasExited && BitConverter.ToUInt32(accounting,40)==0) return true;
            System.Threading.Thread.Sleep(50);
        } while(watch.ElapsedMilliseconds<milliseconds);
        return false;
    }
    internal void Stop() {
        job.Dispose();
        if(!Child.WaitForExit(5000)) throw new InvalidDataException("RuStore ещё завершает работу. Повторите запуск позже.");
    }
    public void Dispose() {
        job.Dispose();
        Child.Dispose();
    }
}
