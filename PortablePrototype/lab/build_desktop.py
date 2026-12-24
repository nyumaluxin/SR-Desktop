"""Private portable launcher. Package only the frozen, verified Push3 file list."""
from contextlib import nullcontext
from datetime import datetime
import hashlib
import mmap
import os
from pathlib import Path
import re
import struct
import subprocess
import sys
import tempfile
import zipfile
from build_winapk_110 import BASE, LAB, TOOLS, verified
from package_winapk_110 import STORE, RELEASE
from push110_java import compile_classes, replace_classes
from desktop_helper import audio_runtime, helper

source = BASE / "SmartReserve-110-Push3"
manifest = verified(source / "trial.sha256", "ecb235b957ea5204ae3b318a9316f17d862890ad36285dceaebf53aabb0034cd")
logo = verified(LAB / "SmartReserve.png", "df0d250e08877b6ae2a1d8b58480463309327a6f2c4a8234980cc494705b4dc3")
cache = BASE / "desktop-110.zip"
items = {line[66:]:line[:64].lower() for line in manifest.read_text("utf8").splitlines()}
assert len(items)==693 and items["RuStore.apk"]==STORE

def windows_icon(folder):
    """Package the verified splash logo as a multi-resolution Windows icon."""
    sizes = (16, 20, 24, 32, 40, 48, 64, 96, 128, 256)
    script = r"""
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$source = [Drawing.Bitmap]::new($env:SR_BUILD_LOGO)
try {
    foreach ($size in $env:SR_BUILD_SIZES.Split(',')) {
        $image = [Drawing.Bitmap]::new($source,[int]$size,[int]$size)
        try { $image.Save((Join-Path $PWD "$size.png"),[Drawing.Imaging.ImageFormat]::Png) }
        finally { $image.Dispose() }
    }
} finally { $source.Dispose() }
"""
    subprocess.run(["powershell.exe","-NoProfile","-NonInteractive","-Command",script],
                   cwd=folder,check=True,timeout=30,creationflags=subprocess.CREATE_NO_WINDOW,
                   env=dict(os.environ,SR_BUILD_LOGO=str(logo.resolve()),SR_BUILD_SIZES=",".join(map(str,sizes))))
    icon = folder/"SmartReserve.ico"
    offset = 6 + 16*len(sizes)
    images = bytearray()
    with icon.open("xb") as dest:
        dest.write(struct.pack("<HHH",0,1,len(sizes)))
        for size in sizes:
            png = (folder/f"{size}.png").read_bytes()
            dest.write(struct.pack("<BBBBHHII",size%256,size%256,0,0,1,32,len(png),offset+len(images)))
            images.extend(png)
        dest.write(images)
    return icon

def pack():
    with tempfile.TemporaryDirectory(dir=BASE) as tmp:
        archive = Path(tmp)/cache.name
        with zipfile.ZipFile(archive,"x",zipfile.ZIP_DEFLATED,compresslevel=2) as out:
            for name,digest in items.items():
                out.write(verified(source/name,digest),name)
        archive.rename(cache)

def desktop_version():
    code = (LAB/"UpdatePackage.cs").read_text("utf8")
    return re.search(r'AssemblyVersion\("([0-9]+(?:\.[0-9]+){3})"\)', code)[1]


def isolated_folder(base, variant, now):
    if variant not in ("Desktop", "Store", "SharedStore", "VM", "Profiles", "Logs", "Basic", "P3", "Pilot", "PilotUpdate216", "PilotApi"):
        raise ValueError("Unknown build variant")
    name = f"SR v{desktop_version()} - {now:%Y-%m-%d %H-%M-%S} - {variant}"
    for number in range(1, 1000):
        out = base / (name if number == 1 else f"{name} ({number:03d})")
        try:
            out.mkdir()
        except FileExistsError:
            continue
        if out.resolve() != out:
            raise ValueError("Unexpected build directory")
        return out
    raise FileExistsError(name)


def bootstrap(folder, icon, core, target, channel="Store"):
    """The native entry point must run before CLR activation."""
    tools = TOOLS/"llvm/llvm-mingw-20261215-ucrt-x86_64/bin"
    version = desktop_version()
    (folder/"app.manifest").write_text("""<assembly xmlns="urn:schemas-microsoft-com:asm.v1" manifestVersion="1.0">
    <assemblyIdentity name="SR.Desktop" type="win32" version="1.0.0.0" processorArchitecture="amd64"/>
    <dependency><dependentAssembly><assemblyIdentity type="win32" name="Microsoft.Windows.Common-Controls"
        version="6.0.0.0" processorArchitecture="amd64" publicKeyToken="6595b64144ccf1df" language="*"/></dependentAssembly></dependency>
    <trustInfo xmlns="urn:schemas-microsoft-com:asm.v3"><security><requestedPrivileges>
        <requestedExecutionLevel level="asInvoker" uiAccess="false"/>
    </requestedPrivileges></security></trustInfo>
    <compatibility xmlns="urn:schemas-microsoft-com:compatibility.v1"><application>
        <supportedOS Id="{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}"/>
    </application></compatibility></assembly>""", "ascii")
    (folder/"host.rc").write_text(f"""
1 ICON "{icon.name}"
1 24 "app.manifest"
101 RCDATA "{core.name}"
1 VERSIONINFO
FILEVERSION {version.replace('.',',')}
PRODUCTVERSION {version.replace('.',',')}
FILEOS 0x40004
FILETYPE 1
BEGIN
 BLOCK "StringFileInfo"
 BEGIN
  BLOCK "040904b0"
  BEGIN
   VALUE "Comments", "{channel}"
   VALUE "FileDescription", "SR Desktop"
   VALUE "ProductName", "SR Desktop"
   VALUE "FileVersion", "{version}"
   VALUE "ProductVersion", "{version}"
   VALUE "OriginalFilename", "SmartReserve.exe"
  END
 END
 BLOCK "VarFileInfo"
 BEGIN
  VALUE "Translation", 0x409, 1200
 END
END
""", "ascii")
    subprocess.run([tools/"windres.exe","host.rc","host.obj"],cwd=folder,check=True,timeout=45)
    subprocess.run([tools/"clang++.exe","-DUNICODE","-D_UNICODE","-std=c++17","-O2","-static",
                    "-municode","-mwindows",LAB/"Bootstrap.cpp","host.obj","-o",target,
                    "-lcomctl32","-lshell32","-lole32","-lwintrust","-lwinhttp","-lcrypt32","-lversion","-luuid"],
                   cwd=folder,check=True,timeout=90)


def build(profiles=False, logs=False, feedback=False, *, isolated=False, vm=False, shared=False, pilot=False, local216=False, vm216=False, api=False, api_vm216=False, shared_store=False):
    if shared_store:
        if api or api_vm216 or local216 or vm216 or vm:
            raise ValueError("SharedStore requires the official store and a separate home")
        pilot=True
    if api_vm216:
        api=True
    if api:
        if vm216 or local216 or vm:
            raise ValueError("API requires its own isolated build")
        pilot=True
    if vm216:
        local216=True
    if local216:
        pilot=True
    if pilot:
        shared=True
    if shared and not (profiles and feedback and isolated and not vm):
        raise ValueError("P3 requires an isolated Desktop lab build")
    if not isolated:
        if not cache.exists():
            pack()
        out = BASE / ("SR-Desktop" if feedback else "DesktopProfilesLogs" if logs else "DesktopProfiles" if profiles else "Desktop")
        out.mkdir(exist_ok=True)
    csc = Path(os.environ["SystemRoot"])/"Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    with tempfile.TemporaryDirectory(dir=BASE) as tmp:
        exe=Path(tmp)/"SmartReserve.exe"
        icon=windows_icon(Path(tmp))
        download_store=shared_store or (api and not api_vm216)
        patched=helper(Path(tmp),pilot=pilot,store_ui=not api_vm216,translate_install=download_store)
        runtime=audio_runtime(Path(tmp), shared=shared,store_ui=not api_vm216,
                              desktop_api=shared_store or (api and not api_vm216)) if profiles else None
        with zipfile.ZipFile(verified(BASE/"Win.apk-windows-x64.zip", RELEASE)) as upstream:
            classes=compile_classes(Path(tmp),upstream,desktop=True,probe=profiles,store_ui=not api_vm216,
                                    desktop_api=shared_store or (api and not api_vm216))
        if api:
            subprocess.run([TOOLS/"jdk/jdk-21.0.13.1+2/bin/javac.exe", "-d", tmp,
                            "-encoding", "UTF-8", LAB/"RuStoreTransport.java"], check=True, timeout=60)
        bundle=Path(tmp)/"components.zip"
        listing=Path(tmp)/"components.sha256"
        with (nullcontext() if isolated else zipfile.ZipFile(cache)) as payload, zipfile.ZipFile(
                bundle,"x",zipfile.ZIP_DEFLATED,compresslevel=6 if download_store else 2) as dest:
            if payload and payload.namelist()!=list(items):
                raise ValueError("Unexpected payload")
            lines=[]
            for name,digest in items.items():
                if (api_vm216 or download_store) and name=="RuStore.apk":
                    continue
                data=payload.read(name) if payload else (source/name).read_bytes()
                if hashlib.sha256(data).hexdigest()!=digest:
                    raise ValueError(name)
                if runtime and name=="Win.apk/bin/winapk-runtime.exe":
                    data=runtime.read_bytes()
                if name=="Win.apk/Win.apk.exe":
                    data=patched.read_bytes()
                if name=="Win.apk/lib/macapk-loader.jar":
                    data=replace_classes(data,classes,False)
                    if api:
                        import io
                        jar=io.BytesIO(data)
                        with zipfile.ZipFile(jar,"a") as z:
                            z.write(Path(tmp)/"RuStoreTransport.class","RuStoreTransport.class")
                        data=jar.getvalue()
                if profiles and name=="Win.apk/lib/aosp-app.jar":
                    data=replace_classes(data,classes,False,aosp=True)
                if name=="Win.apk/lib/android-framework.jar":
                    data=replace_classes(data,classes,True)
                dest.writestr(name,data)
                lines.append(hashlib.sha256(data).hexdigest().upper()+"  "+name+"\n")
        listing.write_bytes("".join(lines).encode())
        locator=Path(tmp)/"offset"
        marker=os.urandom(16)
        locator.write_bytes(marker)
        extras = ["/define:SR_PROFILES", "/r:System.Management.dll", LAB/"ProfileBook.cs",
                  "/r:System.Net.Http.dll", "/r:System.Runtime.Serialization.dll", "/r:System.Security.dll", LAB/"Feedback.cs", LAB/"ProfilePanel.cs", LAB/"Profiles.cs"] if profiles else []
        if profiles and not api:
            extras.extend(["/define:SR_STORE_UIA", LAB/"StoreAutomation.cs",
                           *["/r:"+str(csc.parent/"WPF"/(n+".dll")) for n in
                             ("UIAutomationClient", "UIAutomationTypes", "WindowsBase")]])
        if profiles:
            tool = Path(tmp)/"apply.exe"
            key = "/resource:"+str(LAB/"update-public.xml")+",update-key"
            subprocess.run([csc,"/nologo","/target:winexe","/platform:x64","/codepage:65001",
                            "/define:UPDATE_HELPER",*(["/define:SR_API"] if api else []),key,"/out:"+str(tool),LAB/"UpdatePackage.cs"],
                           check=True,timeout=60)
            extras.extend([key,"/resource:"+str(tool)+",update-helper",LAB/"UpdatePackage.cs",
                           LAB/"UpdateDownload.cs",LAB/"DesktopUpdate.cs",LAB/"StoreUpdate.cs"])
        if pilot:
            extras.extend(["/define:SR_PILOT",LAB/"SharedPilot.cs",LAB/"SharedCode.cs",LAB/"SharedPermissions.cs"])
        if download_store:
            extras.extend(["/define:SR_DOWNLOAD_STORE", LAB/"StoreDownload.cs"])
        if shared_store:
            extras.append("/define:SR_SHARED_STORE")
        if api:
            extras.extend(["/define:SR_API", LAB/"RuStoreApi.cs"])
        if api_vm216:
            extras.append("/define:SR_API_VM216")
        if local216:
            extras.append("/define:SR_LOCAL_216")
        if vm216:
            extras.extend(["/define:SR_VM_216", LAB/"VmUpdate216.cs"])
        core=Path(tmp)/"DesktopCore.dll" if profiles else exe
        managed=["/target:winexe","/main:DesktopEntry","/define:SR_NATIVE_HOST"] if profiles else [
            "/target:winexe","/main:Desktop","/win32icon:"+str(icon),"/resource:"+str(bundle)+",payload"]
        subprocess.run([csc,"/nologo",*managed,"/platform:x64","/codepage:65001",
                        "/define:SR_DESKTOP;SR_PUSH","/r:System.IO.Compression.dll",
                        "/resource:"+str(logo)+",logo",
                        "/resource:"+str(locator)+",offset",
                        "/resource:"+str(listing)+",files","/out:"+str(core),
                        *extras,LAB/"WinApk110.cs",LAB/"Push110.cs",LAB/"Desktop.cs",LAB/"StoreJob.cs",LAB/"DesktopLog.cs"],check=True,timeout=120)
        if profiles:
            bootstrap(Path(tmp),icon,core,exe,"SharedStore" if shared_store else "VM216" if api_vm216 else "SharedApi1" if api else "Pilot" if pilot else "Store")
            with exe.open("ab") as dest, bundle.open("rb") as source_zip:
                import shutil
                shutil.copyfileobj(source_zip,dest)
        # Record the raw ZIP extent before signing. Never guess the PE section layout.
        with exe.open("r+b") as file, mmap.mmap(file.fileno(),0) as image, bundle.open("rb") as source_zip:
            with mmap.mmap(source_zip.fileno(),0,access=mmap.ACCESS_READ) as archive:
                start=image.find(archive)
                pos=image.find(marker)
                if start<0 or pos<0 or image.find(marker,pos+1)>=0:
                    raise ValueError("Missing payload or ambiguous offset resource")
                image[pos:pos+16]=start.to_bytes(8,"little")+len(archive).to_bytes(8,"little")
        if isolated:
            variant = "VM" if vm else "Store" if feedback else "Logs" if logs else "Profiles" if profiles else "Basic"
            out = isolated_folder(BASE, "SharedStore" if shared_store else "VM" if api_vm216 else "Desktop" if api else "VM" if vm216 else "PilotUpdate216" if local216 else "Pilot" if pilot else "P3" if shared else variant, datetime.now())
        exe.replace(out/exe.name)
    print((out/exe.name).stat().st_size, hashlib.sha256((out/exe.name).read_bytes()).hexdigest())
    return out/exe.name
if __name__=="__main__":
    args=sys.argv[1:]
    isolated=args[-1:]==["--isolated"]
    if isolated:
        args=args[:-1]
    vm216=args[-1:]==["--pilot-vm216"]
    local216=vm216 or args[-1:]==["--pilot-update216"]
    api_vm216=args[-1:] in (["--internal-vm216"],["--pilot-api-vm216"])
    api=api_vm216 or args[-1:] in (["--internal"],["--pilot-api"])
    shared_store=args[-1:]==["--shared-store"]
    pilot=shared_store or api or local216 or args[-1:]==["--pilot"]
    shared=pilot or args[-1:]==["--p3"]
    if shared:
        args=args[:-1]
    if args not in ([], ["--profiles"], ["--profiles","--logs"], ["--profiles","--feedback"]):
        sys.exit(2)
    print(build(bool(args), "--logs" in args, "--feedback" in args, isolated=isolated, shared=shared, pilot=pilot, local216=local216, vm216=vm216, api=api, api_vm216=api_vm216, shared_store=shared_store))
