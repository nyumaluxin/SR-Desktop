import os, subprocess as sp, tempfile, sys
from pathlib import Path
lab=Path(__file__).resolve().parent
base=lab.parent/"build"/"winapk-110-review"
csc=Path(os.environ["SystemRoot"])/"Microsoft.NET/Framework64/v4.0.30319/csc.exe"
def probe(app,idle=False,experiment=None):
    with tempfile.TemporaryDirectory(prefix="SR тест ",dir=base) as d:
        folder=Path(d)
        if folder.resolve()!=folder: raise ValueError("Unexpected fixture path")
        exe=folder/"probe.exe"
        def run(*args):
            result=sp.run(args,cwd=folder,stdout=sp.PIPE,stderr=sp.STDOUT,timeout=150,
                   creationflags=sp.CREATE_NO_WINDOW|sp.BELOW_NORMAL_PRIORITY_CLASS)
            if result.stdout: print(result.stdout.decode("utf8","replace").strip(),flush=True)
            result.check_returncode()
        run(csc,"/nologo","/platform:x64","/out:"+str(exe),lab/"ComponentProbe.cs",lab/"TestPackage.cs")
        print(app.parent.name,"ms WS privateWS commit peakWS image mapped cpuMs",flush=True)
        run(exe,app,"cold")
        if experiment:
            experiment(folder/"fixture/engine/Win.apk")
            return
        sentinel=folder/"fixture/Win.apk/sample"
        sentinel.write_bytes(b"fixture")
        run(exe,app,"idle" if idle else "warm")
        engine=folder/"fixture/engine"
        print("bytes",app.stat().st_size,sum(f.stat().st_size for f in engine.rglob("*") if f.is_file()),flush=True)
        with (engine/"RuStore.apk").open("r+b") as f:
            byte=f.read(1)
            f.seek(0)
            f.write(bytes([byte[0]^1]))
        run(exe,app,"reject")
        if sentinel.read_bytes()!=b"fixture": raise RuntimeError("Profile changed")
if __name__=="__main__":
    probe(Path(sys.argv[1]).resolve(strict=True),"--idle" in sys.argv)
