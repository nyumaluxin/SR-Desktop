package com.macapk.loader;

import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Intent;
import android.os.Handler;
import android.os.Looper;
import android.os.Message;
import java.util.function.BooleanSupplier;

/** Offline, headless JVM. Never open a host clipboard or a real share target. */
public final class StoreShareTest {
    private static final Object provider = new Object();
    private static final String store = "ru.vk.store";
    private static final String url = "https://www.rustore.ru/catalog/app/ru.yandex.smartreserve";

    private static void check(boolean ok) {
        if (!ok) throw new AssertionError();
    }

    private static StoreShare scope(boolean active) throws Exception {
        var ctor = StoreShare.class.getDeclaredConstructor(StoreCardProof.class, BooleanSupplier.class);
        ctor.setAccessible(true);
        return ctor.newInstance(new StoreCardProof("op", "profile", 7, provider, "group", 1,
                () -> 0L), (BooleanSupplier) () -> active);
    }

    private static String row(int id, int parent, String bounds, String text, boolean click) {
        return String.join("\037", "N", "" + id, "" + parent, "", bounds, "", "", "", text,
                click ? "16" : "", "") + "\036";
    }

    private static void cardChecks() {
        String heading = row(1, 0, "0,64,360,249", "", false)
                + row(2, 1, "20,65,340,115", "СмартРезерв", false)
                + row(3, 1, "20,115,340,145", "ООО «ЯНДЕКС»", false);
        String button = row(4, 1, "20,176,340,230", "Скачать", true);
        String tree = heading + button;
        check(StoreUi.group(tree, 4) != null && StoreUi.clear(tree, 4));
        check(StoreUi.validMode("1", null) && StoreUi.validMode(null, "2000077"));
        check(!StoreUi.validMode("1", "2000077") && !StoreUi.validMode(null, null));
        for (String bad : new String[]{"0", "01", "-1", "", "2147483648", "2.20.0"})
            check(!StoreUi.validMode(null, bad));
        String update = tree.replace("Скачать", "Обновить");
        check(StoreUi.group(update, 4, false) == null);
        check(StoreUi.group(update, 4, true) != null && StoreUi.group(tree, 4, true) != null);
        check(!StoreUi.group(update, 4, true).equals(StoreUi.group(tree, 4, true)));
        for (String bad : new String[]{"Открыть", "Обновить все", "Установить", "Возобновить"})
            check(StoreUi.group(update.replace("Обновить", bad), 4, true) == null);
        check(StoreUi.group(update.replace("ЯНДЕКС", "Другой"), 4, true) == null);
        check(StoreUi.group(update + row(9, 4, "20,176,340,230", "Открыть", false), 4, true) == null);
        check(StoreUi.group(tree.replace("ЯНДЕКС", "Издатель"), 4) == null);
        check(StoreUi.group(tree.replace("СмартРезерв", "Яндекс Карты"), 4) == null);
        check(StoreUi.group(heading + row(4, 8, "20,176,340,230", "Скачать", true), 4) == null);
        check(StoreUi.group(tree + button, 4) == null);
        check(!StoreUi.clear(tree + row(5, 1, "80,200,120,230", "Другое", true), 4));
        String menu = row(6, 1, "304,8,352,56", "", true);
        check(StoreUi.menuNode(tree + menu, 6) != null);
        check(StoreUi.menuNode(tree + menu + menu, 6) == null);
        for (int top : new int[]{561, 672}) {
            String bounds = "20," + top + ",340," + (top + 60);
            String share = row(7, 1, bounds, "Поделиться", true);
            check(StoreUi.shareTarget(share, 7));
            check(!StoreUi.shareTarget(share, 8));
            check(!StoreUi.shareTarget(share + row(8, 1, bounds, "Поделиться", true), 7));
            check(!StoreUi.shareTarget(share.replace("Поделиться", "Поделиться ещё"), 7));
        }
    }

    private static void stabilityChecks() throws Exception {
        var stable = StoreUi.class.getDeclaredMethod("stable", String.class);
        var since = StoreUi.class.getDeclaredField("stableSince");
        stable.setAccessible(true);
        since.setAccessible(true);
        check(!(boolean) stable.invoke(null, "card"));
        for (int i = 0; i < 3; i++) {
            since.setLong(null, android.os.SystemClock.uptimeMillis());
            check(!(boolean) stable.invoke(null, "card"));
        }
        since.setLong(null, android.os.SystemClock.uptimeMillis() - 750);
        check((boolean) stable.invoke(null, "card"));
        check(!(boolean) stable.invoke(null, "card + new rows"));
    }

    public static void main(String[] args) throws Exception {
        check(java.awt.GraphicsEnvironment.isHeadless());
        cardChecks();
        check(StoreUi.percent("Загружается, 42,5 %") == 42 && StoreUi.percent("100%") == 100);
        check(StoreUi.percent("7 %") == 7 && StoreUi.percent("101%") == -1);
        check(StoreUi.percent("Скидка 30%") == -1 && StoreUi.percent("10% 20%") == -1);
        check(StoreUi.percent(0, 1, .75f) == 75 && StoreUi.percent(10, 30, 20) == 50);
        check(StoreUi.percent(0, 0, 0) == -1 && StoreUi.percent(0, 1, Float.NaN) == -1);
        check(StoreUi.combine(20, 20) == 20 && StoreUi.combine(20, -1) == 20);
        check(StoreUi.combine(StoreUi.combine(20, 30), 30) == -2);
        stabilityChecks();
        // Windows UIA issues ACTION_FOCUS before Invoke. A focus event alone
        // must never enter the native permission check or dispatch an action.
        StoreUi.perform(7, android.view.accessibility.AccessibilityNodeInfo.ACTION_FOCUS);
        var currentPhase = StoreUi.class.getDeclaredField("phase");
        currentPhase.setAccessible(true);
        check(currentPhase.getInt(null) == 0);
        for (String value : new String[]{"ОШИБКА", "ПОВТОРИТЬ", "ВОЗОБНОВИТЬ"}) {
            QueueStop stop = new QueueStop();
            stop.observe(value);
            stop.observe("50%");
            check(stop.stopped());
        }
        var enabled = StoreShare.class.getDeclaredField("enabled");
        enabled.setAccessible(true);
        enabled.setBoolean(null, true);
        var share = new Intent(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_TEXT, url);
        var chooser = Intent.createChooser(share, null);
        // No native pasteboard or logging library in the test JVM.
        var available = Class.forName("android.content.ClipboardManager$Service").getDeclaredField("sAvail");
        available.setAccessible(true);
        available.setInt(null, 0);
        var clipboard = new ClipboardManager();
        clipboard.setPrimaryClip(ClipData.newPlainText(null, "manual"));
        check(!StoreShare.intercept(store, chooser));
        var handler = new Handler((Looper) null);
        var first = scope(true);
        StoreShare.restore(first);
        var queueType = Class.forName("android.os.MessageQueue");
        var constructor = queueType.getDeclaredConstructor();
        constructor.setAccessible(true);
        var queue = constructor.newInstance();
        var enqueue = queueType.getDeclaredMethod("enqueueMessage", Message.class, long.class);
        enqueue.setAccessible(true);
        Message pending = Message.obtain(handler, () -> {
            check(StoreShare.capture() == first);
            clipboard.clearPrimaryClip();
            clipboard.setPrimaryClip(ClipData.newPlainText(null, "automatic"));
            check(StoreShare.intercept(store, chooser));
        });
        check((boolean) enqueue.invoke(queue, pending, 0L));
        StoreShare.restore(null);
        handler.dispatchMessage(pending);
        check(first.matched() && StoreShare.capture() == null);
        check("manual".contentEquals(clipboard.getPrimaryClip().getItemAt(0).getText()));
        handler.dispatchMessage(pending);
        check(!first.matched());
        first.cancel();
        handler.dispatchMessage(pending);
        check(!first.matched() && !StoreShare.intercept(store, chooser));
        clipboard.clearPrimaryClip();
        check(!clipboard.hasPrimaryClip());
        for (boolean active : new boolean[]{true, false}) {
            var other = scope(active);
            StoreShare.restore(other);
            check(StoreShare.intercept(store, active ? new Intent(Intent.ACTION_SEND)
                    .setType("text/plain").putExtra(Intent.EXTRA_TEXT, url + "?x") : chooser));
            check(!other.matched());
            StoreShare.restore(null);
        }
        // A cancelled action may be posted by a pool thread without the tag.
        var field = StoreShare.class.getDeclaredField("pending");
        field.setAccessible(true);
        @SuppressWarnings("unchecked")
        var outstanding = (java.util.concurrent.atomic.AtomicReference<StoreShare>) field.get(null);
        var cancelled = scope(true);
        outstanding.set(cancelled);
        StoreShare.restore(cancelled);
        Message worker = Message.obtain(handler, () -> {
            check(StoreShare.capture() == null);
            check(StoreShare.intercept(store, chooser));
            clipboard.setPrimaryClip(ClipData.newPlainText(null, "worker"));
        });
        var posted = java.util.concurrent.CompletableFuture.runAsync(() -> {
            try { check((boolean) enqueue.invoke(queue, worker, 0L)); }
            catch (ReflectiveOperationException failure) { throw new AssertionError(failure); }
        });
        posted.get(2, java.util.concurrent.TimeUnit.SECONDS);
        cancelled.cancel();
        StoreShare.restore(null);
        handler.dispatchMessage(worker);
        check(!cancelled.matched() && !clipboard.hasPrimaryClip());
        check(outstanding.get() == cancelled);
        StoreShare.restore(cancelled);
        check(StoreShare.intercept(store, chooser) && !cancelled.matched());
        StoreShare.restore(null);
        handler.dispatchMessage(worker);
        check(StoreShare.intercept(store, chooser) && StoreShare.localClipboard());
        check(!cancelled.matched());
        System.out.println("StoreShare passed");
    }
}
