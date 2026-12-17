package com.macapk.gms;

import com.macapk.loader.NativeLog;
import com.macapk.loader.SpecialAccessStore;
import java.io.IOException;
import java.util.Map;

/** Private one-profile experiment. No Android application or account service. */
public final class PushProbe {
    static final String PACKAGE = "ru.yandex.smartreserve";
    private static volatile boolean receiving;
    static boolean active() { return receiving; }

    static String event(Map<String, String> data) {
        String kind = "FCM_OTHER";
        for (String value : data.values()) {
            if (value == null) continue;
            if (value.contains("Онлайн-бронь отменена")) return "FCM_CANCEL";
            if (value.contains("Пришла новая онлайн бронь")) kind = "FCM_NEW";
        }
        return kind;
    }

    private static void deliver(String pkg, Map<String, String> data) {
        if (!PACKAGE.equals(pkg)) return;
        NativeLog.w("SR110", "DISPATCH");
        NativeLog.w("SR110", SpecialAccessStore.probeNotificationsAllowed() ? event(data) : "BLOCKED");
    }

    public static void main(String[] args) throws IOException {
        if (args.length != 0) throw new IllegalArgumentException();
        if (!GmsStore.hasEverRegistered(PACKAGE) || GmsStore.androidId() == 0 || GmsStore.securityToken() == 0) {
            NativeLog.w("SR110", "NO_REGISTRATION");
            return;
        }
        if (!SpecialAccessStore.probeNotificationsAllowed()) {
            NativeLog.w("SR110", "BLOCKED");
            return;
        }
        receiving = true;
        McsClient.setDispatcher(PushProbe::deliver);
        NativeLog.w("SR110", "READY");
        try {
            McsClient.start();
            System.in.read(); // The tray owns the write end. EOF also stops an orphan.
        } finally {
            McsClient.stop();
        }
    }
}
