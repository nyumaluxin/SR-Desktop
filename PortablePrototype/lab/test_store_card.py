"""Run the offline RuStore card identity checks without launching the store."""
import os
from pathlib import Path
import zipfile
import subprocess
import tempfile

from build_winapk_110 import BASE, LAB, TOOLS, verified
from package_winapk_110 import RELEASE
from push110_java import compile_classes, replace_classes


def check_bridge(folder, jdk):
    # Exercise the same native gate with a private mapping and hidden Windows controls.
    source = folder / "bridge.cpp"
    source.write_text(r"""
#include <windows.h>
#include <jni.h>
#include <string>
#include <cassert>
#include "StoreBridge.inc"
int main() {
    wchar_t key[96];
    swprintf(key, 96, L"Local\\SR.Store.%032lx", GetCurrentProcessId());
    HANDLE file = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, 148, key);
    assert(file && GetLastError() != ERROR_ALREADY_EXISTS);
    auto op = static_cast<LONG*>(MapViewOfFile(file, FILE_MAP_WRITE, 0, 0, 148));
    HWND parent = CreateWindowW(L"STATIC", L"", 0, 0,0,360,800, nullptr,nullptr,nullptr,nullptr);
    HWND child = CreateWindowW(L"STATIC", L"", WS_CHILD, 0,0,360,800, parent,nullptr,nullptr,nullptr);
    assert(op && parent && child);
    op[0] = GetCurrentProcessId();
    op[31] = 1;
    *reinterpret_cast<jlong*>(op+34) = reinterpret_cast<jlong>(child);
    SetEnvironmentVariableW(L"SR_STORE_OPERATION", key);
    SetEnvironmentVariableW(L"SR_STORE_UIA", L"1");
    SetEnvironmentVariableW(L"SR_DESKTOP_INSTALL", L"1");
    SetEnvironmentVariableW(L"SR_STORE_UPDATE_CODE", nullptr);
    auto step = [](int a,int b,int node) { return storeStep(nullptr,nullptr,a,b,node); };
    assert(step(0,0,0));
    op[3] = 2000077;
    op[6] = '2';
    SetEnvironmentVariableW(L"SR_STORE_UPDATE_CODE", L"2000077");
    assert(!step(0,0,0));
    SetEnvironmentVariableW(L"SR_DESKTOP_INSTALL", nullptr);
    for (int height : {689,800}) {
        MoveWindow(child,0,0,360,height,FALSE);
        op[30]=0; op[31]=1;
        assert(step(0,6,17));
        op[31]=6;
        SetEnvironmentVariableW(L"SR_STORE_UPDATE_CODE", L"2000078");
        assert(!step(6,7,17));
        SetEnvironmentVariableW(L"SR_STORE_UPDATE_CODE", L"2000077");
        assert(!step(6,7,18) && step(6,7,17) && !step(6,7,17));
        assert(step(7,8,0) && step(8,9,0) && op[36]==0);
        assert(step(9,9,1035) && step(9,9,1010) && step(9,9,1101) && op[36]==1035);
        assert(step(9,9,1100) && op[36]==1100 && op[31]==1);
        op[31]=-1;
        assert(!step(9,9,1050));
    }
    SetEnvironmentVariableW(L"SR_STORE_UIA", nullptr);
    op[31]=1;
    assert(!step(9,9,1050));
    DestroyWindow(parent);
    UnmapViewOfFile(op);
    CloseHandle(file);
}
""", encoding="utf8")
    exe = folder / "bridge.exe"
    compiler = TOOLS / "llvm/llvm-mingw-20261215-ucrt-x86_64/bin/clang++.exe"
    subprocess.run([compiler, "-std=c++17", "-static", "-I", LAB, "-I", jdk / "include",
                    "-I", jdk / "include/win32", source, "-o", exe], check=True, timeout=60)
    subprocess.run([exe], check=True, timeout=10)
    print("StoreBridge passed")


def main():
    java = TOOLS / "jdk/jdk-21.0.13.1+2/bin"
    with tempfile.TemporaryDirectory(prefix="SR card ") as tmp:
        folder = Path(tmp)
        check_bridge(folder, java.parent)
        with zipfile.ZipFile(verified(BASE / "Win.apk-windows-x64.zip", RELEASE)) as upstream:
            classes = compile_classes(folder, upstream, desktop=True, probe=True)
        for name in ("macapk-loader", "android-framework", "aosp-app"):
            jar = folder / (name + ".jar")
            jar.write_bytes(replace_classes(jar.read_bytes(), classes, name == "android-framework",
                                            aosp=name == "aosp-app"))
        classpath = os.pathsep.join([tmp, str(folder / "*")])
        subprocess.run([
            java / "javac.exe", "-encoding", "UTF-8", "-proc:none", "-d", Path(tmp),
            "-cp", classpath, LAB / "StoreShareTest.java", LAB / "StoreCardProofTest.java",
        ], check=True, timeout=60)
        for test in ("StoreCardProofTest", "StoreShareTest"):
            subprocess.run([
                java / "java.exe", "-Djava.awt.headless=true", "-cp", classpath, "com.macapk.loader." + test,
            ], check=True, timeout=30)


if __name__ == "__main__":
    main()
