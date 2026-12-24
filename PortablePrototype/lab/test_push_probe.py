"""Offline regression for the private receiver. Never open an installed profile."""
from pathlib import Path
import os
import re
import subprocess
import tempfile
import sys

from build_winapk_110 import BASE, TOOLS
from desktop_env import launch_env

root = BASE / "SmartReserve-110-DualQueue"
exe = root / "SmartReserve.WinApk.exe"
probe = "com.macapk.gms.PushProbe"

control = """
package com.macapk.gms;
import java.lang.reflect.*;
import java.util.*;
import java.nio.file.*;
import java.security.*;
import org.json.JSONObject;
public class ProbeControl {
    static void fixture(Path dir) throws Exception {
        String pkg = PushProbe.PACKAGE, at = "2026-01-01T00:00:00Z";
        Path ops = Files.createDirectory(dir.resolve("appops"));
        JSONObject row = new JSONObject().put("package", pkg).put("installedAt", at)
            .put("bundlePath", "fixture").put("dirName", "fixture");
        Files.writeString(dir.resolve("installed_apps.json"), "["+row+"]", StandardOpenOption.CREATE_NEW);
        KeyPairGenerator gen = KeyPairGenerator.getInstance("EC");
        gen.initialize(256);
        KeyPair keys = gen.generateKeyPair();
        Files.write(ops.resolve("signing-key.pub"), Base64.getEncoder().encode(keys.getPublic().getEncoded()),
                    StandardOpenOption.CREATE_NEW);
        SortedMap<String,String> perms = new TreeMap<>();
        perms.put("android.permission.POST_NOTIFICATIONS", "granted");
        Method payload = com.macapk.loader.SpecialAccessStore.class.getDeclaredMethod("canonicalPayload",
            String.class, String.class, SortedMap.class, SortedMap.class, String.class, String.class);
        payload.setAccessible(true);
        Signature signature = Signature.getInstance("SHA256withECDSA");
        signature.initSign(keys.getPrivate());
        signature.update((byte[])payload.invoke(null, pkg, at, new TreeMap<>(), perms, at, "fixture"));
        JSONObject entry = new JSONObject().put("package", pkg).put("installedAt", at)
            .put("updatedAt", at).put("by", "fixture").put("perms", new JSONObject(perms))
            .put("sig", Base64.getEncoder().encodeToString(signature.sign()));
        JSONObject store = new JSONObject().put("apps", new JSONObject().put(pkg+"@"+at, entry));
        Files.writeString(ops.resolve("app-ops.json"), store.toString(), StandardOpenOption.CREATE_NEW);
    }
    public static void main(String[] args) throws Exception {
        if (!GmsTokenService.NAME.equals("winapk.gms.tokens.sr110." + System.getenv("SR_PROBE_PROFILE")))
            throw new AssertionError("wrong service");
        if (args.length == 1) fixture(Path.of(args[0]));
        Field enabled = PushProbe.class.getDeclaredField("receiving");
        enabled.setAccessible(true);
        enabled.setBoolean(null, true);
        Constructor<McsClient> ctor = McsClient.class.getDeclaredConstructor();
        ctor.setAccessible(true);
        McsClient client = ctor.newInstance();
        Method handle = McsClient.class.getDeclaredMethod("handleData", byte[].class);
        handle.setAccessible(true);
        Method deliver = PushProbe.class.getDeclaredMethod("deliver", String.class, Map.class);
        deliver.setAccessible(true);
        List<String> kinds = new ArrayList<>();
        McsClient.setDispatcher((pkg, data) -> {
            kinds.add(PushProbe.event(data));
            try { deliver.invoke(null, pkg, data); }
            catch (Exception e) { throw new IllegalStateException(e); }
        });
        for (String pkg : List.of("other.app", PushProbe.PACKAGE)) {
            for (String text : List.of("Пришла новая онлайн бронь", "Онлайн-бронь отменена", "Иное")) {
                byte[] body = Protobuf.writer().string(5, pkg)
                    .message(7, Protobuf.writer().string(1, "title").string(2, text)).toByteArray();
                handle.invoke(client, body);
            }
        }
        if (!kinds.equals(List.of("FCM_NEW","FCM_CANCEL","FCM_OTHER"))) throw new AssertionError();
        if (args.length == 1 && "1".equals(System.getenv("SR_TEST_REPLAY"))) {
            kinds.clear();
            Method frame = McsClient.class.getDeclaredMethod("handle", int.class, byte[].class);
            frame.setAccessible(true);
            Field acks = McsClient.class.getDeclaredField("unacked");
            acks.setAccessible(true);
            for (String id : List.of("first", "first", "second", "", "")) {
                var message = Protobuf.writer().string(5, PushProbe.PACKAGE)
                    .message(7, Protobuf.writer().string(1,"title").string(2,"Пришла новая онлайн бронь"));
                if (!id.isEmpty()) message.string(9, id);
                handle.invoke(client, message.toByteArray());
                if (!id.isEmpty() && !((List<?>)acks.get(client)).contains(id)) throw new AssertionError("ack");
                if (id.equals("first")) frame.invoke(client, 3, new byte[0]);
            }
            if (!kinds.equals(Collections.nCopies(4, "FCM_NEW"))) throw new AssertionError("redelivery");
        }
        System.out.println("PROBE_OK");
    }
}
"""

def check_wrapper(tmp):
    subprocess.run([exe, "--check"], cwd=tmp, check=True, timeout=60)
    # Exercise the compiled wrapper, without executing any of its launch commands.
    guard = tmp / "Guard.cs"
    guard.write_text("""
using System;
using System.Diagnostics;
using System.Reflection;
class Guard {
    static int Main(string[] args) {
        var trial = Assembly.LoadFrom(args[0]).GetType("Trial110", true);
        var flags = BindingFlags.Static | BindingFlags.NonPublic;
        var service = trial.GetMethod("Independent", flags);
        using (var dummy = Process.GetProcessById(Int32.Parse(args[1])))
            if ((bool)service.Invoke(null, new object[]{dummy}) != Boolean.Parse(args[2])) return 1;
        var launch = trial.GetMethod("Launch", flags);
        var app = (ProcessStartInfo)launch.Invoke(null, new object[]{"sample.apk"});
        var store = (ProcessStartInfo)launch.Invoke(null, new object[]{null});
        if (app.EnvironmentVariables["SR_DESKTOP_MODEL"]!="Windows" ||
            app.EnvironmentVariables["WINAPK_PHONE_SIZE"]!="1280x800" ||
            store.EnvironmentVariables["SR_DESKTOP_MODEL"]!=null) return 2;
        foreach (string slot in new[]{"A","B"}) {
            trial.GetProperty("Slot",flags).SetValue(null,slot,null);
            var selected = (ProcessStartInfo)launch.Invoke(null, new object[]{"sample.apk"});
            string home = selected.EnvironmentVariables["LOCALAPPDATA"];
            if (!home.EndsWith("Probe110-"+slot) ||
                selected.EnvironmentVariables["SR_PROBE_PROFILE"]!=slot ||
                !selected.EnvironmentVariables["WEBVIEW2_USER_DATA_FOLDER"].StartsWith(home) ||
                !selected.Arguments.Contains(home)) return 3;
        }
        return 0;
    }
}
""", "utf8")
    csc = Path(os.environ["SystemRoot"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    subprocess.run([csc, "/nologo", "/platform:x64", guard], cwd=tmp, check=True, timeout=30)
    for flags, expected in [(["--gms", "token-service"], True), (["--apk", "sample.apk"], False),
                            (["--java-test", ".", probe], False)]:
        with subprocess.Popen([sys.executable, "-I", "-S", "-c", "input()", *flags],
                              cwd=tmp, stdin=subprocess.PIPE) as dummy:
            try:
                subprocess.run([tmp / "Guard.exe", exe, str(dummy.pid), str(expected)],
                               cwd=tmp, check=True, timeout=15)
            finally:
                dummy.communicate(b"\n", timeout=5)
    print("Service detection and Desktop launch settings OK")


def check_runtime(tmp, engine, replay=False, idle=False):
    runtime = engine / "bin/winapk-runtime.exe"
    profile = tmp / "Win.apk"
    env = launch_env(profile, False)
    env.update(MACAPK_BROKER="0", MACAPK_LOG_LEVEL="5", SR110_TRAY="1", SR_PROBE_PROFILE="A")
    env["SR_TEST_REPLAY"] = "1" if replay else "0"
    src = tmp / "ProbeControl.java"
    src.write_text(control, "utf8")
    subprocess.run([TOOLS / "jdk/jdk-21.0.13.1+2/bin/javac.exe", "-proc:none", "-encoding", "UTF-8",
                    "-d", tmp, "-cp", engine / "lib/*", src,
                    *([Path(__file__).resolve().with_name("ServiceIdleTest.java")] if idle else [])],
                   cwd=tmp, env=env, check=True, timeout=40)
    if idle:
        import uuid
        data = tmp / "empty" / "Win.apk"
        data.mkdir(parents=True)
        isolated = launch_env(data, False)
        isolated.update(MACAPK_BROKER="0", SR_PROBE_PROFILE="desktop-"+uuid.uuid4().hex)
        for store in ("1", "0"):
            result = subprocess.run([runtime, "--data", data, "--java-test", ".", "com.macapk.gms.ServiceIdleTest"],
                                    cwd=tmp, env=dict(isolated, WINAPK_SR_STORE=store),
                                    capture_output=True, timeout=260, creationflags=subprocess.CREATE_NO_WINDOW)
            times = re.findall(rb"IDLE_OK (\d+)", result.stdout)
            if result.returncode or (b"STORE_OK" not in result.stdout if store=="1" else len(times)!=2):
                reasons = re.findall(rb"(?:AssertionError: [a-z ]+|[\w.]+(?:Exception|Error)|ServiceIdleTest.java:\d+)",result.stderr)
                print("Idle probe failed", result.returncode, reasons[-12:], flush=True)
                raise RuntimeError("Idle probe", result.returncode)
            print("OK store timeout" if store=="1" else "OK idle, restart, idle ms "+str(list(map(int,times))), flush=True)
    blocked = ["PUSH", "DISPATCH", "BLOCKED"] * 3
    allowed = [k for event in ("FCM_NEW", "FCM_CANCEL", "FCM_OTHER") for k in ("PUSH", "DISPATCH", event)]
    if replay:
        allowed += ["PUSH", "DISPATCH", "FCM_NEW", "LOGIN", "PUSH", "LOGIN"]
        allowed += ["PUSH", "DISPATCH", "FCM_NEW"] * 3
    control_cls = "com.macapk.gms.ProbeControl"
    for cls, expected, args in [(probe, ["NO_REGISTRATION"], []), (control_cls, blocked, []),
                                (control_cls, allowed, [profile]), (control_cls, blocked, [])]:
        env["SR_PROBE_PROFILE"] = "B" if args else "A"
        result = subprocess.run([runtime, "--data", profile, "--java-test", ".", cls, *args], cwd=tmp,
                                env=env, input=b"", capture_output=True, timeout=25)
        keys = re.findall(rb"(?m)^\[W\] SR110: ([A-Z_]+)\r?$", result.stderr)
        if result.returncode or keys != [k.encode() for k in expected] or (
                cls != probe and b"PROBE_OK" not in result.stdout):
            raise RuntimeError(cls, result.returncode, keys)
        print(cls, "OK", [k for k in expected if k not in ("PUSH", "DISPATCH")])
        if args:
            store = profile / "appops/app-ops.json"
            store.write_bytes(store.read_bytes().replace(b"fixture", b"modified"))


if __name__ == "__main__":
    import argparse
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--desktop", type=Path, help="Test the runtime from a trusted Desktop EXE")
    parser.add_argument("--idle", action="store_true", help="check Desktop API token service lifetime and restart")
    args = parser.parse_args()
    if args.idle and not args.desktop:
        parser.error("--idle requires --desktop")
    with tempfile.TemporaryDirectory(prefix="Проверка приёмника ", dir=BASE) as folder:
        tmp = Path(folder)
        if args.desktop:
            from measure_components import probe as extract
            extract(args.desktop.resolve(strict=True), experiment=lambda engine: check_runtime(tmp, engine, True, args.idle))
        else:
            check_wrapper(tmp)
            check_runtime(tmp, root / "Win.apk")
