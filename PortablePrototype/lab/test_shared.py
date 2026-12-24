"""P3 lab. No network by default. --live uses a trusted local SR Desktop build."""
import argparse
import hashlib
import os
import re
from pathlib import Path
import subprocess
import tempfile
import uuid

LAB = Path(__file__).resolve().parent
PACKAGE = "ru.yandex.smartreserve"
ANDROID = Path("android/data/data") / PACKAGE


def require(condition, message):
    if not condition:
        raise ValueError(message)


def files(root):
    require(root.resolve(strict=True) == root, "Unexpected root link")
    for directory, dirs, names in os.walk(root, onerror=raise_error):
        for name in dirs + names:
            path = Path(directory) / name
            # Win.apk aliases apps/<package>/files etc. to its own Android tree.
            if path.is_symlink() or path.is_junction():
                require(name in dirs and path.is_symlink() and not path.readlink().is_absolute()
                        and path.resolve(strict=True).is_relative_to(root),
                        "Link outside profile")
                dirs.remove(name)
            elif name in names:
                yield path


def raise_error(error):
    raise error


def isolated_env():
    env = {k: v for k, v in os.environ.items()
           if not k.upper().startswith(("MACAPK_", "WINAPK_", "SR_"))
           and k.upper() not in {"JAVA_HOME", "JAVA_TOOL_OPTIONS", "_JAVA_OPTIONS",
                                 "CLASSPATH", "JDK_JAVA_OPTIONS"}}
    env.update(SR_WINAPK_TRIAL="1", MACAPK_USER_FOLDERS="0", MACAPK_BROKER="0",
               WINAPK_PLAY_INSTALLER="0")
    return env


def snapshot(root):
    result = {}
    for path in files(root):
        with path.open("rb") as stream:
            result[path.relative_to(root)] = hashlib.file_digest(stream, "sha256").digest()
    return result


def check_layout(data, apk):
    area = data / "android/data/app"
    markers = list(area.glob("." + PACKAGE + ".installed"))
    bases = list(area.glob("~~*/ru.yandex.smartreserve-*/base.apk"))
    require(len(markers) == len(bases) == 1, "Expected one runtime installation")
    base = bases[0]
    marker = markers[0]
    require(marker.name == "." + PACKAGE + ".installed" and marker.stat().st_size <= 4096
            and base.resolve(strict=True) == base and marker.resolve(strict=True) == marker
            and marker.read_text("utf8") == str(base) and base.samefile(apk),
            "Runtime selected another package or copied the APK")


def check_reader(data):
    require(not any((data / name).exists() for name in
                    ("installed_apps.json", "installer-of-record.properties", "library",
                     "apps/" + PACKAGE + "/classes.jar", "apps/" + PACKAGE + "/.macapk-dex-stamp")),
            "Unexpected per-profile store or DEX cache")
    require(not list((data / "android/data/app").glob("*.installed"))
            and not any(p.name == "base.apk" or p.suffix == ".so" for p in files(data)),
            "Per-profile code")


def reject_stale_code(root):
    """Exercise the actual runtime before any store launch. Inputs are text only."""
    runtime = root / "engine-p3/Win.apk/bin/winapk-runtime.exe"
    with tempfile.TemporaryDirectory(dir=root, prefix="guard-") as tmp:
        home = Path(tmp)
        data = home / "Win.apk"
        data.mkdir()
        store = home / "fixture"
        apk = store / "library" / (PACKAGE + ".apk")
        apk.parent.mkdir(parents=True)
        apk.write_bytes(b"sample")
        base = (store / "android/data/app/~~m4c4pk0Zx9AbC1dEfGhIjw==" /
                (PACKAGE + "-Qm4c4pk0Zx9AbC1dEfGh8Q==") / "base.apk")
        (base.parent / "lib/x86_64").mkdir(parents=True)
        base.hardlink_to(apk)
        env = isolated_env()
        env.update(LOCALAPPDATA=str(home), WEBVIEW2_USER_DATA_FOLDER=str(home / "web"))

        def refused(code):
            before = snapshot(store)
            result = subprocess.run([runtime, "--data", data, "--apk", apk, "--sr-shared-code"],
                                    cwd=root / "engine-p3", env=env, timeout=20,
                                    creationflags=subprocess.CREATE_NO_WINDOW, capture_output=True)
            require(result.returncode == code, f"Expected P3 refusal {code}, got {result.returncode}")
            require(snapshot(store) == before, "Runtime wrote to shared code")
            check_reader(data)

        refused(23)  # No JAR
        code = store / "apps" / PACKAGE
        code.mkdir(parents=True)
        (code / "classes.jar").write_bytes(b"sample")
        (code / ".macapk-dex-stamp").write_bytes(b"converter=old\napk=wrong\n")
        refused(23)
        for delta in (0, -2_000_000_000):
            replacement = store / "replacement"
            replacement.write_bytes(apk.read_bytes())
            t = base.stat().st_mtime_ns + delta
            os.utime(replacement, ns=(t, t))
            replacement.replace(apk)
            require(apk.stat().st_mtime_ns == t, "Timestamp mismatch")
            refused(22)
    print("OK: runtime refused missing/stale DEX and stale base with equal/older timestamps", flush=True)


def check_private(a, b):
    def identity(path):
        st = path.stat()
        return st.st_dev, st.st_ino

    for folder in (ANDROID, Path("gms"), Path("cache")):
        left = {identity(p) for p in files(a / folder)}
        right = {identity(p) for p in files(b / folder)}
        require(left and right and left.isdisjoint(right), "Missing or shared private files")
    for folder in (ANDROID / "shared_prefs", ANDROID / ".androidkeystore", Path("gms")):
        one, two = snapshot(a / folder), snapshot(b / folder)
        require(one and two and set(one.values()) != set(two.values()), "Missing or identical state")
    for data, own, other in ((a, b"Lab-A", b"Lab-B"), (b, b"Lab-B", b"Lab-A")):
        seen = False
        for path in files(data / ANDROID):
            if path.stat().st_size <= 4_000_000:
                content = path.read_bytes()
                require(other not in content, "Foreign device model")
                seen |= own in content
        require(seen, "No evidence of device model in app data")


def compile_probe(root, exe):
    csc = Path(os.environ["SystemRoot"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    probe = root / "probe.exe"
    subprocess.run([csc, "/nologo", "/platform:x64", "/codepage:65001", "/out:" + str(probe),
                    "/r:System.Security.dll", LAB / "SharedProbe.cs", LAB / "SharedCode.cs", LAB / "SharedPermissions.cs",
                    LAB / "SharedReceivers.cs", LAB / "TestPackage.cs", LAB / "StoreJob.cs"],
                   cwd=root, check=True, timeout=90)
    subprocess.run([probe, exe, "deletion"], cwd=root, check=True, timeout=30)
    subprocess.run([probe, exe, "components"], cwd=root, check=True, timeout=300)
    reject_stale_code(root)
    return probe


def live(exe, update, repair, permissions, receivers=False):
    root = Path(tempfile.mkdtemp(prefix="srp3-"))
    require(root.resolve() == root, "Unexpected lab path")
    print("Lab", root.name, flush=True)
    ids = {name: uuid.uuid4().hex for name in ("store", "A", "B", "permission-A", "permission-B")}
    for name, code in ids.items():
        (root / (name + ".id")).write_text(code, "ascii")
    probe = compile_probe(root, exe)
    # The desktop controls cancellation at its write gate. Never kill an active installer.
    subprocess.run([probe, exe, "install"], cwd=root, check=True)
    store = root / ("p-" + ids["store"])
    cycle(root, exe, store)
    check_access(root, store)
    if permissions:
        permission_test(root, exe, store)
    if receivers:
        receiver_test(root, exe, store, probe)
    if repair:
        recovery_test(root, exe, store)
    if update:
        update_once(root, exe, store)


def check_access(root, store, signed=False):
    from build_winapk_110 import TOOLS
    engine = root / "engine-p3/Win.apk"
    runtime = engine / "bin/winapk-runtime.exe"
    profiles = root / ("permissions" if signed else "readers")
    second, = profiles.glob("p-*")
    baseline = snapshot(store), snapshot(profiles)
    env = isolated_env()
    env.update(MACAPK_PM_REGISTRY_FILE=str(store / "Win.apk/installed_apps.json"),
               MACAPK_INSTALLER_RECORD_FILE=str(store / "Win.apk/installer-of-record.properties"))
    with tempfile.TemporaryDirectory(dir=root, prefix="access-") as tmp:
        subprocess.run([TOOLS / "jdk/jdk-21.0.13.1+2/bin/javac.exe", "-proc:none",
                        "-encoding", "UTF-8", "-cp", engine / "lib/*", "-d", tmp,
                        LAB / "SharedAccessTest.java"], cwd=tmp, env=env, check=True, timeout=40)
        # Positive control for identity lookup only. No app, grants, private keys
        # or replacement registry. Use the exact file from this verified lab.
        control = Path(tmp) / "control"
        local = control / "Win.apk/installed_apps.json"
        local.parent.mkdir(parents=True)
        registry = store / "Win.apk/installed_apps.json"
        require(registry.resolve(strict=True) == registry, "Unexpected registry path")
        local.hardlink_to(registry)
        require(local.samefile(registry), "Expected a hard link")
        if signed:
            keys = [h / "Win.apk/appops/signing-key.pub" for h in (profiles, second)]
            require(not keys[0].samefile(keys[1]) and keys[0].read_bytes() != keys[1].read_bytes(),
                    "Notification keys are shared")
        for home in ((profiles, second) if signed else (store, profiles, second, control)):
            data = home / "Win.apk"
            state = "owner" if home in (store, control) else "reader"
            expected = b"OWNER_OK" if state == "owner" else b"NO_LOCAL_IDENTITY"
            env.update(LOCALAPPDATA=str(home), WEBVIEW2_USER_DATA_FOLDER=str(Path(tmp) / "web"))
            if signed:
                state = "denied" if home == profiles else "granted"
                expected = ("SIGNED_" + state).encode()
                link = data / "installed_apps.json"
                require(data.resolve(strict=True) == data, "Unexpected profile path")
                link.hardlink_to(registry)
            try:
                result = subprocess.run([runtime, "--data", data, "--java-test", ".",
                                         "com.macapk.loader.SharedAccessTest", data, state],
                                        cwd=tmp, capture_output=True, timeout=40, env=env)
            finally:
                if signed:
                    require(link.resolve(strict=True) == link and link.samefile(registry), "Changed registry link")
                    link.unlink()
            require(result.returncode == 0 and expected in result.stdout, "Unexpected permission result")
            if signed:
                events = re.findall(rb"(?m)^\[W\] SR110: (DISPATCH|BLOCKED|FCM_[A-Z_]+)\r?$", result.stderr)
                new, cancel = ((b"FCM_NEW", b"FCM_CANCEL") if state == "granted" else (b"BLOCKED", b"BLOCKED"))
                require(events == [b"DISPATCH", new, b"DISPATCH", cancel], "Unexpected synthetic delivery")
            print("REGISTRY_LINK_OK" if home == control else expected.decode())
    require((snapshot(store), snapshot(profiles)) == baseline, "Permission probe changed data")


def permission_test(root, exe, store):
    profiles = root / "permissions"
    require(not profiles.exists(), "Permission test requires two new profiles")
    before = snapshot(store), snapshot(root / "readers")
    homes = {}
    for index, slot in enumerate("ABAB"):
        other = homes.get("B" if slot == "A" else "A")
        previous = profile_snapshot(other) if other else None
        if index == 2:
            check_access(root, store, signed=True)
            # Simulate an interrupted cleanup using one genuine metadata link.
            directory = homes["A"] / "library"
            directory.mkdir()
            name = PACKAGE + ".label"
            (directory / name).hardlink_to(store / "Win.apk/library" / name)
        result = subprocess.run([root / "probe.exe", exe, "permission-" + slot],
                                cwd=root, capture_output=True, timeout=300)
        require(result.returncode == 0, "Permission launch failed")
        replies = [line for line in result.stdout.splitlines() if line.startswith(b"notification ")]
        expected = [b"notification deny" if slot == "A" else b"notification allow"] if index < 2 else []
        require(replies == expected, "Unexpected notification request")
        if slot == "A":
            home = profiles
        else:
            home, = profiles.glob("p-*")
        homes[slot] = home / "Win.apk"
        check_reader(homes[slot])
        if other:
            require(profile_snapshot(other) == previous, "Inactive profile changed")
        print("Permission", slot, "first" if index < 2 else "restart", "OK", flush=True)
    check_access(root, store, signed=True)
    require((snapshot(store), snapshot(root / "readers")) == before, "Store or control profiles changed")


def receiver_test(root, exe, store, probe):
    from build_winapk_110 import TOOLS
    fixture = root / "fixture"
    fixture.mkdir()
    subprocess.run([TOOLS / "jdk/jdk-21.0.13.1+2/bin/javac.exe", "-proc:none",
                    "-encoding", "UTF-8", "-cp", root / "engine-p3/Win.apk/lib/*",
                    "-d", fixture, LAB / "SharedAccessTest.java"],
                   cwd=fixture, env=isolated_env(), check=True, timeout=40)
    profiles = root / "permissions"
    second, = profiles.glob("p-*")
    settings = profiles / "settings.v2"
    before = snapshot(store), snapshot(second), settings.read_bytes()
    result = subprocess.run([probe, exe, "receivers"], cwd=root, stdout=subprocess.PIPE, timeout=780)
    for line in result.stdout.splitlines():
        if line in (b"OFF no receiver", b"A BLOCKED", b"B READY", b"B online across A start and stop",
                    b"A survived B stop", b"A blocked twice, B counted three after receiver and app stop"):
            print(line.decode(), flush=True)
    result.check_returncode()
    for home in (profiles, second):
        check_reader(home / "Win.apk")
    require((snapshot(store), snapshot(second), settings.read_bytes()) == before,
            "Store, background data or monitoring settings changed")
    check_access(root, store, signed=True)


def recovery_test(root, exe, store):
    """Fault injection only in this run's fresh lab. Never accept a profile path on the CLI."""
    jar = store / "Win.apk/apps" / PACKAGE / "classes.jar"
    record = root / "code.v1"
    require(root.resolve() == root and store.parent == root and root.parent == Path(tempfile.gettempdir())
            and root.name.startswith("srp3-") and jar.resolve(strict=True) == jar
            and record.resolve(strict=True) == record and jar.stat().st_nlink == 1, "Unsafe lab")
    original = snapshot(store)
    readers = snapshot(root / "readers")
    expected = original[jar.relative_to(store)]
    command = [root / "probe.exe", exe, "verify"]
    existing = set(root.glob("repair-*"))

    def verify(reject=None):
        result = subprocess.run(command, cwd=root, capture_output=True, timeout=300)
        if reject:
            require(result.returncode == 1 and reject in result.stderr, "Expected verification refusal")
        else:
            require(result.returncode == 0 and b"Recovered shared DEX" in result.stdout,
                    "Missing successful recovery")
            require(snapshot(store) == original, "Store not restored byte-for-byte")
        require(snapshot(root / "readers") == readers, "Recovery changed a reader")
        require(set(root.glob("repair-*")) == existing, "Left converter files behind")

    with tempfile.TemporaryDirectory(dir=root, prefix="incident-") as tmp:
        saved = Path(tmp) / "original"
        proof = Path(tmp) / "proof"
        record.rename(proof)
        try:
            with record.open("xb") as out:
                out.write(b"invalid test record")
            verify(b"CryptographicException")
            require(snapshot(store) == original, "Changed store with invalid evidence")
        finally:
            require(record.resolve() == record and proof.resolve(strict=True) == proof, "Unsafe proof path")
            proof.replace(record)
        stat = jar.stat()
        jar.rename(saved)
        try:
            # Same size and timestamp, so Win.apk's regular DEX stamp cannot catch this.
            broken = bytearray(saved.read_bytes())
            broken[len(broken) // 2] ^= 1
            with jar.open("xb") as out:
                out.write(broken)
            os.utime(jar, ns=(stat.st_atime_ns, stat.st_mtime_ns))
            require(hashlib.sha256(broken).digest() != expected, "Fault injection failed")
            with jar.open("rb"):
                verify(b"IOException")
            require(jar.read_bytes() == broken, "Changed locked output")
            verify()
            # A missing file is recovered independently of the damaged-file case.
            jar.rename(Path(tmp) / "recovered")
            verify()
        finally:
            require(jar.resolve() == jar and saved.resolve(strict=True) == saved,
                    "Unexpected recovery path")
            if not jar.exists() or jar.read_bytes() != saved.read_bytes():
                saved.replace(jar)
    print("OK: invalid proof and lock refused, changed and missing JAR recovered, profiles intact", flush=True)
    cycle(root, exe, store)


def update_once(root, exe, store):
    before = {path: snapshot(path) for path in (root / "readers", root / "permissions") if path.exists()}
    previous = snapshot(store)
    # No external timeout on a write. The Desktop form owns cancellation.
    result = subprocess.run([root / "probe.exe", exe, "update"], cwd=root)
    require(all(snapshot(path) == state for path, state in before.items()), "Update touched a profile")
    if result.returncode == 0:
        require(snapshot(store) == previous, "Store changed without a newer version")
    elif result.returncode == 10:
        require(snapshot(store) != previous, "Missing update")
        cycle(root, exe, store)
        if root / "permissions" in before:
            check_access(root, store, signed=True)
    else:
        result.check_returncode()


def profile_snapshot(data):
    web = data.parent / "WebViewSmartReserve"
    return snapshot(data), snapshot(web) if web.exists() else None


def cycle(root, exe, store):
    probe = root / "probe.exe"
    apk, = (store / "Win.apk/library").glob("*.apk")
    original = snapshot(store)
    profiles = root / "readers"
    a = profiles / "Win.apk"
    b = next((p / "Win.apk" for p in profiles.glob("p-*")), None)
    for slot in "ABA":
        other = a if slot == "B" else b
        before = profile_snapshot(other) if other else None
        check_layout(store / "Win.apk", apk)
        require(snapshot(store) == original, "Store changed before launch")
        subprocess.run([probe, exe, slot], cwd=root, check=True, timeout=300)
        require(snapshot(store) == original, "Store changed during launch")
        if other:
            require(profile_snapshot(other) == before, "Inactive profile changed")
        if slot == "B":
            second, = profiles.glob("p-*")
            b = second / "Win.apk"
        check_reader(a if slot == "A" else b)
        print(slot, "OK", flush=True)
    check_private(a, b)
    print("OK: A-B-A, shared APK and JAR, private models, keys, settings, cache and GMS")


def offline(exe=None):
    # Ordinary text fixtures only. No APK content or installer registry.
    with tempfile.TemporaryDirectory(prefix="SR тест ") as folder:
        root = Path(folder)
        if exe:
            compile_probe(root, exe)
        source = root / "sample"
        source.write_bytes(b"fixture")
        data = root / "A"
        area = data / "android/data/app"
        base = area / "~~fixture" / (PACKAGE + "-fixture") / "base.apk"
        base.parent.mkdir(parents=True)
        marker = area / ("." + PACKAGE + ".installed")
        marker.write_text(str(base), "utf8")
        base.hardlink_to(source)
        check_layout(data, source)
        # Another path to the same physical file must not be accepted as a runtime path.
        marker.write_text(str(source), "utf8")
        try:
            check_layout(data, source)
        except ValueError:
            pass
        else:
            raise AssertionError("Accepted external marker path")
        marker.write_text(str(base), "utf8")
        # Atomic replacement leaves an old hard link even for byte-identical inputs.
        replacement = root / "replacement"
        replacement.write_bytes(source.read_bytes())
        replacement.replace(source)
        try:
            check_layout(data, source)
        except ValueError:
            pass
        else:
            raise AssertionError("Accepted independent copy")
    print("OK: external marker rejected, hard link vs independent file")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    modes = parser.add_mutually_exclusive_group()
    modes.add_argument("--check", type=Path, metavar="SmartReserve.exe",
                       help="Check deletion and runtime guards offline with a trusted P3 build")
    modes.add_argument("--live", type=Path, metavar="SmartReserve.exe",
                        help="Accept RuStore terms and install in a fresh lab")
    parser.add_argument("--update", action="store_true",
                        help="After --live, check once and approve one common RuStore update if available")
    parser.add_argument("--repair", action="store_true",
                        help="Test changed, locked and missing classes.jar in this fresh lab only")
    parser.add_argument("--permissions", action="store_true",
                        help="Deny Android notifications in a new test A and allow them in a new test B")
    parser.add_argument("--receivers", action="store_true",
                        help="With --permissions, run background receivers and synthetic isolation checks")
    args = parser.parse_args()
    if args.receivers and not args.permissions:
        parser.error("--receivers requires --permissions")
    if (args.update or args.repair or args.permissions) and not args.live:
        parser.error("--update, --permissions and --repair require --live")
    offline(args.check.resolve(strict=True) if args.check else None)
    if args.live:
        live(args.live.resolve(strict=True), args.update, args.repair, args.permissions, args.receivers)
