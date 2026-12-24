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
    # handleData runs on one MCS reader. Keep only transport IDs in that client's
    # memory across reconnects. An absent ID never suppresses a notification.
    s = edit(s, 'private McsClient() {}', '''
    private final java.util.LinkedHashSet<String> receiverDeliveries = new java.util.LinkedHashSet<>();
    private McsClient() {}''')
    s = edit(s, 'if (persistentId != null) queueAck(persistentId);',
             '''if (persistentId != null) queueAck(persistentId);
            if (PushProbe.active()) {
                boolean track = persistentId != null && !persistentId.isEmpty() && persistentId.length() <= 256;
                if (track && receiverDeliveries.contains(persistentId)) return;
                sDispatcher.deliver(category, extras);
                if (track) {
                    receiverDeliveries.add(persistentId);
                    if (receiverDeliveries.size() > 256) receiverDeliveries.removeFirst();
                }
                return;
            }''')
    s = edit(s, 'long androidId = CheckinClient.ensureAndroidId();\n        long securityToken',
             '''long androidId = PushProbe.active() ? GmsStore.androidId() : CheckinClient.ensureAndroidId();
        long securityToken''')
    return s


def store_sources(tmp, java):
    """Patch the pinned runtime sources only in the private desktop build tree."""
    sources = [LAB / "StoreCardProof.java", LAB / "StoreShare.java", LAB / "StoreUi.java"]

    def write(path, code):
        target = tmp / path.name
        target.write_text(code, "utf8")
        sources.append(target)

    path = java / LOADER / "HostAccessibility.java"
    code = edit(path.read_text("utf8"), "    private HostAccessibility() {}", """
    static native boolean storeStep(int before, int after, long node);
    private HostAccessibility() {}""")
    code = edit(code, "            boolean done = false;", """            if (StoreUi.enabled) {
                StoreUi.perform(nodeId, action);
                requestSnapshot();
                return;
            }
            boolean done = false;""")
    code = edit(code, "        String snapshot;","""        if (StoreUi.enabled) {
            String current = StoreUi.snapshot();
            if (current != null && !sink.publish(current)) {
                StoreUi.fail(11);
                setActive(false);
            }
            return;
        }
        String snapshot;""")
    write(path, code)
    path = java / LOADER / "ActivityHost.java"
    entry = "static void macapkDeliverCrossApp(Intent intent, String sender) {"
    write(path, edit(path.read_text("utf8"), entry, entry + """
        if (StoreUi.enabled) StoreUi.navigation.incrementAndGet();"""))

    path = java / "android/text/style/ClickableSpan.java"
    write(path, edit(path.read_text("utf8"), "    public abstract void onClick", """
    private static final java.util.concurrent.atomic.AtomicInteger nextId = new java.util.concurrent.atomic.AtomicInteger();
    private final int spanId = nextId.getAndIncrement();
    public int getId() { return spanId; }
    public abstract void onClick"""))

    path = java / "android/os/Message.java"
    code = edit(path.read_text("utf8"), "    public int what;", """    com.macapk.loader.StoreShare storeShare;
    public int what;""")
    write(path, edit(code, "void recycleUnchecked() {", """void recycleUnchecked() {
        storeShare = null;"""))

    path = java / "android/os/MessageQueue.java"
    write(path, edit(path.read_text("utf8"), "            msg.markInUse();\n            msg.when = when;", """
            msg.storeShare = com.macapk.loader.StoreShare.capture();
            msg.markInUse();
            msg.when = when;"""))

    path = java / "android/os/Handler.java"
    write(path, edit(path.read_text("utf8"), "    public void dispatchMessage(Message msg) {", """
    public void dispatchMessage(Message msg) {
        var previous = com.macapk.loader.StoreShare.capture();
        if (previous == msg.storeShare) {
            dispatchOriginal(msg);
            return;
        }
        com.macapk.loader.StoreShare.restore(msg.storeShare);
        try { dispatchOriginal(msg); }
        finally { com.macapk.loader.StoreShare.restore(previous); }
    }

    private void dispatchOriginal(Message msg) {"""))

    path = java / "android/content/ClipboardManager.java"
    code = path.read_text("utf8")
    for method in ("setPrimaryClip(ClipData clip)", "clearPrimaryClip()"):
        header = "public void " + method + " {"
        code = edit(code, header, header + "\n        if (com.macapk.loader.StoreShare.localClipboard()) return;")
    write(path, code)

    path = BASE / "source/windows/java/aosp_app/com/winapk/aospapp/ActivityTaskService.java"
    code = edit(path.read_text("utf8"), "    private final AospApp app;", """
    private final AospApp app;

    public static void checkStoreShare() {
        Intent test = new Intent(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_TEXT, "local-test");
        new ActivityTaskService(null).startActivity(null, "ru.vk.store", null,
                Intent.createChooser(test, null), null, null, null, -1, 0, null, null);
    }""")
    header = "        if (android.content.pm.PackageManager.ACTION_REQUEST_PERMISSIONS"
    code = edit(code, header, """        if (com.macapk.loader.StoreShare.intercept(callingPackage, intent)) return 0;
""" + header)
    # Hidden API constants inlined in the original aosp-app.jar (javap -c).
    code = code.replace("ActivityManager.START_SUCCESS", "0").replace("ActivityManager.START_INTENT_NOT_RESOLVED", "-91")
    for field in ("ACTION_REQUEST_PERMISSIONS", "EXTRA_REQUEST_PERMISSIONS_NAMES", "EXTRA_REQUEST_PERMISSIONS_RESULTS"):
        prefix, suffix = field.split("_", 1)
        code = code.replace("android.content.pm.PackageManager." + field, f'"android.content.pm.{prefix.lower()}.{suffix}"')
    write(path, code)
    return sources


def compile_classes(tmp, release, *, desktop=False, probe=False, store_ui=True, desktop_api=False):
    java = BASE / "source/runtime/java"
    out = tmp / "classes"
    out.mkdir()
    src = []
    if probe:
        # NAME was a compile-time constant. Rebuild both the publisher and the client.
        for name in ("GmsTokenService.java", "GmsTokens.java"):
            source = (java / "com/macapk/gms" / name).read_text("utf8")
            if name == "GmsTokenService.java":
                if desktop_api:
                    # A service per restaurant is expensive after a switch. Keep
                    # Win.apk's in-flight guard and on-demand restart unchanged.
                    source = edit(source, "static final long IDLE_MS = 5 * 60_000L;",
                                  'static final long IDLE_MS = "1".equals(System.getenv("WINAPK_SR_STORE"))'
                                  ' ? 5 * 60_000L : 60_000L;')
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
    if desktop and probe and store_ui:
        src.extend(store_sources(tmp, java))
    if desktop_api:
        tasks = BASE / "source/windows/java/aosp_app/com/winapk/aospapp/Tasks.java"
        code = edit(tasks.read_text("utf8"), "final IBinder token = new Binder();", "final IBinder token;")
        code = edit(code, "this.info = info;", "this.info = info;\n            this.token = PassportActivityToken.create(info);")
        (tmp / tasks.name).write_text(code, "utf8")
        src.extend([tmp / tasks.name, LAB / "PassportActivityToken.java"])
    if desktop:
        build = (java / "android/os/Build.java").read_text("utf8")
        # Build.macapkHostModel already enforces printable ASCII and a 40-character limit.
        build = edit(build, 'String m = null;', 'String m = System.getenv("SR_DESKTOP_MODEL");')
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


def replace_classes(data, out, framework, *, aosp=False):
    classes = {p.relative_to(out).as_posix(): p for p in out.rglob("*.class")
               if p.relative_to(out).as_posix().startswith("android/") == framework
               and p.relative_to(out).as_posix().startswith("com/winapk/aospapp/") == aosp}
    result = io.BytesIO()
    with zipfile.ZipFile(io.BytesIO(data)) as src, zipfile.ZipFile(result, "w") as dst:
        if any(n.endswith((".RSA", ".SF", ".DSA")) for n in src.namelist()):
            raise ValueError("Signed jar")
        for item in src.infolist():
            repl = classes.pop(item.filename, None)
            dst.writestr(item, repl.read_bytes() if repl else src.read(item))
        for name, file in classes.items():
            if name not in ("PushControl.class", "com/macapk/gms/PushProbe.class",
                            "com/winapk/aospapp/PassportActivityToken.class",
                            LOADER + "StoreCardProof.class", LOADER + "StoreCardProof$State.class",
                            LOADER + "StoreShare.class", LOADER + "StoreUi.class", LOADER + "QueueStop.class"):
                raise ValueError(name)
            dst.writestr(name, file.read_bytes())
    return result.getvalue()
