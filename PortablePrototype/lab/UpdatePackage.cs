using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

[assembly: AssemblyVersion("0.4.4.0")]
internal sealed class UpdatePackage {
#if SR_API
    internal const string Manifest="update-shared.signed", Channel="SR-Desktop-SharedApi-x64/1";
    const string MutexName=@"Local\SmartReserveDesktopApi-DesktopApi";
#else
    internal const string Manifest="update.signed", Channel="SR-Desktop-x64/1";
    const string MutexName=@"Local\SmartReserveDesktop110";
#endif
    internal const string FileName="SmartReserve.exe", StageName=".sr-update";
    internal static readonly Version Current=typeof(UpdatePackage).Assembly.GetName().Version;
    internal Version Version;
    internal string Tag, Digest;
    internal long Size;

    internal static UpdatePackage Parse(byte[] data) {
        if(data.Length>1024) throw new InvalidDataException();
        string text=Encoding.ASCII.GetString(data);
        var m=Regex.Match(text,@"\A"+Regex.Escape(Channel)+@" v([0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}) ([1-9][0-9]{0,8}) ([A-F0-9]{64}) ([A-Za-z0-9+/]{512})\z");
        if(!m.Success) throw new InvalidDataException();
        using(var key=new StreamReader(typeof(UpdatePackage).Assembly.GetManifestResourceStream("update-key")))
        using(var rsa=new RSACryptoServiceProvider(new CspParameters(24) {Flags=CspProviderFlags.CreateEphemeralKey})) {
            rsa.FromXmlString(key.ReadToEnd());
            if(!rsa.VerifyData(Encoding.ASCII.GetBytes(text.Substring(0,m.Groups[4].Index-1)),
                "SHA256",Convert.FromBase64String(m.Groups[4].Value))) throw new InvalidDataException();
        }
        var v=new Version(m.Groups[1].Value+".0");
        long size=long.Parse(m.Groups[2].Value,CultureInfo.InvariantCulture);
        if(size>536870912 || v.ToString(3)!=m.Groups[1].Value) throw new InvalidDataException();
        return new UpdatePackage {Version=v, Tag="v"+v.ToString(3), Size=size, Digest=m.Groups[3].Value};
    }
    internal static string Safe(string path) {
        if(!Path.IsPathRooted(path) || path.StartsWith(@"\\") || Path.GetFullPath(path)!=path)
            throw new InvalidDataException();
        for(string p=path;p!=null;p=Path.GetDirectoryName(p))
            if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0) throw new InvalidDataException();
        return path;
    }
    internal static void Verify(string path,long size,string digest) {
        using(var input=File.OpenRead(Safe(path)))
        using(var sha=SHA256.Create())
            if(input.Length!=size || BitConverter.ToString(sha.ComputeHash(input)).Replace("-","")!=digest)
                throw new InvalidDataException();
    }
    internal static void Clear(string path) {
        try { Safe(path); }
        catch(FileNotFoundException) {return;}
        File.Delete(path);
    }
    internal static string StagePath {
        get {
#if SR_API
            string home="DesktopApi";
            string id=Environment.GetEnvironmentVariable("SR_API_TEST_ID");
            if(!String.IsNullOrEmpty(id)) {
                if(!Regex.IsMatch(id,@"\A[a-f0-9]{8}\z")) throw new InvalidDataException();
                home+="-"+id;
            }
#else
            string home="Desktop";
#endif
            string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(Safe(Path.Combine(local,"SmartReserveLab",home)),StageName);
        }
    }
    internal static void Cleanup(bool running=false) {
        string folder=StagePath;
        try { Safe(folder); }
        catch(DirectoryNotFoundException) {return;}
        catch(FileNotFoundException) {return;}
        Clear(Path.Combine(folder,"download.tmp"));
        Clear(Path.Combine(folder,"update.signed"));
        // Windows holds the helper image open until process exit.
        if(running) return;
        Clear(Path.Combine(folder,"apply.exe"));
        if(Directory.GetFileSystemEntries(folder).Length==0) Directory.Delete(Safe(folder));
    }
    static void CheckTarget(string exe) {
        Safe(exe);
        if(!String.Equals(Path.GetFileName(exe),FileName,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
    }
    internal static string Stage(string exe) {
        CheckTarget(exe);
        Cleanup();
        string folder=StagePath;
        Directory.CreateDirectory(folder);
        return Safe(folder);
    }
#if UPDATE_HELPER
    static bool Compatible(FileVersionInfo info) {
        if(info.ProductName!="SR Desktop") return false;
#if SR_API
        return info.Comments=="SharedApi1";
#else
        // Older store builds did not include a channel marker.
        return info.Comments=="Store" || String.IsNullOrEmpty(info.Comments);
#endif
    }
    internal static void Install(string folder,string target) {
        Safe(folder);
        string manifest=Safe(Path.Combine(folder,"update.signed"));
        if(new FileInfo(manifest).Length>1024) throw new InvalidDataException();
        var package=Parse(File.ReadAllBytes(manifest));
        string source=Path.Combine(folder,"download.tmp");
        Verify(source,package.Size,package.Digest);
        CheckTarget(target);
        var info=FileVersionInfo.GetVersionInfo(target);
        var next=FileVersionInfo.GetVersionInfo(source);
        if(!Compatible(next) || next.FileVersion!=package.Version.ToString()) throw new InvalidDataException();
        if(!Compatible(info) || new Version(info.FileVersion)!=Current || package.Version<=Current)
            throw new InvalidDataException();
        string backup=Path.Combine(Path.GetDirectoryName(target),"SmartReserve.previous.exe");
        try {
            Safe(backup);
            if(!Compatible(FileVersionInfo.GetVersionInfo(backup))) throw new InvalidDataException();
        } catch(FileNotFoundException) { /* First update. */ }
        if(String.Equals(Path.GetPathRoot(source),Path.GetPathRoot(target),StringComparison.OrdinalIgnoreCase)) {
            File.Replace(Safe(source),Safe(target),backup);
            return;
        }
        // ReplaceFile requires both files to reside on the same volume.
        string temp=Path.Combine(Path.GetDirectoryName(target),Path.GetRandomFileName());
        using(var input=File.OpenRead(Safe(source))) {
            var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            try {
                using(output) input.CopyTo(output);
                Verify(temp,package.Size,package.Digest);
                File.Replace(Safe(temp),Safe(target),backup);
            } finally { Clear(temp); }
        }
    }
    static int Main(string[] args) {
        try {
            if(args.Length!=2 || int.Parse(args[0])<=0) return 2;
            string folder=Path.GetDirectoryName(Safe(Assembly.GetExecutingAssembly().Location));
            if(!String.Equals(folder,StagePath,StringComparison.OrdinalIgnoreCase)) return 2;
            string target=args[1];
            Process parent=null;
            try {parent=Process.GetProcessById(int.Parse(args[0]));}
            catch(ArgumentException) { /* Already exited. */ }
            if(parent!=null) using(parent) {
                if(!parent.WaitForExit(60000)) throw new TimeoutException();
            }
            bool first;
            using(var mutex=new Mutex(true,MutexName,out first)) {
                if(!first) throw new IOException();
                try { Install(folder,target); }
                finally {
                    try { Cleanup(true); }
                    catch(Exception ex) { Trace.TraceWarning(ex.GetType().Name); }
                }
            }
            return 0;
        } catch(Exception) {
            System.Windows.Forms.MessageBox.Show("Не удалось завершить обновление. Проверьте файл SmartReserve.exe и резервную копию SmartReserve.previous.exe.","SR Desktop");
            return 1;
        }
    }
#endif
}
