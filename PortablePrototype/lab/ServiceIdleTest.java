package com.macapk.gms;

import java.util.concurrent.TimeUnit;

// Runs only in the disposable, empty profile created by test_push_probe.py.
// Exercise the ordinary client and a harmless request with an empty account list.
public class ServiceIdleTest {
    static boolean published() {
        return android.os.MacApkBinderTransport.lookUp(GmsTokenService.NAME) != null;
    }

    static void request() {
        GmsTokens.migrate();
        if (!published()) throw new AssertionError("service unavailable");
    }

    static long waitForIdle() throws Exception {
        long start = System.nanoTime();
        while (published()) {
            if (System.nanoTime()-start > TimeUnit.SECONDS.toNanos(85)) throw new AssertionError("idle timeout");
            Thread.sleep(500);
        }
        return TimeUnit.NANOSECONDS.toMillis(System.nanoTime() - start);
    }

    static void checkIdle() throws Exception {
        long elapsed = waitForIdle();
        if (elapsed < 59000 || elapsed > 75000) throw new AssertionError("idle time " + elapsed);
        System.out.println("IDLE_OK " + elapsed);
    }

    public static void main(String[] args) throws Exception {
        if ("1".equals(System.getenv("WINAPK_SR_STORE"))) {
            if (GmsTokenService.IDLE_MS != 300000) throw new AssertionError("store timeout");
            System.out.println("STORE_OK");
            return;
        }
        if (GmsTokenService.IDLE_MS != 60000) throw new AssertionError("desktop timeout");
        if (published()) throw new AssertionError("slot already occupied");
        try {
            request();
            Thread.sleep(15000);
            if (!published()) throw new AssertionError("premature exit");
            request();
            checkIdle();
            request();
            checkIdle();
        } finally {
            if (published()) waitForIdle();
        }
    }
}
