package com.macapk.loader;

import java.io.File;
import java.nio.file.Files;
import java.util.Map;
import org.json.JSONObject;

// Read-only probe: the installer record and special-access identity have different roots.
public final class SharedAccessTest {
    // Exercise the packaged receiver's permission check without starting MCS or a listener.
    private static void events(String pkg) throws Exception {
        var deliver = com.macapk.gms.PushProbe.class.getDeclaredMethod("deliver", String.class, Map.class);
        deliver.setAccessible(true);
        deliver.invoke(null, "other.app", Map.of("title", "Иное"));
        deliver.invoke(null, pkg, Map.of("title", "Пришла новая онлайн бронь"));
        deliver.invoke(null, pkg, Map.of("title", "Онлайн-бронь отменена"));
    }

    public static void main(String[] args) throws Exception {
        String pkg = "ru.yandex.smartreserve";
        File data = new File(args[0]).getCanonicalFile();
        boolean decision = args[1].equals("granted") || args[1].equals("denied");
        boolean owner = decision || args[1].equals("owner");
        if (!SpecialAccessStore.registryFile().getCanonicalFile().equals(new File(data, "installed_apps.json"))
                || !SpecialAccessStore.storeFile().getCanonicalFile().equals(new File(data, "appops/app-ops.json"))
                || !new File(System.getenv("MACAPK_PM_REGISTRY_FILE")).isFile()
                || !"ru.vk.store".equals(InstallerOfRecord.get(pkg))) {
            throw new AssertionError("Unexpected data or package root");
        }
        String[] identity = SpecialAccessStore.identityFor(pkg);
        if ((identity != null) != owner) throw new AssertionError("Recheck special access identity");
        if (decision) {
            File file = SpecialAccessStore.storeFile();
            if (file.length() > 1048576) throw new AssertionError("Unexpected permission file");
            JSONObject entry = new JSONObject(Files.readString(file.toPath())).getJSONObject("apps")
                    .getJSONObject(SpecialAccessStore.storeKey(pkg, identity[2]));
            if (SpecialAccessStore.verifyEntry(entry, pkg, identity[2], SpecialAccessStore.loadPublicKey()) != null
                    || !args[1].equals(entry.getJSONObject("perms").getString("android.permission.POST_NOTIFICATIONS"))
                    || SpecialAccessStore.probeNotificationsAllowed() != args[1].equals("granted"))
                throw new AssertionError("Notification decision was not verified");
            if (args.length == 3 && args[2].equals("listen")) {
                while (System.in.read() == 'E') events(pkg);
            } else events(pkg);
            System.out.println("SIGNED_" + args[1]);
            return;
        }
        if (!owner && SpecialAccessStore.locationGranted(SpecialAccessStore.PERM_ACCESS_FINE_LOCATION))
            throw new AssertionError("Unexpected location grant");
        System.out.println(owner ? "OWNER_OK" : "NO_LOCAL_IDENTITY");
    }
}
