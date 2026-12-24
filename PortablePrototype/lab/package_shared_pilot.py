"""Local internal test kit. No uploads or discovery of profiles."""
from pathlib import Path
from zipfile import ZipFile, ZIP_DEFLATED, ZIP_STORED
import hashlib
import subprocess
import sys
from build_desktop import BASE, LAB, desktop_version, verified

FILES = """
Bootstrap.cpp Desktop.cs DesktopLog.cs DesktopUpdate.cs Feedback.cs ProfileBook.cs
ProfilePanel.cs Profiles.cs Push110.cs SharedCode.cs SharedPermissions.cs SharedPilot.cs
StoreAutomation.cs StoreBridge.inc StoreDownload.cs StoreJob.cs StoreUpdate.cs
UpdateDownload.cs UpdatePackage.cs WinApk110.cs update-public.xml
PushControl.java PushProbe.java StoreCardProof.java StoreShare.java StoreUi.java PassportActivityToken.java
build_desktop.py build_winapk_110.py desktop_env.py desktop_helper.py WebSession.inc
package_winapk_110.py permission_ru.py push110_java.py winapk-110.patch SmartReserve.png
TestPackage.cs test_shared_store.ps1 test_desktop.ps1 package_shared_pilot.py
""".split()


def pack(exe, digest):
    version = desktop_version()
    if (exe.resolve(strict=True) != exe or exe.parent.parent != BASE or exe.name != "SmartReserve.exe"
            or not exe.parent.name.startswith(f"SR v{version} - ") or not exe.parent.name.endswith(" - SharedStore")):
        raise ValueError("Expected an isolated SharedStore build")
    verified(exe, digest)
    subprocess.run(["powershell.exe", "-NoProfile", "-File", LAB/"test_shared_store.ps1",
                    "-TestExe", exe], check=True, timeout=90)
    top = LAB.parents[1]
    archive = exe.parent / f"SR-Desktop-{version}-SharedStore.zip"
    upstream = verified(BASE/"source.zip", "f12270c3000792b9d485666ed948f1e4df128b5d9abe95ba3daf86a40d19c658")
    with ZipFile(archive, "x", ZIP_DEFLATED) as z:
        z.write(exe, exe.name, compress_type=ZIP_STORED)
        z.writestr("START.txt", (top/"MANAGER.md").read_text("utf8").replace("## ","").replace("# ","").encode("utf-8-sig"))
        z.writestr("SHA256.txt", f"{digest}  SmartReserve.exe\n")
        for name in ("COPYING", "THIRD_PARTY_NOTICES.txt"):
            z.write(top/name, name)
        for name in FILES:
            src = LAB/name
            if src.resolve(strict=True) != src:
                raise ValueError(name)
            z.write(src, "Source/PortablePrototype/lab/"+name)
        with ZipFile(upstream) as original:
            for item in original.infolist():
                rel = item.filename.split("/",1)[1]
                if item.is_dir() or not (rel.startswith(("runtime/","windows/","thirdparty/")) or
                                        rel in ("README.md","LICENSE","THIRD_PARTY_NOTICES.txt","TRADEMARKS.md")):
                    continue
                if ".." in Path(rel).parts or Path(rel).name in ("AGENTS.md", "CLAUDE.md"):
                    continue
                z.writestr("Source/Win.apk-1.1.0/"+rel, original.read(item))
        z.write(LAB/"PILOT_SOURCE.md", "Source/README.md")
        z.write(LAB/"PILOT_SOURCE.md", "Source/PortablePrototype/lab/PILOT_SOURCE.md")
        z.write(top/"MANAGER.md", "Source/MANAGER.md")
    with ZipFile(archive) as z:
        if z.testzip() or any(x.lower().endswith((".apk",".pfx",".jks",".pem",".key")) for x in z.namelist()):
            raise ValueError("Invalid package")
        with z.open(exe.name) as stream:
            if hashlib.file_digest(stream, "sha256").hexdigest() != digest:
                raise ValueError("Wrong executable")
    with archive.open("rb") as stream:
        print(archive.stat().st_size, hashlib.file_digest(stream,"sha256").hexdigest())


if __name__ == "__main__":
    pack(Path(sys.argv[1]).absolute(), sys.argv[2].lower())
