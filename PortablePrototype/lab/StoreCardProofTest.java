package com.macapk.loader;

public final class StoreCardProofTest {
    private static final String URL = "https://www.rustore.ru/catalog/app/ru.yandex.smartreserve";
    private static final String STORE = "ru.vk.store";
    private static final String SEND = "android.intent.action.SEND";
    private static final String TEXT = "text/plain";
    private static final Object VIEW = new Object();
    private static long now;

    private static StoreCardProof begin() {
        now = 0;
        return new StoreCardProof("operation", "profile", 7, VIEW, "group", 4, () -> now);
    }

    private static StoreCardProof matched() {
        StoreCardProof proof = begin();
        check(proof.receive(STORE, SEND, TEXT, URL));
        return proof;
    }

    private static boolean use(StoreCardProof proof) {
        return proof.consume("operation", "profile", 7, VIEW, "group", 4);
    }

    private static void check(boolean ok) {
        if (!ok) throw new AssertionError();
    }

    private static String node(int id, int parent, int flags, String type, String text) {
        String box = id >= 7 ? "0,80,360,120" : "0,0,360,70";
        return String.join("\037", "N", "" + id, "" + parent, "" + flags, box, type, "", "", text,
                (flags & 8) == 0 ? "64" : "64,16", "") + "\036";
    }

    private static void welcome() {
        String label = "Соглашаюсь на получение рекламных материалов";
        String checked = node(1, 0, 513, "View", "") + node(2, 1, 523, "View", "")
                + node(3, 2, 513, "View", "") + node(4, 3, 513, "Text", label)
                + node(5, 2, 513, "View", "") + node(6, 5, 609, "android.widget.CheckBox", "")
                + node(7, 1, 523, "View", "") + node(8, 7, 513, "Text", "Продолжить");
        String off = checked.replace("609", "545");
        check(StoreUi.welcomeAction(checked, 10) == 2 && StoreUi.welcomeAction(checked, 12) == 0);
        check(StoreUi.welcomeAction(off, 10) == 0 && StoreUi.welcomeAction(off, 12) == 7);
        for (String invalid : new String[]{off.replace(label, "Другое"), off.replace("545", "513"),
                off.replace("Продолжить", "Принять"), off.replace("545", "544"),
                off + node(9, 1, 523, "View", ""), off + node(10, 5, 545, "android.widget.CheckBox", ""),
                off.replace("5\0372\037", "5\0377\037")}) {
            check(StoreUi.welcomeAction(invalid, 10) == 0 && StoreUi.welcomeAction(invalid, 12) == 0);
        }
    }

    public static void main(String[] args) {
        welcome();
        var waiting = begin();
        check(StoreUi.pendingDetail(waiting.status(), false) == 16);
        check(!StoreUi.pendingEnded(StoreUi.pendingDetail(waiting.status(), false)));
        now = 2_000_000_000L;
        check(StoreUi.pendingDetail(waiting.status(), true) == 28);
        check(StoreUi.pendingEnded(StoreUi.pendingDetail(waiting.status(), true)));
        var diagnostic = matched();
        check(StoreUi.pendingDetail(diagnostic.status(), true) == 25);
        check(!StoreUi.pendingEnded(StoreUi.pendingDetail(diagnostic.status(), true)));
        check(StoreUi.pendingDetail(diagnostic.status(), false) == 17 && use(diagnostic));
        check(diagnostic.status() == 2);
        // Pilot can request a new process only for a closed, unexpired link on the original card.
        check(StoreUi.pendingDetail(diagnostic.status(), true) == 26);
        check(StoreUi.pendingDetail(diagnostic.status(), false) == 18);
        check(StoreUi.pendingEnded(StoreUi.pendingDetail(diagnostic.status(), true)));
        diagnostic = matched();
        now = 2_000_000_000L;
        check(StoreUi.pendingEnded(StoreUi.pendingDetail(diagnostic.status(), false)));
        check(StoreUi.pendingDetail(diagnostic.status(), false) == 21 && !use(diagnostic));
        StoreCardProof proof = matched();
        check(use(proof) && !use(proof));
        for (String link : new String[]{null, "", URL + "?x", URL + "#x", URL + ".fake",
                URL + "/", URL + "\n", " " + URL, URL + " " + URL, URL.replace("https:", "http:"),
                URL.replace("rustore.ru", "rustore.ru.invalid"),
                URL.replace("ru.yandex.smartreserve", "ru.yandex.yandexmaps")}) {
            proof = begin();
            check(!proof.receive(STORE, SEND, TEXT, link));
            check(!proof.receive(STORE, SEND, TEXT, URL) && !use(proof));
        }
        check(!begin().receive("other", SEND, TEXT, URL));
        check(!begin().receive(STORE, SEND + "_MULTIPLE", TEXT, URL));
        check(!begin().receive(STORE, SEND, "text/html", URL));
        proof = matched();
        check(!proof.receive(STORE, SEND, TEXT, URL) && !use(proof));
        proof = begin();
        check(!use(proof) && !proof.receive(STORE, SEND, TEXT, URL));
        proof = matched();
        proof.cancel();
        check(StoreUi.pendingEnded(StoreUi.pendingDetail(proof.status(), false)));
        check(!use(proof));
        for (long age : new long[]{-1, 2_000_000_000L}) {
            proof = begin();
            now = age;
            check(!proof.receive(STORE, SEND, TEXT, URL));
            proof = matched();
            now = age;
            check(!use(proof));
        }
        for (int i = 0; i < 6; i++) {
            proof = matched();
            check(!proof.consume(i == 0 ? "other" : "operation", i == 1 ? "other" : "profile",
                    i == 2 ? 8 : 7, i == 3 ? new Object() : VIEW, i == 4 ? "other" : "group",
                    i == 5 ? 5 : 4));
            check(!use(proof));
        }
        System.out.println("StoreCardProof passed");
    }
}
