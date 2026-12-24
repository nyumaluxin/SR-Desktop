package com.macapk.loader;

import java.util.concurrent.TimeUnit;
import java.util.function.LongSupplier;

/**
 * Single-use evidence from RuStore's local share intent. The caller must already
 * have verified the window, process, profile, card group and the share action.
 * A match does not grant installation permission or replace the install checks.
 */
final class StoreCardProof {
    private static final String LINK = "https://www.rustore.ru/catalog/app/ru.yandex.smartreserve";
    private static final long LIMIT = TimeUnit.SECONDS.toNanos(2);
    private enum State { WAITING, MATCHED, CLOSED }

    private final String operation;
    private final String profile;
    private final long pid;
    private final Object provider;
    private final String group;
    private final long generation;
    private final LongSupplier clock;
    private final long start;
    private State state = State.WAITING;

    StoreCardProof(String operation, String profile, long pid, Object provider, String group,
                   long generation, LongSupplier clock) {
        if (operation == null || operation.isBlank() || profile == null || profile.isBlank()
                || pid <= 0 || provider == null || group == null || group.isBlank())
            throw new IllegalArgumentException("Missing card context");
        this.operation = operation;
        this.profile = profile;
        this.pid = pid;
        this.provider = provider;
        this.group = group;
        this.generation = generation;
        this.clock = clock;
        start = clock.getAsLong();
    }

    private boolean current() {
        long age = clock.getAsLong() - start;
        return age >= 0 && age < LIMIT;
    }

    // Diagnostic only. Never grants or consumes a download.
    synchronized int status() {
        return (state == State.WAITING ? 0 : state == State.MATCHED ? 1 : 2)
                | (current() ? 0 : 4);
    }

    // Never retain the shared text. Any second reply invalidates the first.
    synchronized boolean receive(String caller, String action, String mime, String text) {
        boolean waiting = state == State.WAITING;
        state = State.CLOSED;
        if (!waiting || !current() || !"ru.vk.store".equals(caller)
                || !"android.intent.action.SEND".equals(action)
                || !"text/plain".equals(mime) || !LINK.equals(text)) return false;
        state = State.MATCHED;
        return true;
    }

    synchronized void cancel() {
        state = State.CLOSED;
    }

    // Consume only after the menu closes and the original group is visible again.
    synchronized boolean consume(String operation, String profile, long pid, Object provider,
                                 String group, long generation) {
        boolean matched = state == State.MATCHED;
        state = State.CLOSED;
        return matched && current() && this.pid == pid && this.provider == provider
                && this.generation == generation && this.operation.equals(operation)
                && this.profile.equals(profile) && this.group.equals(group);
    }
}
