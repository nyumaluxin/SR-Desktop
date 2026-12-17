"""Build the private x64 native components from verified v1.1.0 sources."""
import hashlib
import os
from pathlib import Path
import subprocess
import tarfile
import zipfile

from desktop_env import BASE as TOOLS, runtime_path

LAB = Path(__file__).resolve().parent
BASE = TOOLS.parent / "winapk-110-review"
REV = "3931202d4fe8e2b2c0b9c7aac307c1d83941ad77"


def verified(file, digest, algorithm="sha256"):
    with file.open("rb") as stream:
        if hashlib.file_digest(stream, algorithm).hexdigest() != digest:
            raise ValueError(file.name)
    return file


def build():
    root = runtime_path(BASE)
    tools = runtime_path(TOOLS)
    llvm = tools / "llvm/llvm-mingw-20261215-ucrt-x86_64/bin"
    cmake = tools / "build-tools/cmake/data/bin/cmake.exe"
    env = os.environ.copy()
    env.update(CC="clang", CXX="clang++", PATH=os.pathsep.join(
        [str(llvm), str(cmake.parent), str(tools / "build-tools/bin"), env["PATH"]]))
    def run(*args, cwd=root):
        subprocess.run(args, cwd=cwd, env=env, check=True, timeout=900)

    source = BASE / "source"
    if not source.exists():
        archive = verified(BASE / "source.zip", "f12270c3000792b9d485666ed948f1e4df128b5d9abe95ba3daf86a40d19c658")
        source.mkdir()
        with zipfile.ZipFile(archive) as z:
            for name in z.namelist():
                prefix = "win.apk-" + REV + "/"
                if not name.startswith((prefix + "windows/", prefix + "runtime/")) or name.endswith("/"):
                    continue
                dest = source / name[len(prefix):]
                dest.resolve().relative_to(source)
                dest.parent.mkdir(exist_ok=True, parents=True)
                dest.write_bytes(z.read(name))
        run("git", "apply", "--ignore-space-change", LAB / "winapk-110.patch", cwd=source)
    native = BASE / "native"
    native.mkdir(exist_ok=True)
    with zipfile.ZipFile(verified(BASE / "nasm.zip", "3ee4782247bcb874378d02f7eab4e294a84d3d15f3f6ee2de2f47a46aa7226e6")) as z:
        (native / "nasm.exe").write_bytes(z.read("nasm-2.16.03/nasm.exe"))
    header = source / "thirdparty/webview2-sdk/include/WebView2.h"
    header.parent.mkdir(exist_ok=True, parents=True)
    with zipfile.ZipFile(verified(TOOLS / "webview.zip", "90778deb1b77e36292828b4b5833c9255c27533f40e0ddd55891ae718944edc4")) as z:
        header.write_bytes(z.read("build/native/include/WebView2.h"))
    deps = TOOLS / "native"
    if not (native / "sqlite-amalgamation-3540100").exists():
        with zipfile.ZipFile(verified(deps / "sqlite-amalgamation-3540100.zip", "92281c86e2957f9b9305890f9ac04204caa7b677cc868dc326d942689df28e30", "sha3_256")) as z:
            z.extractall(native)
    if not (native / "libwebp-1.5.0").exists():
        with tarfile.open(verified(deps / "libwebp-1.5.0.tar.gz", "7d6fab70cf844bf6769077bd5d7a74893f8ffd4dfb42861745750c63c2a5c92c")) as t:
            t.extractall(native, filter="data")
    stb = "stb_vorbis-a7d4c2175630e1ea5b6f8dd00ab96fed0b97b96d.c"
    (native / stb).write_bytes(verified(deps / stb, "4c7cb2ff1f7011e9d67950446b7eb9ca044f2e464d76bfbb0b84dd2e23e65636").read_bytes())
    run(cmake, "-S", "source/windows", "-B", "native", "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release",
        "-DCMAKE_ASM_NASM_COMPILER="+str(root/"native/nasm.exe"),
        "-DCMAKE_CXX_FLAGS=-D_WIN32_WINNT=0x0A00 -DWINVER=0x0A00", "-DCMAKE_RC_COMPILER=windres",
        "-DWINAPK_VERSION=1.1.0-sr", "-DWINAPK_ARM64_JIT=OFF",
        "-DWINAPK_JNI_INCLUDE="+str(tools/"jdk/jdk-21.0.13.1+2/include"),
        "-DZLIB_LIBRARY="+str(tools/"zlib-1.4/libz.a"), "-DZLIB_INCLUDE_DIR="+str(tools/"zlib-1.4"))
    # NASM 2.16 on Windows cannot open CMake's UTF-8 absolute paths.
    # Only its build edges need paths relative to the Ninja working directory.
    ninja = native / "build.ninja"
    lines = ninja.read_text("utf8").splitlines(True)
    asm = False
    for i, line in enumerate(lines):
        if line.startswith("build "):
            asm = ": ASM_NASM_COMPILER" in line
        if asm:
            for prefix in (BASE.as_posix(), BASE.as_posix().replace(":", "$:").replace(" ", "$ ")):
                line = line.replace(prefix + "/", "../")
            lines[i] = line
    ninja.write_text("".join(lines), encoding="utf8", newline="\n")
    run(cmake, "--build", "native", "-j", "6", "--target", "winapk-runtime", "winapk-launcher",
        "winapk-guest-stub", "macapk-translator", "winapk-aot", "winapk-launcher-state-test",
        "winapk-paths-test", "winapk-jni-test", "--", "-k", "5")


if __name__ == "__main__":
    build()
