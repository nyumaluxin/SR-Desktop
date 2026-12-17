import android.app.Notification;
import android.app.NotificationManager;
import android.os.Bundle;

public final class PushControl {
    public static void main(String[] args) throws InterruptedException {
        com.macapk.loader.NativeLog.w("SR110", "FCM_NEW");
        NotificationManager manager = new NotificationManager();
        Notification n = new Notification();
        n.extras = new Bundle();
        n.extras.putCharSequence(Notification.EXTRA_TITLE, "Пришла новая онлайн бронь");
        manager.notify(1, n);
        n.extras.putCharSequence(Notification.EXTRA_TITLE, "Онлайн-бронь отменена");
        manager.notify(2, n);
        n.priority = Notification.PRIORITY_LOW;
        manager.notify(3, n);
        Thread.sleep(500);
        com.macapk.loader.NativeLog.w("SR110", "FCM_OTHER");
    }
}
