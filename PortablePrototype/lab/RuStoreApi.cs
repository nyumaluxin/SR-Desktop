using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using R=Trial110;

// Pilot only. Neither the transport nor the verifier starts an Android activity.
internal sealed class RuStoreApi : IDisposable {
    internal const string Origin="# Downloaded via RuStore API, installed locally\n";
    internal const string Fixture="# Local test 2.16.2\n";
    const string Package="ru.yandex.smartreserve";
    const string Signer="aca405ded8b25cb2e8c6da69425d2b4307d087c1276fc06ad5942731ccc51dba";
    const int Max=256*1024*1024;
    const string Invalid="Не удалось проверить пакет RuStore. Повторите позже.";
    const string Changed="Версия в RuStore изменилась. Проверьте обновление ещё раз.";
    internal sealed class Unavailable : IOException { internal Unavailable():base(Network) {} }
    const string Network="Нет ответа RuStore. Проверьте сеть и повторите.";
    static string Store {get{return SharedProbe.Store;}}
    static string Pending {get{return Path.Combine(R.BaseHome,"api.pending");}}
    static string Proof {get{return Path.Combine(R.BaseHome,"code.v1");}}
    readonly CancellationToken token;
    readonly Action<string,string,int> stage;
    readonly string temp=Path.Combine(R.BaseHome,"download-"+Guid.NewGuid().ToString("N"));
    FileStream held;
    StoreVersion version;
    internal RuStoreApi(CancellationToken cancel,Action<string,string,int> report) {
        token=cancel; stage=report;
    }
    public void Dispose() {
        if(held!=null) held.Dispose();
        Cleanup(temp);
    }

    [DataContract] sealed class Response {
        [DataMember] public string code {get;set;}
        [DataMember] public Body body {get;set;}
    }
    [DataContract] sealed class Body {
        [DataMember] public int appId {get;set;}
        [DataMember] public int versionCode {get;set;}
        [DataMember] public string packageName {get;set;}
        [DataMember] public string versionName {get;set;}
        [DataMember] public string apkUrl {get;set;}
        [DataMember] public long fileSize {get;set;}
        internal StoreVersion Version {get{return new StoreVersion(versionCode,versionName);}}
    }
    static Body Parse(byte[] data,bool info) {
        try {
            using(var stream=new MemoryStream(data)) {
                var result=(Response)new DataContractJsonSerializer(typeof(Response)).ReadObject(stream);
                var b=result==null?null:result.body;
                if(result!=null && result.code=="OK" && b!=null && b.appId==2063712358 && b.versionCode>0 &&
                   (info ? b.packageName==Package && b.fileSize>0 && b.fileSize<=Max &&
                     Regex.IsMatch(b.versionName??"",@"\A[0-9]{1,6}(?:\.[0-9]{1,6}){1,3}\z") :
                     Regex.IsMatch(b.apkUrl??"",@"\Ahttps://static-m\.rustore\.ru(:443)?/[!-~]{1,8100}\z") &&
                     b.apkUrl.IndexOfAny(new[]{'#','\\'})<0)) return b;
            }
        } catch(SerializationException) {throw new InvalidDataException(Invalid);}
        throw new InvalidDataException(Invalid);
    }
    static void Copy(Stream from,Stream to,long limit,bool exact,CancellationToken cancel,Action<int> progress) {
        byte[] bytes=new byte[65536];
        long total=0;
        int n,last=-1;
        while((n=from.Read(bytes,0,bytes.Length))>0) {
            cancel.ThrowIfCancellationRequested();
            total+=n;
            if(total>limit) throw new InvalidDataException(Invalid);
            to.Write(bytes,0,n);
            int pct=(int)(100*total/limit);
            if(progress!=null && last!=pct) progress(last=pct);
        }
        if(exact && total!=limit) throw new InvalidDataException(Invalid);
    }
    static void Run(string mode,string input,Stream output,long limit,CancellationToken cancel,Action<int> progress=null) {
        bool verify=mode=="verify";
        var start=R.StartFor(SharedProbe.Owner,input??"api");
        cancel.ThrowIfCancellationRequested();
        if(verify) {
            // ApkCheck creates verifier caches even in read-only mode.
#if !SR_API_VM216
            // This short-lived JVM verifies the APK while the restaurant is
            // still open. Keep the engine's full heap ceiling for large APKs.
            start.EnvironmentVariables["MACAPK_JVM_OPTS"]="-Xms16m";
#endif
            var scratch=Path.Combine(R.BaseHome,"verify-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            start.EnvironmentVariables["LOCALAPPDATA"]=R.Safe(scratch);
            start.Arguments="--data \""+Path.Combine(scratch,"Win.apk")+"\" --verify-apk \""+input+"\"";
        }
        else {
            start.FileName=Path.Combine(R.Root,@"Win.apk\jre\bin\java.exe");
            // Restrict DNS simulation to the transport JVM on an isolated test stand.
            bool offline=!String.IsNullOrEmpty(Environment.GetEnvironmentVariable("SR_API_TEST_ID")) &&
                Environment.GetEnvironmentVariable("SR_API_TEST_OFFLINE")=="1";
            start.Arguments=(offline?"-Djdk.net.hosts.file=NUL ":"")+@"-Xms8m -Xmx64m -XX:+UseSerialGC -XX:TieredStopAtLevel=1 -Djavax.net.ssl.trustStore=rustore.jks -Djavax.net.ssl.trustStoreType=JKS "+
                @"-Djavax.net.ssl.trustStorePassword=changeit -cp Win.apk\lib\macapk-loader.jar RuStoreTransport "+mode;
        }
        start.RedirectStandardInput=mode=="file";
        start.RedirectStandardOutput=true;
        try {
        using(var proc=Process.Start(start))
        using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel)) {
            timeout.CancelAfter(mode=="file"?300000:verify?90000:30000);
            Action end=delegate {
                try {if(!proc.HasExited) proc.Kill();}
                catch(InvalidOperationException) {DesktopLog.Event("api child exited");}
                catch(System.ComponentModel.Win32Exception ex) {DesktopLog.Fault("api stop",ex);}
            };
            using(timeout.Token.Register(end)) {
                try {
                    if(mode=="file") {
                        var raw=Encoding.UTF8.GetBytes(input);
                        using(var sink=proc.StandardInput.BaseStream) sink.Write(raw,0,raw.Length);
                    }
                    Copy(proc.StandardOutput.BaseStream,output,limit,false,cancel,progress);
                    // ApkCheck returns 4 for a verified non-Google certificate.
                    if(!proc.WaitForExit(5000) || timeout.IsCancellationRequested || proc.ExitCode!=(verify?4:0))
                    {
                        if(verify) throw new InvalidDataException(Invalid);
                        throw new Unavailable();
                    }
                    if(mode=="file" && output.Position!=limit) throw new InvalidDataException(Invalid);
                } finally {end();cancel.ThrowIfCancellationRequested();}
            }
        }
        } finally {
            if(verify) Cleanup(start.EnvironmentVariables["LOCALAPPDATA"]);
        }
    }
    static Body Request(string mode,CancellationToken cancel) {
        using(var bytes=new MemoryStream()) {
            Run(mode,null,bytes,2*1024*1024,cancel);
            return Parse(bytes.ToArray(),mode=="info");
        }
    }
    internal static StoreVersion Fetch(CancellationToken cancel) {return Request("info",cancel).Version;}
    static void CheckFacts(string facts,StoreVersion v) {
        var lines=facts.Split('\n').Select(x=>x.TrimEnd('\r')).ToArray();
        Action<string,string> field=delegate(string name,string value) {
            var matches=lines.Where(x=>x.StartsWith(name+"\t",StringComparison.Ordinal)).ToArray();
            if(matches.Length!=1 || matches[0]!=name+"\t"+value) throw new InvalidDataException(Invalid);
        };
        field("VERIFIED","1"); field("PACKAGE",Package);
        field("VERSIONCODE",v.Code.ToString(System.Globalization.CultureInfo.InvariantCulture));
        field("VERSIONNAME",v.Name); field("SIGNER",Signer);
    }
    void Verify(string path,StoreVersion v) {
        using(var bytes=new MemoryStream()) {
            Run("verify",path,bytes,1024*1024,token);
            CheckFacts(Encoding.UTF8.GetString(bytes.ToArray()),v);
        }
    }
    static void Space(long size) {
        if(new DriveInfo(Path.GetPathRoot(R.BaseHome)).AvailableFreeSpace<size+2L*Max+1024L*1024*1024)
            throw new InvalidDataException("Освободите 2 ГБ на системном диске и повторите.");
    }
    void Extract(string file,string target) {
        using(var stream=File.OpenRead(R.Safe(file)))
        using(var zip=new ZipArchive(stream,ZipArchiveMode.Read)) {
            var nested=zip.Entries.Where(e=>e.FullName.EndsWith(".apk",StringComparison.OrdinalIgnoreCase)).ToArray();
            if(zip.GetEntry("AndroidManifest.xml")!=null && nested.Length==0) {
                stream.Position=0;
                using(var dest=File.Open(target,FileMode.CreateNew)) Copy(stream,dest,stream.Length,true,token,null);
                return;
            }
            if(nested.Length!=1 || zip.Entries.Any(e=>e!=nested[0] && e.FullName!="assets/dexopt/baseline.prof" &&
                e.FullName!="assets/dexopt/baseline.profm") || nested[0].Length<=0 || nested[0].Length>Max)
                throw new InvalidDataException(Invalid);
            using(var source=nested[0].Open())
            using(var dest=File.Open(target,FileMode.CreateNew)) Copy(source,dest,nested[0].Length,true,token,null);
        }
    }
    internal void Download(StoreVersion offered) {
        stage("Проверяем версию в RuStore…","",-1);
        var elapsed=Stopwatch.StartNew();
        var data=Request("info",token);
        version=data.Version;
        if(offered!=null && !offered.Matches(version)) throw new InvalidDataException(Changed);
        Space(data.fileSize);
        var link=Request(offered==null?"first":"update",token);
        if(link.versionCode!=version.Code) throw new InvalidDataException(Changed);
        Directory.CreateDirectory(temp);
        string file=Path.Combine(R.Safe(temp),"download.zip"), apk=Path.Combine(temp,"app.apk");
        using(var dest=File.Open(file,FileMode.CreateNew))
            Run("file",link.apkUrl,dest,data.fileSize,token,p=>stage("Скачиваем СмартРезерв "+version.Name+"…",p+" %",p));
        DesktopLog.Event("api downloaded ms="+elapsed.ElapsedMilliseconds);
        stage("Проверяем подпись приложения…","",-1);
        Extract(file,apk);
        held=File.OpenRead(R.Safe(apk));
        Verify(apk,version);
        DesktopLog.Event("api verified code="+version.Code+" ms="+elapsed.ElapsedMilliseconds);
#if !SR_API_VM216
        if(offered==null) PrepareFramework();
#endif
    }

#if !SR_API_VM216
    // Let Win.apk compute the normal archive key and validate its own cache.
    // Finish the dump before DEX conversion, while cancellation is still safe.
    void PrepareFramework() {
        token.ThrowIfCancellationRequested();
        stage("Готовим первый запуск…","",-1);
        var start=R.StartFor(SharedProbe.Owner,"framework");
        R.ConfigureFramework(start);
        // Win.apk creates android/ and logs/ even in prepare mode. Keep the
        // installer home empty until the transaction takes ownership of it.
        start.EnvironmentVariables["LOCALAPPDATA"]=R.Safe(temp);
        start.Arguments="--data \""+Path.Combine(temp,"Win.apk")+"\" --cds-prepare";
        var elapsed=Stopwatch.StartNew();
        using(var job=StoreJob.Start(start)) {
            while(!job.Child.WaitForExit(250)) {
                token.ThrowIfCancellationRequested();
                if(elapsed.Elapsed.TotalMinutes>=6)
                    throw new InvalidDataException("Не удалось подготовить первый запуск вовремя. Повторите установку.");
            }
            token.ThrowIfCancellationRequested();
            // The archive is optional. The normal installer handles a cache miss.
            DesktopLog.Event("framework prepare exit="+job.Child.ExitCode+" ms="+elapsed.ElapsedMilliseconds);
        }
    }
#endif

    internal static bool DisposableFolder(string name) {
        return System.Text.RegularExpressions.Regex.IsMatch(name,@"\A(?:download|verify|stage|retired|unfinished-store)-[a-f0-9]{32}\z");
    }
    internal static void Sweep(CancellationToken cancel) {
        var elapsed=Stopwatch.StartNew();
        try {
            foreach(var dir in Directory.EnumerateDirectories(R.Safe(R.BaseHome))) {
                if(cancel.IsCancellationRequested || elapsed.ElapsedMilliseconds>1500) break;
                if(!DisposableFolder(Path.GetFileName(dir))) continue;
                if(Directory.GetLastWriteTimeUtc(R.Safe(dir))<DateTime.UtcNow.AddDays(-2))
                    Cleanup(dir);
            }
        } catch(IOException ex) {DesktopLog.Fault("cache enumeration",ex);}
          catch(UnauthorizedAccessException ex) {DesktopLog.Fault("cache access",ex);}
          catch(InvalidDataException ex) {DesktopLog.Fault("cache path",ex);}
    }
    static void Cleanup(string dir) {
        try {if(Directory.Exists(dir)) RemoveTree(dir);}
        catch(InvalidDataException ex) {DesktopLog.Fault("api cleanup",ex);}
        catch(IOException ex) {DesktopLog.Fault("api cleanup",ex);}
        catch(UnauthorizedAccessException ex) {DesktopLog.Fault("api cleanup",ex);}
    }
    static void RemoveTree(string dir,int depth=0) {
        if(depth>48) throw new InvalidDataException(Invalid);
        foreach(var child in Directory.GetFileSystemEntries(R.Safe(dir))) {
            if(Directory.Exists(child)) RemoveTree(child,depth+1);
            else ProfileBook.DeleteRegularFile(child);
        }
        Directory.Delete(R.Safe(dir));
    }
    // Move only the dedicated installer directory. Restaurant homes never move.
    // Until the final rename, "old" is authoritative, including after a crash.
    static void Retire() {
        string done=Path.Combine(R.BaseHome,"retired-"+Guid.NewGuid().ToString("N"));
        Directory.Move(R.Safe(Pending),done);
        Cleanup(done);
    }
    internal static void Recover() {
        if(!Directory.Exists(Pending)) return;
        string old=Path.Combine(R.Safe(Pending),"old"), saved=Path.Combine(Pending,"proof");
        if(Directory.Exists(old)) {
            R.Safe(old);
            if(Directory.Exists(Store)) {
                string discard=Path.Combine(Pending,Guid.NewGuid().ToString("N"));
                Directory.Move(R.Safe(Store),discard);
            }
            if(File.Exists(Proof)) File.Delete(R.Safe(Proof));
            if(File.Exists(saved)) File.Copy(R.Safe(saved),Proof);
            Directory.Move(old,Store);
            DesktopLog.Event("api restored");
        }
        Retire();
    }
    static string ManualPending {get{return Path.Combine(R.BaseHome,"store.pending");}}
    // Written only after checking that the installer home is empty.
    internal void InstallFromStore(Action install) {
        if(Existing()) throw new InvalidDataException(Changed);
        using(File.Open(ManualPending,FileMode.CreateNew)) {}
        VerifyStoreInstall(install,null);
        File.Delete(R.Safe(ManualPending));
    }
    void VerifyStoreInstall(Action install,StoreVersion previous) {
        token.ThrowIfCancellationRequested();
        install();
        token.ThrowIfCancellationRequested();
        var apk=Desktop.LocalApp(Store);
        if(apk==null) throw new InvalidDataException(Invalid);
        using(File.OpenRead(R.Safe(apk))) {
            var actual=StoreVersion.Read(Store);
            Verify(apk,actual);
            if(previous!=null && !actual.Needed(previous))
                throw new InvalidDataException("В RuStore нет более новой версии. Сохранена версия "+previous.Name+".");
            token.ThrowIfCancellationRequested();
            SharedProbe.Verify(true);
        }
    }
    internal static bool Existing() {
        Recover();
        if(File.Exists(ManualPending)) {
            R.Safe(ManualPending);
            if(!File.Exists(Proof) && Directory.Exists(Store)) {
                Directory.Move(R.Safe(Store),Path.Combine(R.BaseHome,"unfinished-store-"+Guid.NewGuid().ToString("N")));
                Directory.CreateDirectory(Store);
            }
            File.Delete(ManualPending);
        }
        if(!File.Exists(Proof) && !Directory.EnumerateFileSystemEntries(R.Safe(Store)).Any()) return false;
        if(!File.Exists(Proof) || Desktop.LocalApp(Store)==null)
            throw new InvalidDataException("Повреждена установка. Сохраните данные и обратитесь в поддержку.");
        SharedProbe.Verify(false);
        return true;
    }
#if SR_API_VM216
    // Only on a clean private VM. The APK remains outside the executable.
    internal void PrepareFixture(string exe) {
        string path=Path.Combine(Path.GetDirectoryName(exe),"app-release-2.16.2-73.apk");
        if(!File.Exists(path)) throw new InvalidDataException("Поместите APK 2.16.2 рядом с EXE и повторите запуск.");
        stage("Проверяем СмартРезерв 2.16.2…","Тестовая установка для ВМ",-1);
        using(var source=File.OpenRead(R.Safe(path))) {
            if(source.Length!=52585589 || R.Hash(path)!=R.Local216Hash)
                throw new InvalidDataException("Нужен оригинальный APK 2.16.2 с тестового диска.");
            version=new StoreVersion(2000073,"2.16.2");
            Verify(path,version);
            Replace(source,null,Fixture);
        }
    }
#endif
    internal void Commit(StoreVersion previous) {
        if(held==null || (previous!=null && !version.Needed(previous))) throw new InvalidDataException(Changed);
        Replace(held,previous,Origin);
    }
    internal void UpdateFromStore(Action install,StoreVersion previous) {
        if(previous==null) throw new ArgumentNullException("previous");
        Transaction(previous,delegate {
            Directory.CreateDirectory(Store);
            VerifyStoreInstall(install,previous);
        });
    }
    void Replace(FileStream source,StoreVersion previous,string origin) {
        Transaction(previous,delegate {
            Install(source,origin);
            if(!version.Matches(StoreVersion.Read(Store))) throw new InvalidDataException(Invalid);
            SharedProbe.Verify(true);
        });
        DesktopLog.Event("api installed code="+version.Code);
    }
    void Transaction(StoreVersion previous,Action write) {
        if(R.Profile!=Store || Directory.Exists(Pending)) throw new InvalidDataException(Invalid);
        if(previous==null) {
            if(Existing()) throw new InvalidDataException(Changed);
        } else {
            SharedProbe.Verify(false);
            if(!previous.Matches(StoreVersion.Read(Store))) throw new InvalidDataException(Changed);
            SharedProbe.BeforeUpdate();
        }
        Space(0);
        token.ThrowIfCancellationRequested();
        stage("Готовим СмартРезерв…","Дождитесь завершения установки",-1);
        var elapsed=Stopwatch.StartNew();
        Directory.CreateDirectory(Pending);
        try {
            if(previous!=null) File.Copy(R.Safe(Proof),Path.Combine(R.Safe(Pending),"proof"));
            Directory.Move(R.Safe(Store),Path.Combine(R.Safe(Pending),"old"));
            write();
            Retire();
        } catch {
            SharedProbe.ReleaseCode();
            Recover();
            throw;
        }
        DesktopLog.Event("installation committed ms="+elapsed.ElapsedMilliseconds);
    }

    [Serializable] sealed class Registry {
        public int schema=2;
        public Row[] apps;
    }
    [Serializable] sealed class Row {
        public string package=Package, dirName=Package, label, apkPath, bundlePath;
        public string state="installed", versionName, installedAt, updatedAt;
        public int versionCode;
    }
    void Install(FileStream source,string origin) {
        var library=Directory.CreateDirectory(Path.Combine(Store,"library"));
        string apk=Path.Combine(R.Safe(library.FullName),Package+".apk");
        source.Position=0;
        using(var dest=File.Open(apk,FileMode.CreateNew)) source.CopyTo(dest);
        using(var locked=File.OpenRead(R.Safe(apk))) {
            if(R.Hash(apk)!=R.Hash(source.Name)) throw new InvalidDataException(Invalid);
            var start=R.Launch(apk);
#if !SR_API_VM216
            R.ConfigureFramework(start);
#endif
            start.Arguments+=" --install-only";
            using(var job=StoreJob.Start(start)) {
                if(!job.Child.WaitForExit(900000) || job.Child.ExitCode!=0)
                    throw new InvalidDataException("Не удалось подготовить приложение. Повторите запуск.");
            }
            string app=Path.Combine(Store,"apps",Package);
            string meta=R.Safe(Path.Combine(app,"package.txt")), label=R.Safe(Path.Combine(app,"label.txt"));
            if(new FileInfo(meta).Length>4096 || new FileInfo(label).Length>4096 ||
               !File.ReadLines(meta).Take(3).SequenceEqual(new[]{Package,version.Code.ToString(),version.Name}))
                throw new InvalidDataException(Invalid);
            File.Copy(meta,Path.ChangeExtension(apk,".package"));
            File.Copy(label,Path.ChangeExtension(apk,".label"));
            string stamp=DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ",System.Globalization.CultureInfo.InvariantCulture);
            var row=new Row {label=File.ReadAllText(label).Trim(),apkPath=apk,bundlePath=apk,installedAt=stamp,
                updatedAt=stamp,versionCode=version.Code,versionName=version.Name};
            using(var data=File.Open(Path.Combine(Store,"installed_apps.json"),FileMode.CreateNew))
                new DataContractJsonSerializer(typeof(Registry)).WriteObject(data,new Registry {apps=new[]{row}});
            using(var record=File.Open(Path.Combine(Store,"installer-of-record.properties"),FileMode.CreateNew)) {
                byte[] bytes=Encoding.ASCII.GetBytes(origin);
                record.Write(bytes,0,bytes.Length);
            }
        }
    }
}
