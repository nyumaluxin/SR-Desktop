"""Compare settings on Desktop 0.4.0.1 with empty profiles and no client requests."""
import subprocess as sp
import sys
import time
import uuid
from pathlib import Path
from desktop_env import launch_env
from measure_components import probe
from measure_desktop import FLAGS, sample


def compare(engine):
    work = engine.parent.parent
    runtime = engine / "bin/winapk-runtime.exe"
    cache = work / "framework"
    children = []
    try:
        for name, initial in (("shared", 32), ("private", 32), ("small", 8)):
            data = work / name / "Win.apk"
            data.mkdir(parents=True)
            env = launch_env(data, False)
            env.update(MACAPK_BROKER="0", SR_PROBE_PROFILE="desktop-" + uuid.uuid4().hex,
                       MACAPK_JVM_OPTS=f"-Xms{initial}m -XX:MinHeapFreeRatio=20 -XX:MaxHeapFreeRatio=40")
            args = [runtime, "--data", data]
            if name == "shared":
                env["WINAPK_CDS_DIR"] = str(cache)
                sp.run([*args, "--cds-prepare"], cwd=work, env=env, creationflags=FLAGS,
                       stdout=sp.DEVNULL, stderr=sp.DEVNULL, check=True, timeout=120)
            child = sp.Popen([*args, "--gms", "token-service"], cwd=work, env=env,
                             creationflags=FLAGS, stdout=sp.DEVNULL, stderr=sp.DEVNULL)
            children.append((name, child))
            time.sleep(8)
            if child.poll() is not None:
                raise RuntimeError("Service stopped before sample")
            if name == "shared" and not any(cache.glob("framework-*.ok")):
                raise RuntimeError("Shared archive not mapped. Use the 0.4.0.1 baseline.")
            print(name, "WS/private/peakWS/peakCommit MiB", *sample(child), flush=True)
        time.sleep(20)
        for name, child in children:
            if child.poll() is not None:
                raise RuntimeError("Service stopped before idle sample")
            print(name, "idle private MiB", sample(child)[1], flush=True)
    finally:
        deadline = time.monotonic() + 340
        for name, child in children:
            try:
                code = child.wait(timeout=max(1, deadline-time.monotonic()))
            except sp.TimeoutExpired:
                child.kill()
                code = child.wait(timeout=10)
            print(name, "exit", code, flush=True)
    if any(child.returncode for _, child in children):
        raise RuntimeError("Unexpected service exit")


if __name__ == "__main__":
    probe(Path(sys.argv[1]).resolve(strict=True), experiment=compare)
