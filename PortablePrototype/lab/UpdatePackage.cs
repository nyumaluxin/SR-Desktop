using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

[assembly: AssemblyVersion("0.1.0.0")]
internal sealed class UpdatePackage {
    internal const string FileName="SmartReserve.exe", StageName=".sr-update";
    internal static readonly Version Current=typeof(UpdatePackage).Assembly.GetName().Version;
    internal Version Version;
    internal string Tag, Digest;
    internal long Size;

    internal static UpdatePackage Parse(byte[] data) {
        if(data.Length>1024) throw new InvalidDataException();
        string text=Encoding.ASCII.GetString(data);
        var m=Regex.Match(text,@"\ASR-Desktop-x64/1 v([0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}) ([1-9][0-9]{0,8}) ([A-F0-9]{64}) ([A-Za-z0-9+/]{512})\z");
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
    internal static string Stage(string exe) {
        Safe(exe);
        if(!String.Equals(Path.GetFileName(exe),FileName,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        string folder=Path.Combine(Path.GetDirectoryName(exe),StageName);
        Directory.CreateDirectory(folder);
        return Safe(folder);
    }
#if UPDATE_HELPER
    internal static void Install(string folder,string target) {
        Safe(folder);
        string manifest=Safe(Path.Combine(folder,"update.signed"));
        if(new FileInfo(manifest).Length>1024) throw new InvalidDataException();
        var package=Parse(File.ReadAllBytes(manifest));
        string source=Path.Combine(folder,"download.tmp");
        Verify(source,package.Size,package.Digest);
        Safe(target);
        var info=FileVersionInfo.GetVersionInfo(target);
        if(info.ProductName!="SR Desktop" || new Version(info.FileVersion)!=Current || package.Version<=Current)
            throw new InvalidDataException();
        string backup=Path.Combine(Path.GetDirectoryName(target),"SmartReserve.previous.exe");
        try {
            Safe(backup);
            if(FileVersionInfo.GetVersionInfo(backup).ProductName!="SR Desktop") throw new InvalidDataException();
        } catch(FileNotFoundException) { /* First update. */ }
        File.Replace(Safe(source),Safe(target),backup);
    }
    static int Main(string[] args) {
        try {
            if(args.Length!=1 || int.Parse(args[0])<=0) return 2;
            string folder=Path.GetDirectoryName(Safe(Assembly.GetExecutingAssembly().Location));
            if(Path.GetFileName(folder)!=StageName) return 2;
            string target=Path.Combine(Path.GetDirectoryName(folder),FileName);
            Process parent=null;
            try {parent=Process.GetProcessById(int.Parse(args[0]));}
            catch(ArgumentException) { /* Already exited. */ }
            if(parent!=null) using(parent) {
                if(!parent.WaitForExit(60000)) throw new TimeoutException();
            }
            bool first;
            using(var mutex=new Mutex(true,@"Local\SmartReserveDesktop110",out first)) {
                if(!first) throw new IOException();
                Install(folder,target);
            }
            return 0;
        } catch(Exception) {
            System.Windows.Forms.MessageBox.Show("Не удалось завершить обновление. Проверьте файл SmartReserve.exe и резервную копию SmartReserve.previous.exe.","SR Desktop");
            return 1;
        }
    }
#endif
}
