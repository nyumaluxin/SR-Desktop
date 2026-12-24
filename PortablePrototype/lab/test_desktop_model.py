"""Check the model returned to Android code. No customer profile or network."""
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import zipfile

from build_winapk_110 import BASE, TOOLS, verified
from package_winapk_110 import RELEASE
from push110_java import compile_classes, replace_classes


def check(runtime=None):
    jdk = TOOLS / "jdk/jdk-21.0.13.1+2/bin"
    env = {k:v for k,v in os.environ.items() if not k.upper().startswith(
        ("WINAPK_", "MACAPK_", "SR_", "JAVA_", "JDK_", "_JAVA_", "CLASSPATH"))}
    with tempfile.TemporaryDirectory(dir=BASE) as folder:
        tmp = Path(folder)
        if runtime is None:
            with zipfile.ZipFile(verified(BASE/"Win.apk-windows-x64.zip",RELEASE)) as archive:
                classes = compile_classes(tmp,archive,desktop=True)
            jar = tmp / "android-framework.jar"
            jar.write_bytes(replace_classes(jar.read_bytes(),classes,True))
        else:
            runtime=runtime.resolve(strict=True)
        src = tmp/"ModelProbe.java"
        src.write_text("""
import android.os.Build;
import android.os.SystemProperties;
public class ModelProbe {
    public static void main(String[] args) {
        String model = Build.MODEL;
        if (!args[0].equals(model) || !model.equals(SystemProperties.get("ro.product.model")))
            throw new AssertionError("unexpected model");
        System.out.println(model);
        System.out.println(Build.FINGERPRINT);
    }
}
""",encoding="utf8")
        cp = os.pathsep.join([".", "*" if runtime is None else str(runtime/"lib/*")])
        subprocess.run([jdk/"javac.exe","-proc:none","-cp",cp,src],cwd=tmp,env=env,check=True,timeout=45)
        fingerprints=set()
        for selected,expected in [(None,"Mac"), ("Windows","Windows"), ("Tablet Hall 2","Tablet Hall 2"),
                                  ("X"*40,"X"*40), ("X"*41,"Mac"), ("Bad\tValue","Mac")]:
            settings=env.copy()
            if selected:
                settings["SR_DESKTOP_MODEL"]=selected
            cmd=[jdk/"java.exe","-cp",cp,"ModelProbe",expected]
            if runtime is not None:
                settings.update(LOCALAPPDATA=str(tmp),SR_WINAPK_TRIAL="1",MACAPK_BROKER="0")
                cmd=[runtime/"bin/winapk-runtime.exe","--data",tmp/"Win.apk","--java-test",".","ModelProbe",expected]
            out=subprocess.check_output(cmd,
                                        cwd=tmp,env=settings,timeout=20,text=True)
            model,fingerprint=out.strip().splitlines()[-2:]
            fingerprints.add(fingerprint)
            print("Build.MODEL and ro.product.model:",model)
        if len(fingerprints)!=1:
            raise RuntimeError("Build fingerprint changed")
        print("Fingerprint unchanged")


if __name__=="__main__":
    check(Path(sys.argv[1]) if len(sys.argv)==2 else None)
