package com.winapk.aospapp;

import android.content.pm.ActivityInfo;
import android.os.Binder;
import android.os.IBinder;
import android.os.IInterface;
import android.os.Parcel;
import android.os.RemoteException;
import java.io.FileDescriptor;

// ActivityThread skips local relaunches for a concrete Binder (embedded activity).
// Win.apk runs the task manager in-process. Give the Passport screen a distinct
// IBinder handle so its own recreate() completes, as with a system-server token.
final class PassportActivityToken implements IBinder {
    static IBinder create(ActivityInfo info) {
        return "ru.yandex.smartreserve".equals(info.packageName)
                && "com.yandex.passport.internal.ui.bouncer.BouncerActivity".equals(info.name)
                ? new PassportActivityToken() : new Binder();
    }

    private final IBinder local = new Binder();
    public String getInterfaceDescriptor() throws RemoteException { return local.getInterfaceDescriptor(); }
    public boolean pingBinder() { return local.pingBinder(); }
    public boolean isBinderAlive() { return local.isBinderAlive(); }
    public IInterface queryLocalInterface(String name) { return local.queryLocalInterface(name); }
    public void dump(FileDescriptor fd, String[] args) throws RemoteException { local.dump(fd, args); }
    public void dumpAsync(FileDescriptor fd, String[] args) throws RemoteException { local.dumpAsync(fd, args); }
    public boolean transact(int code, Parcel data, Parcel reply, int flags) throws RemoteException {
        return local.transact(code, data, reply, flags);
    }
    public void linkToDeath(DeathRecipient recipient, int flags) throws RemoteException {
        local.linkToDeath(recipient, flags);
    }
    public boolean unlinkToDeath(DeathRecipient recipient, int flags) {
        return local.unlinkToDeath(recipient, flags);
    }
}
