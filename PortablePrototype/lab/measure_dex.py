"""Compare DEX conversion in a disposable Desktop extraction. No app startup."""
import hashlib
from pathlib import Path
import subprocess
import sys
import time
import zipfile
from desktop_env import launch_env
from measure_components import lab, probe
from measure_desktop import sample, FLAGS


def compare(engine):
    apk = lab.parents[1] / "app-release-2.16.2-73.apk"
    with apk.open("rb") as source:
        if hashlib.file_digest(source, "sha256").hexdigest() != "7d606def2dd2baa6aa47d7dc1bb8fc010244125cc4037d5b386bf435ab6be43b":
            raise ValueError("Unexpected fixture")
    work = engine.parent.parent
    lib = engine / "lib"
    hierarchy = ";".join(str(lib / (jar + ".jar")) for jar in
                         ("aosp-app", "aosp-views", "aosp-resources", "aosp-graphics", "android-framework"))
    env = launch_env(work / "Win.apk", False)
    reference = None
    modes = {"default": [], "small": ["-Xms32m"], "serial": ["-Xms32m", "-XX:+UseSerialGC"]}
    for i, name in enumerate(("default", "small", "serial", "serial", "small", "default")):
        output = work / f"dex-{i}.jar"
        args = [engine/"bin/winapk-runtime.exe", "--java-main", "--jdk", engine/"jre",
                "--cp", lib/"macapk-loader.jar", "--max-heap-mb", "1024"]
        for option in ["-XX:TieredStopAtLevel=1", *modes[name]]:
            args.extend(["--jvm-option", option])
        args.extend(["com.macapk.dex.Main", "--classpath", hierarchy, apk, output])
        started = time.monotonic()
        with subprocess.Popen(args, cwd=work, env=env, creationflags=FLAGS,
                              stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL) as child:
            try:
                if child.wait(timeout=180):
                    raise RuntimeError(name, child.returncode)
                peak = sample(child)[2:]
            finally:
                if child.poll() is None:
                    child.kill()
                    child.wait(timeout=10)
        elapsed = time.monotonic() - started
        with zipfile.ZipFile(output) as jar:
            entries = sorted((item.filename, hashlib.sha256(jar.read(item)).digest())
                             for item in jar.infolist() if item.filename.endswith(".class"))
        if not entries or (reference is not None and entries != reference):
            raise ValueError("Converted classes differ")
        reference = entries
        print(name, "seconds", round(elapsed, 2), "peak WS/commit MiB", *peak, "classes", len(entries), flush=True)


if __name__ == "__main__":
    probe(Path(sys.argv[1]).resolve(strict=True), experiment=compare)
