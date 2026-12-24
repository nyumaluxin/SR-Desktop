using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using R = Trial110;

[assembly:System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal sealed class Restaurant {
    internal readonly string Id;
    internal string Name;
    internal const string DefaultModel="Windows";
    internal string Model=DefaultModel;
    internal int Bookings;
    internal Restaurant(string id,string name) { Id=id; Name=name; }
}

internal sealed class ProfileBook {
    internal static void LongPaths() {
        // Framework 4.8 compatibility switches are local to this process.
        AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling",false);
        AppContext.SetSwitch("Switch.System.IO.BlockLongPaths",false);
    }
    internal readonly List<Restaurant> Items=new List<Restaurant>();
    internal string Current="main";
    internal bool Folded;
    readonly string root, file, preferences, models;
    string savedModels="";
    internal bool WindowsAlerts {get;private set;}
    internal bool Monitor {get;private set;}
    internal readonly ulong RamMiB;
    internal readonly int Threads;
    internal static bool RecommendMonitoring(ulong mib,int threads) {
        return mib>=8192 && threads>=4;
    }
    internal string Hardware {
        get {return (RamMiB==0?"Объём ОЗУ неизвестен":(RamMiB/1024.0).ToString("0.#")+" ГБ ОЗУ")+
            "  ·  Логических процессоров: "+Threads;}
    }
    internal int Volume {get;private set;}
    internal int LimitGB {get;private set;}
    internal static readonly int[] Limits={0,2,3,4,6,8,12,16};
    internal bool DisableForLowMemory() {
        // Stop monitoring for this run even if the settings file is locked.
        try {
            Configure(WindowsAlerts,false,LimitGB,Volume);
            return true;
        } catch(Exception ex) {
            if(!(ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException)) throw;
            Monitor=false;
            foreach(var item in Items) item.Bookings=0;
            DesktopLog.Fault("memory settings",ex);
            return false;
        }
    }
    internal void Configure(bool alerts,bool monitor,int limit,int volume) {
        if(volume<0 || volume>100 || !Limits.Contains(limit)) throw BadSettings();
        string data=String.Format(System.Globalization.CultureInfo.InvariantCulture,"{0}{1}:{2}:{3}",
            alerts?1:0,monitor?1:0,limit,volume);
        Write(preferences,Utf8.GetBytes(data));
        Volume=volume;
        LimitGB=limit;
        WindowsAlerts=alerts; Monitor=monitor;
        if(!Monitor) foreach(var item in Items) item.Bookings=0;
    }
    internal Restaurant Find(string id) { return Items.Single(x=>x.Id==id); }
    static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
    static readonly Regex IdPattern=new Regex(@"\A(main|[a-f0-9]{32})\z");
    internal static string Folder(string root,string id) {
        if(!IdPattern.IsMatch(id)) throw new InvalidDataException("Неверный код профиля.");
        return id=="main"?root:Path.Combine(root,"p-"+id);
    }
    internal ProfileBook(string dir):this(dir,DesktopLog.InstalledMiB(),Environment.ProcessorCount) {}
    internal ProfileBook(string dir,ulong ram,int threads) {
        RamMiB=ram; Threads=threads;
        root=Path.GetFullPath(dir);
        R.Safe(Path.GetDirectoryName(root));
        Directory.CreateDirectory(root);
        file=Path.Combine(R.Safe(root),"restaurants.v1");
        models=Path.Combine(root,"models.v1");
        preferences=Path.Combine(root,"settings.v2");
        Volume=100;
        Monitor=RecommendMonitoring(ram,threads);
        bool current=File.Exists(preferences);
        string source=current?preferences:Path.Combine(root,"notifications.v1");
        if(File.Exists(source)) {
            if(new FileInfo(R.Safe(source)).Length>9) throw BadSettings();
            string data=File.ReadAllText(source,Utf8);
            if(!Regex.IsMatch(data,current?@"\A[01]{2}:[0-9]{1,2}:[0-9]{1,3}\z":@"\A[01]{2}\z")) throw BadSettings();
            WindowsAlerts=data[0]=='1'; Monitor=data[1]=='1';
            if(current) {
                var parts=data.Split(':');
                Volume=int.Parse(parts[2],System.Globalization.CultureInfo.InvariantCulture);
                LimitGB=int.Parse(parts[1],System.Globalization.CultureInfo.InvariantCulture);
                if(Volume>100 || !Limits.Contains(LimitGB)) throw BadSettings();
            }
        }
        if(!File.Exists(file)) {
            Items.Add(new Restaurant("main","Основной профиль"));
            Save(); return;
        }
        if(new FileInfo(R.Safe(file)).Length>65536) throw Bad();
        string[] lines=File.ReadAllLines(file,Utf8);
        if(lines.Length<3 || (lines[1]!="0" && lines[1]!="1")) throw Bad();
        Current=lines[0]; Folded=lines[1]=="1";
        foreach(var line in lines.Skip(2)) {
            var f=line.Split('\t');
            if(f.Length!=2 || !IdPattern.IsMatch(f[0]) || Items.Any(x=>x.Id==f[0])) throw Bad();
            Items.Add(new Restaurant(f[0],ValidName(f[1],null)));
        }
        if(!Items.Any(x=>x.Id==Current)) throw Bad();
        // Keep restaurants.v1 readable by previous portable builds.
        if(File.Exists(models)) {
            if(new FileInfo(R.Safe(models)).Length>196608) throw Bad();
            savedModels=File.ReadAllText(models,Utf8);
            var seen=new HashSet<string>();
            foreach(var row in savedModels.Split(new[]{'\n'},StringSplitOptions.RemoveEmptyEntries)) {
                var parts=row.Split('\t');
                if(parts.Length!=2 || !IdPattern.IsMatch(parts[0]) || !seen.Add(parts[0])) throw Bad();
                var item=Items.Find(x=>x.Id==parts[0]);
                if(item!=null) item.Model=ValidModel(parts[1]);
            }
        }
    }
    static InvalidDataException BadSettings() { return new InvalidDataException("Не удалось прочитать настройки. Проверьте settings.v2 или notifications.v1."); }
    static InvalidDataException Bad() { return new InvalidDataException("Повреждён список профилей. Данные сохранены. Обратитесь в поддержку."); }
    string ValidName(string raw,Restaurant except) {
        string name=(raw??"").Trim().Normalize();
        if(name.Length==0 || name.Length>32 || Regex.IsMatch(name,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]"))
            throw new InvalidDataException("Введите название от 1 до 32 символов.");
        if(Items.Any(x=>x!=except && String.Equals(x.Name,name,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Такое название уже есть. Выберите другое.");
        return name;
    }
    internal static string ValidModel(string raw) {
        string model=(raw??"").Trim(' ');
        if(model.Length==0) return Restaurant.DefaultModel;
        if(model.Length>40 || model.Any(c=>c<' ' || c>'~'))
            throw new InvalidDataException("Введите модель латиницей. Можно использовать цифры, пробелы и знаки.");
        return model;
    }
    void Save() {
        var lines=new[]{Current,Folded?"1":"0"}.Concat(Items.Select(x=>x.Id+"\t"+x.Name));
        byte[] data=Utf8.GetBytes(String.Join("\n",lines));
        if(data.Length>65536) throw new InvalidDataException("Список профилей заполнен.");
        var next=String.Join("\n",Items.Where(x=>x.Model!=Restaurant.DefaultModel).Select(x=>x.Id+"\t"+x.Model));
        if(next!=savedModels) Write(models,Utf8.GetBytes(next));
        try { Write(file,data); }
        catch {
            if(next!=savedModels) Write(models,Utf8.GetBytes(savedModels));
            throw;
        }
        savedModels=next;
    }
    void Write(string file,byte[] data) {
        string tmp=Path.Combine(R.Safe(root),Guid.NewGuid().ToString("N")+".tmp");
        using(var s=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
            s.Write(data,0,data.Length); s.Flush(true);
        }
        try {
            if(File.Exists(file)) File.Replace(tmp,R.Safe(file),null);
            else File.Move(tmp,file);
        } finally { if(File.Exists(tmp)) File.Delete(R.Safe(tmp)); }
    }
    internal enum AddChoice { Cancel, Continue, DoNotAsk }
    internal Restaurant Add(string raw,string model=null,Func<AddChoice> confirm=null) {
        var item=new Restaurant(Guid.NewGuid().ToString("N"),ValidName(raw,null)){Model=ValidModel(model)};
        // Keep the existing settings.v2 format readable by older builds.
        string dismissed=Path.Combine(root,"monitor-warning.v1");
        bool remember=false;
        if(confirm!=null && Monitor && Items.Count>=5 && !File.Exists(dismissed)) {
            var choice=confirm();
            if(choice==AddChoice.Cancel) return null;
            remember=choice==AddChoice.DoNotAsk;
        }
        Items.Add(item);
        try { Save(); } catch { Items.Remove(item); throw; }
        if(remember) {
            try { Write(dismissed,new byte[]{1}); }
            catch(IOException error) { DesktopLog.Fault("monitor warning preference",error); }
            catch(UnauthorizedAccessException error) { DesktopLog.Fault("monitor warning preference",error); }
        }
        return item;
    }
    internal void Rename(Restaurant item,string raw,string model=null) {
        string previous=item.Name,oldModel=item.Model;
        string next=ValidModel(model??oldModel);
        item.Name=ValidName(raw,item);
        item.Model=next;
        try { Save(); } catch { item.Name=previous; item.Model=oldModel; throw; }
    }
    internal void Select(string id,bool folded) {
        var selected=Find(id);
        string previous=Current; bool before=Folded;
        Current=id; Folded=folded;
        try { Save(); } catch { Current=previous; Folded=before; throw; }
        if(previous!=id) selected.Bookings=0;
    }
    // Preview the full tree before committing. Never follow junctions or delete the
    // Desktop root (the original Android data shares it with the common engine).
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool DeviceIoControl(SafeFileHandle file,uint code,IntPtr input,int length,byte[] output,int capacity,out int written,IntPtr overlapped);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file,[Out] uint[] info);
    internal static void DeleteRegularFile(string path) {
        R.Safe(path);
        var attr=File.GetAttributes(path);
        if((attr&FileAttributes.ReadOnly)!=0) {
            CheckEntry(Path.GetDirectoryName(path),path,false);
            File.SetAttributes(path,attr&~FileAttributes.ReadOnly);
        }
        File.Delete(path);
    }
    static void CheckEntry(string boundary,string path,bool link) {
        R.Safe(Path.GetDirectoryName(path));
        if(!link) R.Safe(path);
        using(var file=CreateFile(Extended(path),0,7,IntPtr.Zero,3,0x02200000,IntPtr.Zero)) {
            if(file.IsInvalid) throw new IOException("Cannot inspect entry");
            if(!link) {
                // Read-only JVM cache only. Never alter attributes of a hard-linked file.
                var info=new uint[13];
                if(!path.EndsWith(".jsa",StringComparison.OrdinalIgnoreCase) ||
                   !GetFileInformationByHandle(file,info) || info[10]!=1)
                    throw new InvalidDataException("В профиле есть защищённый файл. Удаление отменено.");
                return;
            }
            var buf=new byte[16384]; int used;
            // Read the link itself without traversing its target. Only relative symlinks
            // to regular entries under this profile are permitted, never junctions.
            if(!DeviceIoControl(file,0x900A8,IntPtr.Zero,0,buf,buf.Length,out used,IntPtr.Zero) ||
                used<20 || BitConverter.ToUInt32(buf,0)!=0xA000000C || BitConverter.ToUInt32(buf,16)!=1)
                throw new InvalidDataException("Обнаружена неподдерживаемая ссылка. Удаление отменено.");
            int offset=20+BitConverter.ToUInt16(buf,8), size=BitConverter.ToUInt16(buf,10);
            if(size==0 || size%2!=0 || offset+size>used) throw Bad();
            string relative=Encoding.Unicode.GetString(buf,offset,size);
            if(Path.IsPathRooted(relative) || relative.Contains(":")) throw Bad();
            string target=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path.Substring(4)),relative));
            if(!target.StartsWith(boundary+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Ссылка выходит за пределы профиля. Удаление отменено.");
            R.Safe(Extended(target));
        }
    }
    internal static string Extended(string path) {
        if(path.StartsWith(@"\\?\",StringComparison.Ordinal)) return path;
        if(path.Length<3 || path[1]!=':' || path[2]!='\\') throw Bad();
        return @"\\?\"+path;
    }
    static IEnumerable<string> CheckedTree(string path,string boundary,List<string> links) {
        path=Extended(path);
        R.Safe(path);
        foreach(string child in Directory.EnumerateFileSystemEntries(path)) {
            var attr=File.GetAttributes(child);
            if((attr&FileAttributes.ReparsePoint)!=0) {
                CheckEntry(boundary,child,true);
                links.Add(child);
            } else if((attr&FileAttributes.Directory)!=0) {
                foreach(string p in CheckedTree(child,boundary,links)) yield return p;
            } else {
                if((attr&FileAttributes.ReadOnly)!=0) CheckEntry(boundary,child,false);
                yield return child;
            }
        }
        yield return path;
    }
    internal void DeleteInactive(Restaurant item) {
        int index=Items.IndexOf(item);
        if(index<0 || Items.Count<=1 || item.Id==Current)
            throw new InvalidDataException("Сначала переключитесь на другой профиль.");
        string dir=Folder(R.Safe(root),item.Id);
        var paths=new List<string>();
        var links=new List<string>();
        if(Directory.Exists(dir)) {
            R.Safe(dir);
            if(item.Id=="main") {
                foreach(string name in new[]{"Win.apk","WebViewStore","WebViewSmartReserve"}) {
                    string part=Path.Combine(dir,name);
                    if(Directory.Exists(part)) paths.AddRange(CheckedTree(part,part,links));
                }
            } else paths.AddRange(CheckedTree(dir,dir,links));
        }
        Items.RemoveAt(index);
        try { Save(); } catch { Items.Insert(index,item); throw; }
        try {
            foreach(string link in links) {
                CheckEntry(item.Id=="main"?Path.Combine(dir,link.Substring(4+dir.Length+1).Split('\\')[0]):dir,link,true);
                var attr=File.GetAttributes(link);
                if((attr&FileAttributes.ReparsePoint)==0) throw Bad();
                if((attr&FileAttributes.Directory)!=0) Directory.Delete(link,false);
                else File.Delete(link);
            }
            foreach(string p in paths) {
                R.Safe(p);
                if(Directory.Exists(p)) Directory.Delete(p,false);
                else DeleteRegularFile(p);
            }
        } catch {
            Items.Insert(index,item); Save();
            throw new InvalidDataException("Не все файлы удалены. Закройте процессы профиля и повторите удаление.");
        }
    }
}
