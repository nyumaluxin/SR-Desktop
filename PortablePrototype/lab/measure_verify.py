"""Measure the bundled APK checker without installing anything."""
import hashlib
from pathlib import Path
import subprocess
import sys
import time
from desktop_env import launch_env
from measure_components import lab, probe
from measure_desktop import FLAGS, sample


def compare(engine):
    apk = lab.parents[1] / "app-release-2.16.2-73.apk"
    with apk.open("rb") as source:
        if hashlib.file_digest(source, "sha256").hexdigest() != "7d606def2dd2baa6aa47d7dc1bb8fc010244125cc4037d5b386bf435ab6be43b":
            raise ValueError("Unexpected fixture")
    work = engine.parent.parent
    expected = {"VERIFIED": "1", "PACKAGE": "ru.yandex.smartreserve",
                "VERSIONCODE": "2000073", "VERSIONNAME": "2.16.2",
                "SIGNER": "aca405ded8b25cb2e8c6da69425d2b4307d087c1276fc06ad5942731ccc51dba"}
    for i, small in enumerate((False, True, True, False, False, True)):
        data = work / f"verify-{i}" / "Win.apk"
        data.mkdir(parents=True)
        env = launch_env(data, False)
        env["MACAPK_BROKER"] = "0"
        if small:
            env["MACAPK_JVM_OPTS"] = "-Xms16m"
        started = time.monotonic()
        with subprocess.Popen([engine/"bin/winapk-runtime.exe", "--data", data, "--verify-apk", apk],
                              env=env, cwd=work, creationflags=FLAGS, stdout=subprocess.PIPE,
                              stderr=subprocess.DEVNULL) as child:
            try:
                result, _ = child.communicate(timeout=90)
                peak = sample(child)[3]
            except subprocess.TimeoutExpired:
                child.kill()
                child.wait(10)
                raise
            lines = result.decode("utf8").splitlines()
            if child.returncode != 4 or any([s for s in lines if s.startswith(k+"\t")] != [k+"\t"+v]
                                            for k, v in expected.items()):
                raise ValueError("APK checker result changed")
            print("16m" if small else "default", "peak MiB", peak, "s", round(time.monotonic()-started, 3), flush=True)


if __name__ == "__main__":
    probe(Path(sys.argv[1]).resolve(strict=True), experiment=compare)
