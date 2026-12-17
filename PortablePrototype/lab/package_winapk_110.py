"""Stage a private trial from an immutable release and locally built host files."""
from pathlib import Path
import hashlib
import io
import os
import subprocess
import sys
import tempfile
import zipfile

from build_winapk_110 import BASE, TOOLS, LAB, verified
from desktop_env import launch_env

RELEASE = "1ee6d70e05128d6c20ba201f49b50faaf0322a23045db098c80504050989698b"
STORE = "5a972c53031a4e7c3cca1095cf70eed53df9c83c414492020d59cabc227812fa"
TARGET = BASE / "SmartReserve-110"
NATIVE = ("Win.apk.exe", "bin/winapk-runtime.exe", "bin/winapk-aot.exe",
          "bin/macapk-translator.exe", "bin/winapk-guest-stub.dll")
ASSETS = {"LICENSE.txt", "THIRD_PARTY_NOTICES.txt", "bin/aosp-hwui.dll",
          "bin/d3dcompiler_47.dll", "bin/libEGL.dll", "bin/libGLESv2.dll",
          "bin/vk_swiftshader.dll", "bin/vk_swiftshader_icd.json", "bin/vulkan-1.dll",
          "bin/WebView2Loader.dll", "bin/winapk.png"}


def framework(data, tmp):
    # Only rebuild Win.apk's missing framework constants. No Android application is edited.
    cls = "android/system/OsConstants"
    javac = TOOLS / "jdk/jdk-21.0.13.1+2/bin/javac.exe"
    java = BASE / "source/runtime/java" / (cls + ".java")
    subprocess.run([javac, "-encoding", "UTF-8", "-d", tmp, java], check=True, timeout=45)
    replacement = (tmp / (cls + ".class")).read_bytes()
    if b"_SC_PHYS_PAGES" not in replacement:
        raise ValueError("Missing OsConstants patch")
    result = io.BytesIO()
    with zipfile.ZipFile(io.BytesIO(data)) as src, zipfile.ZipFile(result, "w") as dest:
        if src.namelist().count(cls + ".class") != 1 or any(n.endswith((".RSA", ".SF", ".DSA")) for n in src.namelist()):
            raise ValueError("Unexpected framework archive")
        for item in src.infolist():
            dest.writestr(item, replacement if item.filename == cls + ".class" else src.read(item))
    return result.getvalue()


def stage(push=False, probe=False):
    push = push or probe
    archive = verified(BASE / "Win.apk-windows-x64.zip", RELEASE)
    store = verified(TOOLS / "RuStore.apk", STORE)
    target = BASE / "SmartReserve-110-Push3" if push else TARGET
    if probe:
        target = BASE / "SmartReserve-110-DualQueue"
    if target.exists() or target.resolve() != target:
        raise FileExistsError("Нужен новый каталог стенда SmartReserve-110")
    with tempfile.TemporaryDirectory(dir=BASE) as tmp:
        root = Path(tmp) / "trial"
        root.mkdir()
        manifest = {}

        def write(name, data):
            path = root / name
            path.resolve().relative_to(root)
            path.parent.mkdir(exist_ok=True, parents=True)
            with path.open("xb") as f:
                f.write(data)
            manifest[name] = hashlib.sha256(data).hexdigest().upper()

        with zipfile.ZipFile(archive) as release:
            if push:
                from push110_java import compile_classes, replace_classes
                classes = compile_classes(Path(tmp), release, desktop=probe, probe=probe)
            for entry in release.infolist():
                name = entry.filename.removeprefix("Win.apk/")
                if entry.is_dir() or not entry.filename.startswith("Win.apk/"):
                    continue
                if name in ASSETS or name.startswith(("lib/", "jre/", "clang/", "bin/licenses/", "bin/aosp/")):
                    data = release.read(entry)
                    if name == "lib/android-framework.jar":
                        data = framework(data, Path(tmp))
                    if push and name in ("lib/android-framework.jar", "lib/macapk-loader.jar"):
                        data = replace_classes(data, classes, name == "lib/android-framework.jar")
                    write(entry.filename, data)
        if probe:
            from desktop_helper import helper
            localized = helper(Path(tmp))
        for name in NATIVE:
            source = localized if probe and name == "Win.apk.exe" else BASE / "native" / Path(name).name
            write("Win.apk/" + name, source.read_bytes())
        write("RuStore.apk", store.read_bytes())
        launch_env(root / "profile/Win.apk", True)
        trust = root / "rustore.jks"
        manifest[trust.name] = hashlib.sha256(trust.read_bytes()).hexdigest().upper()
        listing = "".join(f"{h}  {name}\n" for name, h in sorted(manifest.items())).encode()
        (root / "trial.sha256").write_bytes(listing)
        cs = (LAB / "WinApk110.cs").read_text("utf8")
        src = Path(tmp) / "trial.cs"
        src.write_text(cs.replace("@MANIFEST@", hashlib.sha256(listing).hexdigest().upper()), "utf-8-sig")
        csc = Path(os.environ["SystemRoot"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
        extras = ["/define:SR_PUSH", "/codepage:65001", LAB / "Push110.cs"] if push else []
        if probe:
            extras.extend(["/define:SR_PROBE", "/r:System.Management.dll"])
        subprocess.run([csc, "/nologo", "/platform:x64", "/target:winexe",
                        "/out:" + str(root / "SmartReserve.WinApk.exe"), *extras, src], check=True, timeout=60)
        root.rename(target)
        print(len(manifest), "verified inputs")


def archive_trial():
    """Never recurse over a used runtime. Include only the verified build list."""
    exe = TARGET / "SmartReserve.WinApk.exe"
    subprocess.run([exe, "--check"], check=True, timeout=60)
    listing = TARGET / "trial.sha256"
    names = [line[66:] for line in listing.read_text("utf8").splitlines()]
    names.extend([exe.name, listing.name])
    archive = BASE / "SmartReserve-110-private.zip"
    if archive.exists() or archive.resolve() != archive:
        raise FileExistsError(archive.name)
    with tempfile.TemporaryDirectory(dir=BASE) as tmp:
        out = Path(tmp) / archive.name
        with zipfile.ZipFile(out, "x", zipfile.ZIP_DEFLATED, compresslevel=1) as z:
            for name in names:
                file = TARGET / name
                file.resolve().relative_to(TARGET)
                if file.resolve() != file:
                    raise ValueError(name)
                z.write(file, name)
        with zipfile.ZipFile(out) as z:
            if z.namelist() != names or z.testzip() is not None:
                raise ValueError("ZIP CRC")
        out.rename(archive)
    print(archive.stat().st_size, hashlib.sha256(archive.read_bytes()).hexdigest())


if __name__ == "__main__":
    if sys.argv[1:] == ["--archive"]:
        archive_trial()
    elif sys.argv[1:] == ["--push"]:
        stage(push=True)
    elif sys.argv[1:] == ["--probe"]:
        stage(probe=True)
    elif len(sys.argv) == 1:
        stage()
    else:
        sys.exit(2)
