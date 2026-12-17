"""Control with isolated synthetic NotificationManager events, no RuStore or restaurant."""
import subprocess
import sys
import time

from build_winapk_110 import BASE
from push110_status import read

if sys.argv[1:] not in ([], ["--probe"]):
    raise SystemExit(2)
exe = BASE / ("SmartReserve-110-DualQueue" if sys.argv[1:] else "SmartReserve-110-Push3") / "SmartReserve.WinApk.exe"
subprocess.run([exe, "--check"], timeout=60, check=True)
process = subprocess.Popen([exe, "--push-control"])
print("Control", process.pid, flush=True)
if sys.argv[1:] and subprocess.run([exe, "--push-control"], timeout=10).returncode != 8:
    raise RuntimeError("Duplicate profile launch")
deadline = time.monotonic() + 75
last = None
while process.poll() is None and time.monotonic() < deadline:
    try:
        status = read(process.pid)
    except FileNotFoundError:
        time.sleep(.2)
        continue
    if last != status:
        print({k:v for k,v in status.items() if v}, flush=True)
        last = status
    time.sleep(.2)
code = process.wait(timeout=5)
print("exit",code)
if code or not last or not last["REQUEST"] or last["FAILED"] or last["READ_ERROR"]:
    raise SystemExit(1)
for k,v in dict(NOTIFY=3, NEW=1, CANCEL=1, QUIET=1, OTHER=0, PUSH=0, DIRECT=1, FCM_NEW=1, FCM_OTHER=1, SOUND_ERROR=0).items():
    if last[k] != v:
        raise RuntimeError(k)
