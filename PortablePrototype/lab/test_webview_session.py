"""Exercise the actual WebView2 cookie bridge on a disposable, offline profile."""
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time

from build_winapk_110 import BASE, TOOLS, LAB, verified


def run(tmp, original):
    host = BASE / "source/windows/host"
    if original:
        engine, view = host/"webview2_host.cpp", host/"native_webview.cpp"
    else:
        from desktop_helper import session_sources
        engine, view = session_sources(tmp, host)
    native = view.read_text("utf8")
    bridge = native[native.index("// ---- cookies "):native.index("// ---- JNI ", native.index("// ---- cookies "))]
    read = native[native.index("    struct R {", native.index("jstring JNICALL Wv_nativeCookieGet")):]
    (tmp/"bridge.inc").write_text(bridge + "\nstd::wstring read_cookie(std::wstring url) {\n"
        + read[:read.index("    if (!r.have")] + "    return r.v;\n}\n", "utf8")
    loader = verified(BASE/"SmartReserve-110-Push3/Win.apk/bin/WebView2Loader.dll",
                      "d3fce90bdeecb08596e377dea6a316354dd8949e32ff09b89d51be00c14e21b6")
    (tmp/loader.name).write_bytes(loader.read_bytes())
    jni = TOOLS/"jdk/jdk-21.0.13.1+2/include"
    exe = tmp/"probe.exe"
    subprocess.run([TOOLS/"llvm/llvm-mingw-20261215-ucrt-x86_64/bin/clang++.exe",
                    "-DNOMINMAX", "-DWIN32_LEAN_AND_MEAN", "-D_WIN32_WINNT=0x0A00", "-std=gnu++17",
                    "-static", "-I", tmp, "-I", host, "-I", jni, "-I", jni/"win32",
                    "-I", BASE/"source/thirdparty/webview2-sdk/include", engine, LAB/"WebSessionTest.cpp",
                    "-lole32", "-luuid", "-lshell32", "-o", exe], cwd=tmp, check=True, timeout=90)
    env = {k:v for k,v in os.environ.items() if not k.upper().startswith("WEBVIEW2_")}
    env["WEBVIEW2_USER_DATA_FOLDER"] = str(tmp/"profile")
    env["SR_DESKTOP_MODEL"] = "Windows"
    subprocess.run([exe], cwd=tmp, env=env, timeout=30, check=True)


if __name__ == "__main__":
    folder = tempfile.TemporaryDirectory(prefix="SR Web ")
    try:
        run(Path(folder.name), sys.argv[1:] == ["--original"])
    finally:
        # The browser process releases the disposable profile after its host exits.
        for attempt in range(50):
            try:
                folder.cleanup()
                break
            except OSError as error:
                if error.winerror not in (5, 32, 145) or attempt == 49:
                    raise
                time.sleep(.1)
