// Private VM lab only. The APK stays on the test medium, outside the executable.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using R=Trial110;

internal sealed partial class Desktop {
    const string VmPackage="ru.yandex.smartreserve";
    const string VmFile="app-release-2.16.2-73.apk";
    const string VmMissing="Поместите APK версии 2.16.2 рядом с EXE и повторите запуск.";
    const string VmInvalid="Проверьте тестовый диск и повторите запуск.";

    [Serializable] sealed class VmRegistry {
        public int schema=2;
        public VmEntry[] apps;
    }
    [Serializable] sealed class VmEntry {
        public string package=VmPackage, dirName=VmPackage, label, apkPath, bundlePath;
        public string state="installed", versionName="2.16.2", installedAt, updatedAt;
        public int versionCode=2000073;
    }

    static void VmWriteOnce(string path,byte[] bytes) {
        if(File.Exists(path)) {
            if(new FileInfo(R.Safe(path)).Length!=bytes.Length || !File.ReadAllBytes(path).SequenceEqual(bytes))
                throw new InvalidDataException(VmInvalid);
            return;
        }
        string tmp=Path.Combine(Path.GetDirectoryName(path),Guid.NewGuid().ToString("N")+".tmp");
        using(var stream=File.Open(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            stream.Write(bytes,0,bytes.Length);
        File.Move(tmp,path);
    }

    void PrepareVm216() {
        string store=R.Safe(R.Profile);
        string pending=Path.Combine(store,"vm216.pending");
        if(store!=SharedProbe.Store || (!File.Exists(pending) && Directory.EnumerateFileSystemEntries(store).Any()))
            throw new InvalidDataException("Сохраните данные стенда. Начальная установка уже существует.");
        string source=Path.Combine(Path.GetDirectoryName(PackagePath),VmFile);
        if(!File.Exists(source)) throw new InvalidDataException(VmMissing);
        LaunchStage("Готовим тестовую версию 2.16.2…","Установка выполняется один раз",-1);
        string library=Path.Combine(store,"library");
        string apk=Path.Combine(library,VmPackage+".apk");
        using(var input=File.OpenRead(R.Safe(source))) {
            // This exact file was verified against the RuStore signing certificate.
            if(input.Length!=52585589 || R.Hash(source)!=R.Local216Hash) throw new InvalidDataException(VmInvalid);
            VmWriteOnce(pending,Encoding.ASCII.GetBytes(R.Local216Hash));
            Directory.CreateDirectory(library);
            R.Safe(library);
            if(!File.Exists(apk)) {
                string tmp=Path.Combine(library,Guid.NewGuid().ToString("N")+".tmp");
                using(var dest=File.Open(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) input.CopyTo(dest);
                if(R.Hash(tmp)!=R.Local216Hash) throw new InvalidDataException(VmInvalid);
                File.Move(tmp,apk);
            }
        }
        stop.Token.ThrowIfCancellationRequested();
        using(var held=File.OpenRead(R.Safe(apk))) {
            if(R.Hash(apk)!=R.Local216Hash) throw new InvalidDataException(VmInvalid);
            var start=R.Launch(apk);
            start.Arguments+=" --install-only";
            using(var job=StoreJob.Start(start)) {
                var clock=Stopwatch.StartNew();
                while(!job.Child.WaitForExit(200)) {
                    stop.Token.ThrowIfCancellationRequested();
                    if(clock.Elapsed.TotalMinutes>=15) throw new InvalidDataException("Подготовка затянулась. Повторите запуск.");
                }
                if(job.Child.ExitCode!=0) throw new InvalidDataException(VmInvalid);
            }
        }
        string app=Path.Combine(store,"apps",VmPackage);
        string meta=R.Safe(Path.Combine(app,"package.txt")),label=R.Safe(Path.Combine(app,"label.txt"));
        if(new FileInfo(meta).Length>4096 || new FileInfo(label).Length>4096 ||
           !File.ReadLines(meta).Take(3).SequenceEqual(new[]{VmPackage,"2000073","2.16.2"}))
            throw new InvalidDataException(VmInvalid);
        VmWriteOnce(Path.ChangeExtension(apk,".package"),File.ReadAllBytes(meta));
        VmWriteOnce(Path.ChangeExtension(apk,".label"),File.ReadAllBytes(label));
        string stamp=File.GetLastWriteTimeUtc(apk).ToString("yyyy-MM-ddTHH:mm:ssZ",System.Globalization.CultureInfo.InvariantCulture);
        var row=new VmEntry {label=File.ReadAllText(label).Trim(),apkPath=apk,bundlePath=apk,installedAt=stamp,updatedAt=stamp};
        using(var data=new MemoryStream()) {
            new DataContractJsonSerializer(typeof(VmRegistry)).WriteObject(data,new VmRegistry {apps=new[]{row}});
            VmWriteOnce(Path.Combine(store,"installed_apps.json"),data.ToArray());
        }
        VmWriteOnce(Path.Combine(store,"installer-of-record.properties"),Encoding.ASCII.GetBytes("# Local test 2.16.2\n"));
        SharedProbe.Verify(true);
        File.Delete(R.Safe(pending));
    }
}
