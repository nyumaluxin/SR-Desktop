"""Offline comparison with a disposable profile. No account, network or installed APK."""
import ctypes as c
import tempfile
import time
import subprocess
import zipfile
from pathlib import Path
from build_winapk_110 import BASE, TOOLS, verified
from desktop_env import launch_env

ROOT = BASE / "SmartReserve-110-DualQueue"
JVM = ROOT / "Win.apk"
LIB = JVM / "lib"
EXE = JVM / "bin/winapk-runtime.exe"
MANIFEST = "18744f5abe709a94f2102872db8fc45dc78d755a23a3827f96dd400e085c2bd5"

FLAGS = subprocess.CREATE_NO_WINDOW | subprocess.BELOW_NORMAL_PRIORITY_CLASS

class Counters(c.Structure):
    _fields_ = [("cb", c.c_ulong), ("faults", c.c_ulong)] + [
        (s, c.c_size_t) for s in "peak ws pp p np n page peakpage private".split()]

def sample(p):
    row = Counters()
    if not c.windll.psapi.GetProcessMemoryInfo(c.c_void_p(int(p._handle)), c.byref(row), c.sizeof(row)):
        raise c.WinError()
    return [round(getattr(row, k)/2**20, 1) for k in ("ws", "private", "peak", "peakpage")]

def measure(tmp, flags, name, dex):
    profile = tmp / name / "Win.apk"
    profile.mkdir(parents=True)
    env = launch_env(profile, False)
    env.update(MACAPK_BROKER="0", SR110_TRAY="1", SR_PROBE_PROFILE="fixture", MACAPK_LOG_LEVEL="5")
    if dex:
        jar = tmp / (name + ".jar")
        cp = ";".join(str(LIB / (k+".jar")) for k in
                      ["aosp-app","aosp-views","aosp-resources","aosp-graphics","android-framework"])
        args = ["--java-main","--jdk",JVM/"jre","--cp",LIB/"macapk-loader.jar","--max-heap-mb","1024",
                "com.macapk.dex.Main","--classpath",cp,ROOT/"RuStore.apk",jar]
        if flags: env["JAVA_TOOL_OPTIONS"] = flags
    else:
        args = ["--data",profile,"--java-test",".","com.macapk.gms.ReceiverLoad"]
        if flags: env["MACAPK_JVM_OPTS"] = flags
    t = time.monotonic()
    with tempfile.TemporaryFile(dir=tmp) as output, subprocess.Popen(
            [EXE,*args], creationflags=FLAGS, cwd=tmp, env=env, stdin=subprocess.PIPE, stdout=output, stderr=subprocess.STDOUT) as p:
        try:
            if not dex:
                for _ in range(450):
                    if (profile.parent/"ready").exists() or p.poll() is not None: break
                    time.sleep(.1)
                if not (profile.parent/"ready").exists():
                    output.seek(0)
                    raise RuntimeError("fixture did not start",output.read()[-400:])
                row = sample(p)
            p.communicate(b"\n",timeout=180)
            if p.returncode:
                output.seek(0)
                raise RuntimeError(name,p.returncode,output.read()[-300:])
            if dex: row = sample(p)
        finally:
            if p.poll() is None:
                p.kill()
                p.wait(10)
    print(name, round(time.monotonic()-t,2), *(["-", "-", *row[2:]] if dex else row), flush=True)
    if dex:
        with zipfile.ZipFile(jar) as output:
            return sorted((e.filename,e.file_size,e.CRC) for e in output.infolist() if e.filename.endswith(".class"))

def main():
    for line in verified(ROOT/"trial.sha256",MANIFEST).read_text("utf8").splitlines():
        verified(ROOT/line[66:],line[:64].lower())
    with tempfile.TemporaryDirectory(dir=BASE) as folder:
        tmp=Path(folder)
        java=tmp/"ReceiverLoad.java"
        java.write_text("""
package com.macapk.gms;
import java.nio.file.*;
import javax.net.ssl.SSLContext;
public class ReceiverLoad {
    public static void main(String[] args) throws Exception {
        SSLContext.getDefault().createSSLEngine().getEnabledCipherSuites();
        var ctor=McsClient.class.getDeclaredConstructor();
        ctor.setAccessible(true);
        var client=ctor.newInstance();
        var handle=McsClient.class.getDeclaredMethod("handleData",byte[].class);
        handle.setAccessible(true);
        int[] count={0};
        McsClient.setDispatcher((pkg,data)->{
            if(!PushProbe.event(data).equals("FCM_OTHER")) throw new AssertionError();
            count[0]++;
        });
        for(int i=0;i<300;i++)
            handle.invoke(client,Protobuf.writer().string(5,PushProbe.PACKAGE)
                .message(7,Protobuf.writer().string(1,"title").string(2,"sample")).toByteArray());
        if(count[0]!=300) throw new AssertionError();
        Files.createFile(Path.of(System.getenv("LOCALAPPDATA"),"ready"));
        System.in.read();
    }
}""","utf8")
        subprocess.run([TOOLS/"jdk/jdk-21.0.13.1+2/bin/javac.exe","-proc:none","-d",tmp,"-cp",LIB/"*",java],
                        creationflags=FLAGS,cwd=tmp,check=True,env=launch_env(tmp/"empty",False),timeout=45)
        print("case seconds working private peakWS peakCommit (MiB)")
        for run in range(2):
            modes=["","-Xms16m -XX:MinHeapFreeRatio=15 -XX:MaxHeapFreeRatio=30"]
            for idx in ([0,1] if not run else [1,0]):
                measure(tmp,modes[idx],f"receiver{idx}-{run}",False)
        baseline=measure(tmp,"","store0",True)
        if not baseline: raise RuntimeError("empty class list")
        if measure(tmp,"-XX:TieredStopAtLevel=1","store1",True)!=baseline:
            raise RuntimeError("classes differ")
        print("matched classes",len(baseline))

if __name__=="__main__":
    main()
