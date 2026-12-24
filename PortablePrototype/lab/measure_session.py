"""Run a synthetic Desktop session. No account input, no report export."""
import argparse
import csv
import statistics
import subprocess
import tempfile
from pathlib import Path
from measure_components import csc, lab, base


def check_session(events, samples, switches, exits, tail):
    phases = [phase for _, phase in events]
    if not phases or phases[-1] != "exit":
        raise ValueError("Incomplete session: missing final exit")
    if phases.count("exit") != exits:
        raise ValueError(f"Expected {exits} exits, found {phases.count('exit')}")
    if phases.count("switch") != switches or any(
        phases[i+1:i+3] != ["window", "responsive"]
        for i, phase in enumerate(phases) if phase == "switch"
    ):
        raise ValueError(f"Expected {switches} completed switches")
    if tail:
        start = events[-1][0]
        for seconds in (0, 30, 120, 300):
            target = start + seconds * 1000
            if not any(p == "exit" and target <= ms < target + 1000 for p, _, ms in samples):
                raise ValueError(f"Missing sample at exit + {seconds} s")
        if samples[-1][1]:
            raise ValueError("Processes still running at exit + 300 s: " +
                             ", ".join(sorted(samples[-1][1])))


def summarize(path, check_cds=False, check_staged=False, *, expected=None):
    with path.open(encoding="ascii") as source:
        rows = list(csv.DictReader(source))
    events = [(int(r["ms"]), r["phase"]) for r in rows if r["role"] == "event"]
    for name in ("warm", "switch", "cold", "prepare", "download", "install", "first", "window", "closing"):
        times = [(end-start)/1000 for (start, phase), (end, _) in zip(events, events[1:]) if phase == name]
        if times:
            print(name, "seconds", times, "median/max/range",
                  statistics.median(times), max(times), round(max(times)-min(times), 3))
    samples = []
    for row in rows:
        if row["role"] == "tick":
            samples.append((row["phase"], {}, int(row["ms"])))
        elif row["role"] != "event":
            values = samples[-1][1]
            key = row["role"]
            values[key] = values.get(key, 0) + int(row["private"])
    if expected is not None:
        check_session(events, samples, *expected)
    if check_staged:
        archive = [ms for phase, data, ms in samples if phase == "install" and "cds" in data]
        dex = [ms for phase, data, ms in samples if phase == "install" and "dex" in data]
        if not archive or not dex:
            raise RuntimeError("Insufficient samples for archive/DEX comparison")
        if max(archive) >= min(dex):
            raise RuntimeError("Framework archive was not prepared before DEX")
        print("OK: archive before DEX, last/first sample ms", max(archive), min(dex))
    if check_cds and any(r["role"] in ("cds", "cds-helper") and r["phase"] not in ("install", "cancel-prepare")
                         for r in rows):
        raise RuntimeError("Unexpected framework archive creation outside installation")
    for (start, phase), (end, action) in zip(events, events[1:]):
        if phase == "responsive" and action in ("minimizing", "minimized") and end-start >= 60000:
            idle = [sum(data.values()) for p, data, ms in samples
                    if p == phase and start <= ms < start+60000]
            if idle:
                print("first minute peak/last MiB", round(max(idle)/2**20, 1),
                      round(idle[-1]/2**20, 1), "samples", len(idle))
    for phase in dict.fromkeys(p for p, _, _ in samples):
        subset = [data for p, data, _ in samples if p == phase]
        at_peak = max(subset, key=lambda data: sum(data.values()))
        peak = sum(at_peak.values())
        print(phase, "peak MiB", round(peak / 2**20, 1), "last MiB",
              {k: round(v / 2**20, 1) for k, v in subset[-1].items()})
        if phase in ("install", "decline-install", "retry-update"):
            print(phase, "simultaneous private MiB at peak",
                  {k: round(v / 2**20, 1) for k, v in at_peak.items()})
        if phase == "install":
            roles = sorted({key for data in subset for key in data})
            print("installation peaks by role MiB",
                  {key: round(max(data.get(key, 0) for data in subset) / 2**20, 1)
                   for key in roles})
    if events and events[-1][1] == "exit":
        start = events[-1][0]
        for seconds in (0, 30, 120, 300):
            target = start + seconds * 1000
            for phase, data, ms in samples:
                if phase == "exit" and target <= ms < target + 1000:
                    print("exit +", seconds, "s, private MiB",
                          {k: round(v / 2**20, 1) for k, v in data.items()})
                    break


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--switches", type=int, choices=(0, 2, 10), default=2)
    parser.add_argument("--monitor", action="store_true")
    parser.add_argument("--recovery", action="store_true", help="test a late close on a fresh lab")
    parser.add_argument("--blocked-reopen", action="store_true", help="simulate a busy profile during restart")
    parser.add_argument("--manual216", action="store_true", help="seed 2.16.2 and use the visible RuStore window")
    parser.add_argument("--update216", action="store_true", help="seed local 2.16.2 and exercise RuStore update")
    parser.add_argument("--short", action="store_true")
    parser.add_argument("--no-tail", action="store_true", help="skip five-minute exit observation only")
    parser.add_argument("--check-cds", action="store_true", help="require reuse of the installer framework archive")
    parser.add_argument("--check-staged", action="store_true", help="require archive samples strictly before DEX")
    parser.add_argument("--cancel-prepare", action="store_true", help="interrupt first archive creation and retry")
    parser.add_argument("--reuse", help="existing synthetic SessionProbe lab suffix")
    parser.add_argument("--passport", action="store_true", help="open and cancel Yandex ID twice on synthetic profile A")
    parser.add_argument("--offline", action="store_true", help="transport JVM only, after setup")
    args = parser.parse_args()
    exe = args.exe.resolve(strict=True)
    if args.offline and not args.reuse:
        parser.error("--offline requires an installed synthetic lab")
    import os
    env = os.environ.copy()
    if args.passport and (not args.reuse or args.switches or args.update216 or args.manual216):
        parser.error("--passport requires --reuse ID --switches 0")
    env["SR_PROBE_PASSPORT"] = "1" if args.passport else "0"
    if args.check_staged or args.cancel_prepare:
        if args.reuse or args.manual216 or args.update216 or args.recovery or args.blocked_reopen:
            parser.error("archive staging requires a fresh installation without update or recovery probes")
        args.check_cds = True
    env["SR_PROBE_CANCEL_PREPARE"] = "1" if args.cancel_prepare else "0"
    if args.blocked_reopen:
        if args.recovery:
            parser.error("choose one recovery scenario")
        args.recovery = True
    if args.recovery and args.reuse:
        parser.error("--recovery requires a new lab")
    env["SR_PROBE_RECOVERY"] = "blocked" if args.blocked_reopen else "1" if args.recovery else "0"
    if args.manual216:
        if args.update216:
            parser.error("choose one update mode")
        args.update216 = True
    env["SR_PROBE_UPDATE216"] = "manual" if args.manual216 else "1" if args.update216 else "0"
    if args.update216:
        if args.reuse or args.recovery or args.monitor or args.switches != 2 or args.check_cds:
            parser.error("--update216 requires a fresh two-profile lab without other probes")
        import secrets
        args.reuse = env["SR_API_TEST_ID"] = secrets.token_hex(4)
        def api_test(mode, *options):
            subprocess.run(["powershell.exe", "-NoProfile", "-File", lab/"test_api.ps1",
                            "-TestExe", exe, mode, *options], env=env, cwd=lab, check=True, timeout=420)
    env["SR_PROBE_CHECK_CDS"] = "1" if args.check_cds else "0"
    env["SR_API_TEST_OFFLINE"] = "1" if args.offline else "0"
    with tempfile.TemporaryDirectory(prefix="Сеанс SR ", dir=base) as folder:
        probe = Path(folder) / ("Win.apk.exe" if args.recovery else "SessionProbe.exe")
        subprocess.run([csc, "/nologo", "/platform:x64", "/codepage:65001", "/out:"+str(probe),
                        lab/"SessionProbe.cs", lab/"TestPackage.cs"], check=True, timeout=45)
        if args.manual216:
            manual = Path(folder) / "ManualProbe.exe"
            subprocess.run([csc, "/nologo", "/platform:x64", "/codepage:65001", "/out:"+str(manual),
                            lab/"ManualProbe.cs", lab/"TestPackage.cs"], check=True, timeout=45)
        with args.output.open("xb") as output:
            if args.update216:
                print("DesktopApi-"+args.reuse, flush=True)
                api_test("-Seed216")
                if args.manual216:
                    subprocess.run([manual, exe], env=env, cwd=folder, check=True, timeout=780)
            subprocess.run([probe, exe, str(args.switches), "0" if args.short else "60",
                            "0" if args.short or args.no_tail else "300", "01" if args.monitor else "00", "1",
                            *([args.reuse] if args.reuse else [])], stdout=output, env=env,
                           cwd=folder, check=True, timeout=2100)
            if args.update216:
                api_test("-CheckUpdate", *(["-ManualStore"] if args.manual216 else []))
    # A blocked restart ends with reopen-blocked instead of exit. An API update
    # visits both profiles before and after installation.
    expected = (4 if args.update216 and not args.manual216 else args.switches,
                1 if args.reuse else 2,
                not (args.short or args.no_tail))
    summarize(args.output, args.check_cds, args.check_staged, expected=expected)
