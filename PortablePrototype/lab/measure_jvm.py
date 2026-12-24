"""Offline TLS, Android framework and heap pressure. No app, login, network or UI."""
from pathlib import Path
import ctypes as c
import re
import subprocess as sp
import tempfile
import time
from measure_components import probe,base as BASE
from build_winapk_110 import TOOLS
from desktop_env import launch_env
from measure_desktop import sample

jdk=TOOLS/"jdk/jdk-21.0.13.1+2/bin"
flags=sp.CREATE_NO_WINDOW|sp.BELOW_NORMAL_PRIORITY_CLASS
code="""
import java.nio.file.*;
import java.lang.management.*;
import javax.net.ssl.SSLContext;
public class Pressure {
    static volatile byte[][] buffers;
    static void cycle(int n) {
        buffers=new byte[n][];
        for(int i=0;i<n;i++) {
            byte[] b=new byte[256*1024];
            for(int j=0;j<b.length;j+=4096) b[j]=(byte)i;
            buffers[i]=b;
        }
    }
    public static void main(String[] args) throws Exception {
        SSLContext.getDefault().createSSLEngine().getEnabledCipherSuites();
        if(!"Windows".equals(android.os.Build.MODEL)) throw new AssertionError();
        var info=ManagementFactory.getRuntimeMXBean();
        var gc=ManagementFactory.getGarbageCollectorMXBeans();
        System.out.println("options "+info.getInputArguments().stream().filter(x->x.startsWith("-Xm")||x.contains("GC")||x.contains("FreeRatio")).toList());
        for(var bean:gc) System.out.println(bean.getName());
        for(int n:new int[]{64,384,64,64,64,64}) cycle(n);
        Files.createFile(Path.of("ready"));
        System.in.read();
    }
}
"""
def inspect(p,root):
    handle=c.c_void_p(int(p._handle))
    times=[c.c_ulonglong() for _ in range(4)]
    if not c.windll.kernel32.GetProcessTimes(handle,*(c.byref(t) for t in times)): raise c.WinError()
    cpu=round((times[2].value+times[3].value)/10000)
    pages=(c.c_ulonglong*262144)()
    if not c.windll.psapi.QueryWorkingSet(handle,pages,c.sizeof(pages)): raise c.WinError()
    private=sum(not (v&256) for v in pages[1:1+pages[0]])/256
    modules=(c.c_void_p*1024)()
    used=c.c_ulong()
    if not c.windll.psapi.EnumProcessModules(handle,modules,c.sizeof(modules),c.byref(used)): raise c.WinError()
    loaded=[]
    for mod in modules[:used.value//c.sizeof(c.c_void_p)]:
        path=c.create_unicode_buffer(32768)
        if not c.windll.psapi.GetModuleFileNameExW(handle,c.c_void_p(mod),path,len(path)): raise c.WinError()
        if Path(path.value).is_relative_to(root): loaded.append(Path(path.value).name)
    return round(private,1),cpu,sorted(loaded)

def test(tmp,root,i,opts,trace=False):
    d=tmp/str(i)
    profile=d/"Win.apk"
    profile.mkdir(parents=True)
    env=launch_env(profile,False)
    env.update(MACAPK_BROKER="0",SR_DESKTOP_MODEL="Windows",MACAPK_LOG_LEVEL="5",
               MACAPK_JVM_OPTS=opts+(" -Xlog:class+load=info:file=classes.log" if trace else ""))
    start=time.monotonic()
    with tempfile.TemporaryFile(dir=d) as log, sp.Popen([root/"bin/winapk-runtime.exe","--data",profile,
            "--java-test",tmp,"Pressure"],cwd=d,env=env,stdin=sp.PIPE,stdout=log,stderr=sp.STDOUT,creationflags=flags) as p:
        try:
            while not (d/"ready").exists():
                if p.poll() is not None or time.monotonic()-start>45:
                    log.seek(0)
                    raise RuntimeError(log.read()[-450:])
                time.sleep(.01)
            elapsed=round(time.monotonic()-start,3)
            row=sample(p)
            private,cpu,loaded=inspect(p,root)
            p.communicate(b"\n",timeout=15)
            if p.returncode: raise RuntimeError(p.returncode)
            print(i,opts or "default",elapsed,*row,private,cpu,flush=True)
            if trace:
                log.seek(0)
                print([s for s in log.read().decode("utf8","replace").splitlines() if s.startswith(("options ","Copy","MarkSweep"))])
                lines=(d/"classes.log").read_text("utf8",errors="replace")
                print("classes",lines.count("source:"),sorted(set(re.findall(r"/([^/ ]+\.jar)(?:\s|$)",lines))),loaded)
        finally:
            if p.poll() is None:
                p.kill()
                p.wait(10)

def compare(root):
    with tempfile.TemporaryDirectory(dir=BASE) as folder:
        tmp=Path(folder)
        java=tmp/"Pressure.java"
        java.write_text(code,"utf8")
        sp.run([jdk/"javac.exe","-proc:none","-cp",root/"lib/*",java],cwd=tmp,env=launch_env(tmp/"empty",False),
               timeout=40,check=True,creationflags=flags)
        test(tmp,root,"trace","",True)
        modes=["","-Xms32m","-Xms32m -XX:MinHeapFreeRatio=15 -XX:MaxHeapFreeRatio=30",
               "-Xms32m -XX:-UseSerialGC -XX:+UseG1GC","-Xms32m -XX:ReservedCodeCacheSize=64m"]
        print("case seconds WS commit peakWS peakCommit privateWS cpuMs")
        for r in range(3):
            for i,opt in enumerate(modes[r:]+modes[:r]): test(tmp,root,5*r+i,opt)

        # Only this disposable extraction is changed. Keep all JRE modules.
        original=root/"jre"
        modules=re.search(r'MODULES="([^"]+)"',(original/"release").read_text("utf8"))[1].split()
        linked=tmp/"linked"
        sp.run([jdk/"jlink.exe","--strip-debug","--no-header-files","--no-man-pages",
                "--compress=zip-6","--add-modules",",".join(modules),"--output",linked],
               env=launch_env(tmp/"empty",False),cwd=tmp,timeout=120,check=True,creationflags=flags)
        def size(folder):
            return sum(p.stat().st_size for p in folder.rglob("*") if p.is_file())
        print("JRE bytes",len(modules),size(original),size(linked),flush=True)
        original.rename(tmp/"original")
        linked.rename(original)
        test(tmp,root,"linked","")
        (root/"lib/winapk-tools.jar").rename(tmp/"winapk-tools.jar")
        test(tmp,root,"no-tools","")

def main(app):
    probe(app,experiment=compare)

if __name__=="__main__":
    import sys
    main(Path(sys.argv[1]).resolve(strict=True) if len(sys.argv)>1 else BASE/"SR-Desktop/SmartReserve.exe")
