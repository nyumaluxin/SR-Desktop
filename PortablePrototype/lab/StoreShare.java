package com.macapk.loader;

import android.content.Intent;
import java.nio.file.Path;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicReference;
import java.util.function.BooleanSupplier;

/** One automatic RuStore share. Descendants keep the local sink even after cancellation. */
public final class StoreShare {
    private static final ThreadLocal<StoreShare> current = new ThreadLocal<>();
    private static final AtomicBoolean issued = new AtomicBoolean();
    // A worker can post without the initiating thread's context. While a reply is
    // outstanding, never allow such a send to reach Windows or count as evidence.
    // The private automatic process is retired before a manual process starts.
    private static final AtomicReference<StoreShare> pending = new AtomicReference<>();
    private static volatile boolean enabled;
    private final StoreCardProof proof;
    private final BooleanSupplier active;
    private boolean tested;
    private volatile boolean matched;

    private StoreShare(StoreCardProof proof, BooleanSupplier active) {
        this.proof = proof;
        this.active = active;
    }

    // Only Android messages posted by the action inherit its scope. In particular,
    // subsequent input on the same looper does not inherit a previous callback.
    public static StoreShare capture() {
        return enabled ? current.get() : null;
    }

    public static void restore(StoreShare scope) {
        if (scope == null) current.remove();
        else current.set(scope);
    }

    public static boolean localClipboard() {
        return capture() != null || pending.get() != null;
    }

    static StoreShare begin(Object provider, String group, long generation,
                            BooleanSupplier active, BooleanSupplier invoke) throws Exception {
        String operation = System.getenv("SR_STORE_OPERATION");
        String profile = System.getenv("SR_STORE_PROFILE");
        if (!StoreUi.enabled
                || operation == null || !operation.matches("Local\\\\SR[.]Store[.][0-9a-f]{32}")
                || profile == null || !Path.of(profile, "android").toRealPath().equals(
                        Path.of(System.getProperty("winapk.android.root")).toRealPath())
                || !"ru.vk.store".equals(ActivityHost.peek().getPackageName())
                || !active.getAsBoolean() || !issued.compareAndSet(false, true)) return null;
        enabled = true;
        StoreShare trial = new StoreShare(null, active);
        restore(trial);
        try {
            Class.forName("com.winapk.aospapp.ActivityTaskService").getMethod("checkStoreShare").invoke(null);
            if (!trial.tested || !active.getAsBoolean()) return null;
            StoreShare request = new StoreShare(new StoreCardProof(operation, profile,
                    ProcessHandle.current().pid(), provider, group, generation, System::nanoTime), active);
            restore(request);
            boolean dispatched = false;
            try {
                if (!active.getAsBoolean()) return null;
                pending.set(request);
                dispatched = invoke.getAsBoolean();
                return dispatched ? request : null;
            } finally {
                if (!dispatched) request.cancel();
            }
        } finally {
            restore(null);
        }
    }

    public static boolean intercept(String caller, Intent intent) {
        StoreShare scope = capture();
        if (intent == null || (scope == null && pending.get() == null)) return false;
        String action = intent.getAction();
        if (!Intent.ACTION_CHOOSER.equals(action) && !Intent.ACTION_SEND.equals(action)
                && !Intent.ACTION_SEND_MULTIPLE.equals(action) && !Intent.ACTION_SENDTO.equals(action))
            return false;
        if (scope == null) {
            StoreShare unresolved = pending.get();
            if (unresolved != null) unresolved.cancel();
            return true;
        }
        try {
            if (Intent.ACTION_CHOOSER.equals(action))
                intent = (Intent) intent.getParcelableExtra(Intent.EXTRA_INTENT);
            String text = intent == null ? null : intent.getStringExtra(Intent.EXTRA_TEXT);
            if (scope.proof == null) {
                scope.tested = "ru.vk.store".equals(caller) && "local-test".equals(text)
                        && Intent.ACTION_SEND.equals(intent.getAction()) && "text/plain".equals(intent.getType());
            } else {
                if (intent == null || !scope.active.getAsBoolean()) scope.cancel();
                else scope.matched = scope.proof.receive(caller, intent.getAction(), intent.getType(), text);

            }
        } catch (RuntimeException malformed) {
            scope.cancel();
        }
        return true;
    }

    void cancel() {
        if (proof != null) proof.cancel();
        matched = false;
    }

    int status() { return proof.status(); }

    boolean matched() { return matched; }

    boolean consume(Object provider, String group, long generation) {
        if (!active.getAsBoolean()) cancel();
        return proof.consume(System.getenv("SR_STORE_OPERATION"), System.getenv("SR_STORE_PROFILE"),
                ProcessHandle.current().pid(), provider, group, generation);
    }
}
