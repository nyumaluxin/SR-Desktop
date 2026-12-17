"""Instrument Win.apk host classes only, never the installed applications."""
import io
import os
from pathlib import Path
import subprocess
import zipfile

from build_winapk_110 import BASE, LAB, TOOLS

LOADER = "com/macapk/loader/"
MCS = "com/macapk/gms/McsClient"
MANAGER = "android/app/NotificationManager"
HOST = LOADER + "HostNotifications"
BOOT = LOADER + "Boot"


def edit(text, old, new):
    if text.count(old) != 1:
        raise ValueError(old)
    return text.replace(old, new)


def modify(cls, s):
    def before(marker, code):
        nonlocal s
        s = edit(s, marker, code + "\n            " + marker)

    if cls == MCS:
        before('log("connected to " + socket.getInetAddress()', 'NativeLog.w("SR110", "CONNECTED");')
        before('log("connection ended: " + t);', 'NativeLog.w("SR110", "DISCONNECTED");')
        before('throw new IOException("login rejected:', 'NativeLog.w("SR110", "LOGIN_ERROR");')
        before('log("LOGGED IN', 'NativeLog.w("SR110", "LOGIN");')
        before('if (category == null) { log(', 'if ("ru.yandex.smartreserve".equals(category)) NativeLog.w("SR110", "PUSH");')
        s = edit(s, 'log("push for " + category + " id=" + extras.get("google.message_id"));',
                 '''if ("ru.yandex.smartreserve".equals(category)) {
                NativeLog.w("SR110", "DISPATCH");
                String kind = "FCM_OTHER";
                for (String value : extras.values()) {
                    if (value == null) continue;
                    if (value.contains("Онлайн-бронь отменена")) { kind = "FCM_CANCEL"; break; }
                    if (value.contains("Пришла новая онлайн бронь")) kind = "FCM_NEW";
                }
                if (Boolean.TRUE.equals(com.macapk.loader.SpecialAccessStore.holds("android.permission.POST_NOTIFICATIONS")))
                    NativeLog.w("SR110", kind);
                else NativeLog.w("SR110", "BLOCKED");
            }''')
        s = s.replace('NativeLog.w("SR110"', 'com.macapk.loader.NativeLog.w("SR110"')
    elif cls == BOOT:
        before('startPushChannel(application, manifest);', 'NativeLog.w("SR110", "READY");')
        before('NativeLog.w(TAG, "FCM deliver failed:', 'NativeLog.w("SR110", "BROADCAST_ERROR");')
        s = edit(s, 'fapp.sendOrderedBroadcast(intent,\n                                "com.google.android.c2dm.permission.SEND");',
                 '''fapp.sendOrderedBroadcast(intent, "com.google.android.c2dm.permission.SEND");
                        if ("ru.yandex.smartreserve".equals(pkg)) NativeLog.w("SR110", "BROADCAST");''')
    elif cls == MANAGER:
        s = edit(s, 'if (notification == null || !areNotificationsEnabled()) return;',
                 '''com.macapk.loader.NativeLog.w("SR110", "NOTIFY");
        if (notification == null || !areNotificationsEnabled()) {
            com.macapk.loader.NativeLog.w("SR110", "BLOCKED"); return;
        }''')
        s = edit(s, 'if (importance <= IMPORTANCE_NONE) return;',
                 '''if (importance <= IMPORTANCE_NONE) {
            com.macapk.loader.NativeLog.w("SR110", "CHANNEL_OFF"); return;
        }''')
    elif cls == HOST:
        s = edit(s, 'if (n == null || !available()) return;',
                 '''boolean tray = "1".equals(System.getenv("SR110_TRAY"));
        if (n == null) return;
        if (!tray && !available()) { NativeLog.w("SR110", "NO_HOST"); return; }''')
        s = edit(s, 'NativeLog.w(TAG, "notify " + key(tag, id) + ": no title and no text, not shown");',
                 'NativeLog.w("SR110", "EMPTY");')
        before('List<Notification.Action> shown = shownActions(n);\n        String[] titles', '''
        if (tray) {
            if (!popup) { NativeLog.w("SR110", "QUIET"); return; }
            String summary = String.valueOf(title) + " " + String.valueOf(text);
            if (summary.contains("Онлайн-бронь отменена")) NativeLog.w("SR110", "CANCEL");
            else if (summary.contains("Пришла новая онлайн бронь")) NativeLog.w("SR110", "NEW");
            else NativeLog.w("SR110", "OTHER");
            return;
        }''')
    return s


def probe_mcs(s):
    # Only the receiver process has no current Application. Keep Boot's path intact.
    s = edit(s, 'String self = null;', '''String self = PushProbe.active() ? PushProbe.PACKAGE : null;''')
    s = edit(s, 'if (persistentId != null) queueAck(persistentId);',
             '''if (persistentId != null) queueAck(persistentId);
            if (PushProbe.active()) {
                sDispatcher.deliver(category, extras);
                return;
            }''')
    s = edit(s, 'long androidId = CheckinClient.ensureAndroidId();\n        long securityToken',
             '''long androidId = PushProbe.active() ? GmsStore.androidId() : CheckinClient.ensureAndroidId();
        long securityToken''')
    return s


def compile_classes(tmp, release, *, desktop=False, probe=False):
    java = BASE / "source/runtime/java"
    out = tmp / "classes"
    out.mkdir()
    src = []
    if probe:
        # NAME was a compile-time constant. Rebuild both the publisher and the client.
        for name in ("GmsTokenService.java", "GmsTokens.java"):
            source = (java / "com/macapk/gms" / name).read_text("utf8")
            if name == "GmsTokenService.java":
                source = edit(source, 'public static final String NAME = "winapk.gms.tokens";', '''
    public static final String NAME = profileService();
    private static String profileService() {
        String slot = System.getenv("SR_PROBE_PROFILE");
        if (!"A".equals(slot) && !"B".equals(slot)
                && (slot == null || !slot.matches("desktop-(main|[a-f0-9]{32})")))
            throw new IllegalStateException("Missing profile");
        return "winapk.gms.tokens.sr110." + slot;
    }''')
            (tmp / name).write_text(source, "utf8")
            src.append(tmp / name)
        access = tmp / "SpecialAccessStore.java"
        original = (java / (LOADER + access.name)).read_text("utf8")
        access.write_text(edit(original, 'public static Boolean holds(String perm) {', '''
    public static boolean probeNotificationsAllowed() {
        String[] id = identityFor("ru.yandex.smartreserve");
        return id != null && tokGranted(build(id).perms.get("android.permission.POST_NOTIFICATIONS"));
    }

    public static Boolean holds(String perm) {'''), "utf8")
        src.extend([access, LAB / "PushProbe.java"])
    if desktop:
        build = (java / "android/os/Build.java").read_text("utf8")
        build = edit(build, 'String m = null;', '''String m = "Windows".equals(System.getenv("SR_DESKTOP_MODEL"))
                ? "Windows" : null;''')
        path = tmp / "Build.java"
        path.write_text(build, "utf8")
        src.append(path)
    for name in (MCS, BOOT, MANAGER, HOST):
        f = tmp / (name.split("/")[-1] + ".java")
        code = modify(name, (java / (name + ".java")).read_text("utf8"))
        f.write_text(probe_mcs(code) if probe and name == MCS else code, "utf8")
        src.append(f)
    jars = []
    for name in release.namelist():
        if name.startswith("Win.apk/lib/") and name.endswith(".jar"):
            j = tmp / Path(name).name
            j.write_bytes(release.read(name))
            jars.append(str(j))
    subprocess.run([TOOLS / "jdk/jdk-21.0.13.1+2/bin/javac.exe", "-encoding", "UTF-8",
                    "-proc:none", "-classpath", os.pathsep.join(jars), "-d", out,
                    *src, LAB / "PushControl.java"], check=True, timeout=60)
    return out


def replace_classes(data, out, framework):
    classes = {p.relative_to(out).as_posix(): p for p in out.rglob("*.class")
               if p.relative_to(out).as_posix().startswith("android/") == framework}
    result = io.BytesIO()
    with zipfile.ZipFile(io.BytesIO(data)) as src, zipfile.ZipFile(result, "w") as dst:
        if any(n.endswith((".RSA", ".SF", ".DSA")) for n in src.namelist()):
            raise ValueError("Signed jar")
        for item in src.infolist():
            repl = classes.pop(item.filename, None)
            dst.writestr(item, repl.read_bytes() if repl else src.read(item))
        for name, file in classes.items():
            if name not in ("PushControl.class", "com/macapk/gms/PushProbe.class"):
                raise ValueError(name)
            dst.writestr(name, file.read_bytes())
    return result.getvalue()
