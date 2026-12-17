"""No network, no Android process. Run after scanning the staged binaries."""
import subprocess
import tempfile
import zipfile
from pathlib import Path

from build_winapk_110 import BASE, TOOLS, verified
from package_winapk_110 import STORE, NATIVE, TARGET

root = TARGET
exe = root / "SmartReserve.WinApk.exe"


def check(code, *args):
    result = subprocess.run([exe, *args], cwd=TOOLS, timeout=60)
    if result.returncode != code:
        raise RuntimeError((code, result.returncode))


check(0, "--check")
check(2, "--unexpected")
verified(root / "RuStore.apk", STORE)
javap = TOOLS / "jdk/jdk-21.0.13.1+2/bin/javap.exe"
framework = root / "Win.apk/lib/android-framework.jar"
fields = subprocess.check_output([javap, "-constants", "-classpath", framework,
                                  "android.system.OsConstants"], timeout=30)
for field in (b"_SC_PHYS_PAGES = 98;", b"_SC_AVPHYS_PAGES = 99;", b"_SC_PAGESIZE = 39;"):
    if field not in fields:
        raise RuntimeError(field)
with zipfile.ZipFile(framework) as jar:
    if jar.testzip() is not None:
        raise RuntimeError("framework CRC")
for name in NATIVE:
    if (root / "Win.apk" / name).read_bytes() != (BASE / "native" / Path(name).name).read_bytes():
        raise RuntimeError(name)
with tempfile.TemporaryDirectory(prefix="Проверка магазина ") as tmp:
    profile = Path(tmp)
    lib = profile / "library"
    lib.mkdir()
    marker = lib / "sample.package"
    marker.write_text("ru.yandex.smartreserve")
    (lib / "sample.apk").write_bytes(b"test")
    check(10, "--test-selection", tmp)
    record = profile / "installer-of-record.properties"
    for installer, code in [("other", 10), ("ru.vk.store", 11)]:
        record.write_text("ru.yandex.smartreserve=" + installer)
        check(code, "--test-selection", tmp)
    marker.write_text("other")
    check(3, "--test-selection", tmp)
    fake = profile / exe.name
    fake.write_bytes(exe.read_bytes())
    (profile / "trial.sha256").write_text("invalid")
    if subprocess.run([fake, "--check"], timeout=20).returncode != 3:
        raise RuntimeError("manifest")
print("OK: integrity, native files, store selection, invalid arguments and modified manifest")
