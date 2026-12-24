using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using R=Trial110;

// Interactive P3 build only. The installer has its own home outside the restaurant list.
partial class SharedProbe {
    internal const string Owner="76f838a5663946ccb72915d186c6bcb2";
    const string Package="ru.yandex.smartreserve";
    static readonly string Lab=R.BaseHome;
    internal static readonly string Store=Path.Combine(ProfileBook.Folder(Lab,Owner),"Win.apk");
    internal static string Version {get;private set;}
    static string Safe(string path) {return R.Safe(path);}
    static string LocalApp(string path) {return Desktop.LocalApp(path);}
    static ProcessStartInfo LaunchConverter(string path) {return R.Launch(path);}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateHardLink(string name,string existing,IntPtr reserved);

    static readonly Dictionary<string,AccessLinks> links=new Dictionary<string,AccessLinks>();
    static readonly List<FileStream> heldCode=new List<FileStream>();
    internal static void Verify(bool installed) {
        if(heldCode.Count!=0 && !installed) return;
        if(links.Count!=0 || heldCode.Count!=0) throw new InvalidOperationException();
        WithCode(installed,delegate {
            Version=StoreVersion.Read(Store).Name;
        },heldCode);
    }
    internal static void ReleaseCode() {
        foreach(var file in heldCode) file.Dispose();
        heldCode.Clear();
    }
    internal static void BeforeUpdate() {
        if(links.Count!=0) throw new InvalidDataException("Закройте все профили и повторите обновление.");
        AccessLinks.RequireIdle(Store,LocalApp(Store));
        ReleaseCode();
    }
    internal static void Attach(Restaurant item,ProcessStartInfo start,bool receiver) {
        if(heldCode.Count==0 || item.Id==Owner || links.ContainsKey(item.Id))
            throw new InvalidOperationException();
        var env=start.EnvironmentVariables;
        string home=ProfileBook.Folder(Lab,item.Id);
        if(env["LOCALAPPDATA"]!=home) throw new InvalidDataException();
        env["MACAPK_PM_REGISTRY_FILE"]=Path.Combine(Store,"installed_apps.json");
        env["MACAPK_INSTALLER_RECORD_FILE"]=Path.Combine(Store,"installer-of-record.properties");
        if(!receiver) start.Arguments+=" --sr-shared-code";
        var access=new AccessLinks(Store);
        try {
            access.Attach(Path.Combine(home,"Win.apk"),receiver);
            links.Add(item.Id,access);
        } catch {access.Dispose();throw;}
    }
    internal static void Detach(Restaurant item) {
        AccessLinks access;
        if(links.TryGetValue(item.Id,out access)) {
            links.Remove(item.Id);
            access.Dispose();
        }
    }
}
