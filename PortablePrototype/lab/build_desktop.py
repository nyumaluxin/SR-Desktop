"""Private portable launcher. Package only the frozen, verified Push3 file list."""
import hashlib
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import zipfile
from build_winapk_110 import BASE, LAB, verified
from package_winapk_110 import STORE, RELEASE
from push110_java import compile_classes, replace_classes
from desktop_helper import helper

source = BASE / "SmartReserve-110-Push3"
manifest = verified(source / "trial.sha256", "ecb235b957ea5204ae3b318a9316f17d862890ad36285dceaebf53aabb0034cd")
logo = verified(LAB / "SmartReserve.png", "df0d250e08877b6ae2a1d8b58480463309327a6f2c4a8234980cc494705b4dc3")
cache = BASE / "desktop-110.zip"
items = {line[66:]:line[:64].lower() for line in manifest.read_text("utf8").splitlines()}
assert len(items)==693 and items["RuStore.apk"]==STORE

def pack():
    with tempfile.TemporaryDirectory(dir=BASE) as tmp:
        archive = Path(tmp)/cache.name
        with zipfile.ZipFile(archive,"x",zipfile.ZIP_DEFLATED,compresslevel=2) as out:
            for name,digest in items.items():
                out.write(verified(source/name,digest),name)
        archive.rename(cache)

def build(profiles=False, logs=False, feedback=False):
    if not cache.exists():
        pack()
    out = BASE / ("SR-Desktop" if feedback else "DesktopProfilesLogs" if logs else "DesktopProfiles" if profiles else "Desktop")
    out.mkdir(exist_ok=True)
    csc = Path(os.environ["SystemRoot"])/"Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    with tempfile.TemporaryDirectory(dir=BASE) as tmp:
        exe=Path(tmp)/"SmartReserve.exe"
        patched=helper(Path(tmp))
        with zipfile.ZipFile(verified(BASE/"Win.apk-windows-x64.zip", RELEASE)) as upstream:
            classes=compile_classes(Path(tmp),upstream,desktop=True,probe=profiles)
        bundle=Path(tmp)/"components.zip"
        listing=Path(tmp)/"components.sha256"
        with zipfile.ZipFile(cache) as payload, zipfile.ZipFile(bundle,"x",zipfile.ZIP_DEFLATED,compresslevel=2) as dest:
            if payload.namelist()!=list(items):
                raise ValueError("Unexpected payload")
            lines=[]
            for name,digest in items.items():
                data=payload.read(name)
                if hashlib.sha256(data).hexdigest()!=digest:
                    raise ValueError(name)
                if name=="Win.apk/Win.apk.exe":
                    data=patched.read_bytes()
                if name=="Win.apk/lib/macapk-loader.jar":
                    data=replace_classes(data,classes,False)
                if name=="Win.apk/lib/android-framework.jar":
                    data=replace_classes(data,classes,True)
                dest.writestr(name,data)
                lines.append(hashlib.sha256(data).hexdigest().upper()+"  "+name+"\n")
        listing.write_bytes("".join(lines).encode())
        extras = ["/define:SR_PROFILES", "/r:System.Management.dll", LAB/"ProfileBook.cs",
                  "/r:System.Net.Http.dll", "/r:System.Runtime.Serialization.dll", LAB/"Feedback.cs", LAB/"ProfilePanel.cs", LAB/"Profiles.cs"] if profiles else []
        if profiles:
            tool = Path(tmp)/"apply.exe"
            key = "/resource:"+str(LAB/"update-public.xml")+",update-key"
            subprocess.run([csc,"/nologo","/target:winexe","/platform:x64","/codepage:65001",
                            "/define:UPDATE_HELPER",key,"/out:"+str(tool),LAB/"UpdatePackage.cs"],
                           check=True,timeout=60)
            extras.extend([key,"/resource:"+str(tool)+",update-helper",LAB/"UpdatePackage.cs",
                           LAB/"UpdateDownload.cs",LAB/"DesktopUpdate.cs"])
        subprocess.run([csc,"/nologo","/target:winexe","/platform:x64","/codepage:65001",
                        "/define:SR_DESKTOP;SR_PUSH","/main:Desktop","/r:System.IO.Compression.dll",
                        "/resource:"+str(logo)+",logo","/resource:"+str(bundle)+",payload",
                        "/resource:"+str(listing)+",files","/out:"+str(exe),
                        *extras,LAB/"WinApk110.cs",LAB/"Push110.cs",LAB/"Desktop.cs",LAB/"DesktopLog.cs"],check=True,timeout=120)
        exe.replace(out/exe.name)
    print((out/exe.name).stat().st_size, hashlib.sha256((out/exe.name).read_bytes()).hexdigest())
if __name__=="__main__":
    if sys.argv[1:] not in ([], ["--profiles"], ["--profiles","--logs"], ["--profiles","--feedback"]):
        sys.exit(2)
    build(bool(sys.argv[1:]), "--logs" in sys.argv, "--feedback" in sys.argv)
