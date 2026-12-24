// Lab-only integrity check for one verified RuStore installation.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

partial class SharedProbe {
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file,[Out] uint[] info);

    static string Digest(FileStream input) {
        input.Position=0;
        using(var sha=SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(input)).Replace("-","");
    }

    static FileStream OpenJar(string path) {
        Safe(path);
        var input=File.OpenRead(path);
        var info=new uint[13];
        if(!GetFileInformationByHandle(input.SafeFileHandle,info) || info[10]!=1) {
            input.Dispose();
            throw new InvalidDataException("Expected a private converter output");
        }
        return input;
    }

    // Only a successful Desktop installer transaction can establish new hashes.
    // Missing or invalid evidence must never be regenerated from the files at startup.
    static void CheckCode(List<FileStream> held,string source,string jar,bool installed) {
        string record=Path.Combine(Lab,"code.v1");
        var hashes=new StringBuilder();
        foreach(var input in held)
            hashes.Append(Path.GetFileName(input.Name)).Append('=').Append(Digest(input)).Append('\n');
        string prefix=hashes.ToString();
        if(installed) {
            var input=OpenJar(jar);
            held.Add(input);
            if(input.Length==0) throw new InvalidDataException();
            byte[] data=ProtectedData.Protect(Encoding.UTF8.GetBytes(prefix+Digest(input)),null,
                                             DataProtectionScope.CurrentUser);
            string tmp=Path.Combine(Lab,Guid.NewGuid().ToString("N")+".tmp");
            using(var file=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                file.Write(data,0,data.Length);
                file.Flush(true);
            }
            if(File.Exists(record)) {
                Safe(record);
                File.Replace(tmp,record,null);
            } else File.Move(tmp,record);
            return;
        }
        Safe(record);
        using(var proof=File.OpenRead(record)) {
            if(proof.Length==0 || proof.Length>65536) throw new InvalidDataException();
            string content=Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(record),
                                                   null,DataProtectionScope.CurrentUser));
            if(content.Length!=prefix.Length+64 || !content.StartsWith(prefix,StringComparison.Ordinal))
                throw new InvalidDataException("Store files changed");
            string expected=content.Substring(prefix.Length);
            if(File.Exists(jar)) {
                var input=OpenJar(jar);
                held.Add(input);
                if(Digest(input)==expected) return;
                input.Dispose();
            }
            Rebuild(source,jar,expected,held);
            Console.WriteLine("Recovered shared DEX");
        }
    }

    static string Quote(string path) {return "\""+path+"\"";}

    static void Rebuild(string source,string jar,string expected,List<FileStream> held) {
        string parent=Path.GetDirectoryName(jar);
        Safe(parent);
        string dir=Directory.CreateDirectory(Path.Combine(Lab,"repair-"+Guid.NewGuid().ToString("N"))).FullName;
        Safe(dir);
        string output=Path.Combine(dir,"classes.jar.tmp");
        string backup=Path.Combine(dir,"replaced.bin");
        try {
            ConvertDex(source,dir,output);
            using(var candidate=OpenJar(output))
                if(Digest(candidate)!=expected) throw new InvalidDataException("Unexpected DEX output");
            Safe(parent);
            if(File.Exists(jar)) {
                Safe(jar);
                File.Replace(output,jar,backup);
            } else File.Move(output,jar);
            var result=OpenJar(jar);
            held.Add(result);
            if(Digest(result)!=expected) throw new InvalidDataException();
            if(File.Exists(backup)) File.Delete((string)Safe(backup));
        } finally {
            // A failed replacement may have saved the original. Keep it for inspection.
            Safe(dir);
            foreach(string file in new[]{output,output+".tmp",output+".parsed"})
                if(File.Exists(file)) File.Delete((string)Safe(file));
            if(!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        }
    }

    static void ConvertDex(string source,string dir,string output) {
        // Match runtime_main.cpp's convert_dex with the verified bundled converter.
        var start=LaunchConverter(source);
        string engine=Path.Combine(start.WorkingDirectory,"Win.apk");
        string lib=Path.Combine(engine,"lib");
        string hierarchy=String.Join(";",new[]{"aosp-app","aosp-views","aosp-resources",
            "aosp-graphics","android-framework"}.Select(name=>Path.Combine(lib,name+".jar")));
        start.WorkingDirectory=dir;
        start.EnvironmentVariables["LOCALAPPDATA"]=dir;
        start.EnvironmentVariables["WEBVIEW2_USER_DATA_FOLDER"]=Path.Combine(dir,"web");
        start.Arguments="--java-main --jdk "+Quote(Path.Combine(engine,"jre"))+
            " --cp "+Quote(Path.Combine(lib,"macapk-loader.jar"))+
            " --max-heap-mb 1024 --jvm-option -XX:TieredStopAtLevel=1"+
#if (SR_API && !SR_API_VM216) || SR_SHARED_STORE
            " --jvm-option -Xms32m --jvm-option -XX:+UseSerialGC"+
#endif
            " com.macapk.dex.Main --classpath "+
            Quote(hierarchy)+" "+Quote(source)+" "+Quote(output);
        using(var job=StoreJob.Start(start)) {
            if(!job.Child.WaitForExit(150000)) throw new TimeoutException();
            if(job.Child.ExitCode!=0) throw new InvalidDataException("DEX conversion failed");
        }
    }
    static void WithCode(bool installed,Action<string> run,List<FileStream> retain=null) {
        var app=LocalApp(Store);
        if(app==null || Path.GetFileName(app)!=Package+".apk") throw new InvalidDataException();
        string area=Path.Combine(Store,@"android\data\app");
        string marker=Path.Combine(area,"."+Package+".installed");
        string jar=Path.Combine(Store,"apps",Package,"classes.jar");
        string stamp=Path.Combine(Path.GetDirectoryName(jar),".macapk-dex-stamp");
        var held=new System.Collections.Generic.List<FileStream>();
        Action<string> hold=delegate(string path) {
            Safe(path);
            var stream=File.OpenRead(path);
            held.Add(stream);
            if(stream.Length==0) throw new InvalidDataException();
        };
        try {
            hold(Path.Combine(Store,"installed_apps.json"));
            hold(Path.Combine(Store,"installer-of-record.properties"));
            hold(app);
            if(LocalApp(Store)!=app) throw new InvalidDataException();
            hold(marker);
            string dir=Path.Combine(area,@"~~m4c4pk0Zx9AbC1dEfGhIjw==",Package+"-Qm4c4pk0Zx9AbC1dEfGh8Q==");
            string expected=Path.Combine(dir,"base.apk");
            if(new FileInfo(marker).Length>4096 || File.ReadAllText(marker)!=expected)
                throw new InvalidDataException();
            hold(expected);
            hold(stamp);
            string libs=Path.Combine(dir,@"lib\x86_64");
            Safe(libs);
            string[] files=Directory.GetFiles(libs,"*.so");
            if(files.Length==0 || files.Length>128) throw new InvalidDataException();
            Array.Sort(files,StringComparer.Ordinal);
            foreach(string lib in files) hold(lib);
#if !SR_API
            CheckCode(held,expected,jar,installed);
#endif
            hold(Path.ChangeExtension(app,".package"));
            hold(Path.ChangeExtension(app,".label"));
#if SR_API
            CheckCode(held,expected,jar,installed);
#endif
            if(LocalApp(Store)!=app) throw new InvalidDataException();
            run(app);
            if(retain!=null) {retain.AddRange(held);held.Clear();}
        } finally {foreach(var stream in held) stream.Dispose();}
    }
}
