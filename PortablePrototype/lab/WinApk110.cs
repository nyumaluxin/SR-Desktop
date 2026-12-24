using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Windows.Forms;

internal static class Trial110 {
    const string Package = "ru.yandex.smartreserve";
    const string Title = "SR Desktop · Тест";
#if SR_DESKTOP
    internal static readonly string BaseHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
#if SR_API || SR_SHARED_STORE
                                               "SmartReserveLab", ApiFolder());
    // Check before logging, crash recovery or ProfileBook writes anything.
    internal static void RequireLayout(string home) {
        string parent=Path.GetDirectoryName(home);
        Safe(Path.GetDirectoryName(parent));
        Safe(Directory.CreateDirectory(parent).FullName);
        Safe(Directory.CreateDirectory(home).FullName);
        var marker=Path.Combine(home,"layout.v1");
#if SR_SHARED_STORE
        const string format="shared-store-v1";
#elif SR_API_VM216
        const string format="shared-api-v1-vm216";
#else
        const string format="shared-api-v1";
#endif
        if(File.Exists(marker)) {
            if(new FileInfo(Safe(marker)).Length==format.Length && File.ReadAllText(marker)==format) return;
            throw new InvalidDataException("Другой формат профилей. Запустите прежнюю версию SR Desktop.");
        }
        if(Directory.EnumerateFileSystemEntries(home).Any()) {
            string kind=File.Exists(Path.Combine(home,"code.v1"))?"с общей установкой":"с отдельными установками или неизвестного формата";
            throw new InvalidDataException("Найдены данные "+kind+". Запустите прежнюю версию SR Desktop. Данные сохранены.");
        }
        using(var output=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
            byte[] data=System.Text.Encoding.ASCII.GetBytes(format);
            output.Write(data,0,data.Length);
            output.Flush(true);
        }
    }
    internal static string ApiSlot(string home,string id) {
        using(var sha=SHA256.Create()) {
            byte[] key=System.Text.Encoding.UTF8.GetBytes(Path.GetFileName(home)+"|"+id);
            return "desktop-"+BitConverter.ToString(sha.ComputeHash(key),0,16).Replace("-","").ToLowerInvariant();
        }
    }
    static string ApiFolder() {
#if SR_SHARED_STORE
        string id=Environment.GetEnvironmentVariable("SR_STORE_TEST_ID");
        const string folder="SharedStore";
#else
        string id=Environment.GetEnvironmentVariable("SR_API_TEST_ID");
#if SR_API_VM216
        const string folder="VMShared216";
#else
        const string folder="DesktopApi";
#endif
#endif
        if(String.IsNullOrEmpty(id)) return folder;
        if(!System.Text.RegularExpressions.Regex.IsMatch(id,@"\A[a-f0-9]{8}\z")) throw new InvalidDataException();
        return folder+"-"+id;
    }
#elif SR_VM_216
                                               "SmartReserveLab", "VM216Test");
#elif SR_LOCAL_216
                                               "SmartReserveLab", "PilotUpdate216");
#elif SR_PILOT
                                               "SmartReserveLab", "PilotRestaurants");
#else
                                               "SmartReserveLab", "Desktop");
#endif
    internal static readonly string Root = Path.Combine(BaseHome,"runtime-"+RuntimeId());
#if SR_PROFILES
    internal static string Selected = "main";
    internal static string Home { get { return ProfileBook.Folder(BaseHome,Selected); } }
#else
    internal static readonly string Home = BaseHome;
#endif
    static string RuntimeId() {
        using(var sha=SHA256.Create())
        using(var files=typeof(Trial110).Assembly.GetManifestResourceStream("files"))
            return BitConverter.ToString(sha.ComputeHash(files),0,8).Replace("-","").ToLowerInvariant();
    }
#else
    static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
#if SR_PROBE
    internal static string Slot { get; private set; }
    static string ProbeHome(string slot) {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            "SmartReserveLab", "Probe110-" + slot);
    }
    static string Home { get { return ProbeHome(Slot ?? "A"); } }
#else
    static readonly string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                               "SmartReserveLab", "110");
#endif
#endif
    internal static string Profile { get { return Path.Combine(Home, "Win.apk"); } }

    internal static string Safe(string path) {
        for (string current = Path.GetFullPath(path); current != null; current = Path.GetDirectoryName(current)) {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Стенд и профиль должны находиться в обычной папке без ссылок.");
        }
        return path;
    }

    internal static string Hash(string path) {
        using (var stream = File.OpenRead(Safe(path)))
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }

    static void Verify() {
        string manifest = Path.Combine(Root, "trial.sha256");
        if (Hash(manifest) != "@MANIFEST@") throw new InvalidDataException("Список файлов изменён.");
        foreach (string line in File.ReadLines(manifest)) {
            string name = line.Substring(66);
            if (Hash(Path.Combine(Root, name)) != line.Substring(0, 64))
                throw new InvalidDataException("Файл изменён. Распакуйте стенд в новую папку.");
        }
    }

#if SR_LOCAL_216 || SR_API
    internal const string Local216Hash="7D606DEF2DD2BAA6AA47D7DC1BB8FC010244125CC4037D5B386BF435AB6BE43B";
#endif
    internal static string Installed(string profile) {
        var record = Path.Combine(profile, "installer-of-record.properties");
        if (!File.Exists(record)) return null;
        if (new FileInfo(Safe(record)).Length > 65536) throw new InvalidDataException("Слишком большой список установок.");
        var entries=File.ReadLines(record).Where(x=>x.StartsWith(Package+"=",StringComparison.Ordinal)).Take(2).ToArray();
        bool fromStore=entries.Length==1 && entries[0]==Package+"=ru.vk.store";
#if SR_API
        if(profile!=SharedProbe.Store || (!fromStore && entries.Length!=0)) return null;
        string origin=File.ReadAllText(record);
        if(!fromStore && origin!=RuStoreApi.Origin && origin!=RuStoreApi.Fixture) return null;
#elif SR_LOCAL_216
        // Lab only. No installer attribution for the pinned local starting version.
        if(!fromStore && (profile!=SharedProbe.Store || entries.Length!=0 ||
           File.ReadAllText(record)!="# Local test 2.16.2\n")) return null;
#else
        if(!fromStore) return null;
#endif
        var library = Safe(Path.Combine(profile, "library"));
        var matches = Directory.EnumerateFiles(library, "*.package")
            .Where(f => new FileInfo(Safe(f)).Length <= 4096 && File.ReadLines(f).FirstOrDefault() == Package)
            .SelectMany(f => new[]{".apk", ".apks", ".apkm", ".xapk"}.Select(ext => Path.ChangeExtension(f, ext)))
            .Where(File.Exists).Take(2).ToArray();
        if (matches.Length != 1) throw new InvalidDataException("Проверьте установку СмартРезерва через RuStore.");
        if(new FileInfo(Safe(matches[0])).Length==0) throw new InvalidDataException("Файл приложения пуст.");
#if SR_API
        if((!fromStore && matches[0]!=Path.Combine(library,Package+".apk")) ||
           (origin==RuStoreApi.Fixture && Hash(matches[0])!=Local216Hash)) return null;
#elif SR_LOCAL_216
        if(!fromStore && (matches[0]!=Path.Combine(library,Package+".apk") ||
            Hash(matches[0])!=Local216Hash)) return null;
#endif
        return matches[0];
    }

    internal static void PrepareProfile() {
        foreach (string dir in new[]{Path.GetDirectoryName(Home), Home, Profile}) {
            Safe(Path.GetDirectoryName(dir));
            Directory.CreateDirectory(dir);
            Safe(dir);
        }
    }

#if (SR_API && !SR_API_VM216) || SR_SHARED_STORE
    // Win.apk keys its framework archive by class path, JRE and JVM options.
    // Foreground windows share this cache, as does the API installer when present.
    internal static void ConfigureFramework(ProcessStartInfo start) {
        var cache=Path.Combine(Safe(BaseHome),"cds-"+Path.GetFileName(Root));
        Safe(Directory.CreateDirectory(cache).FullName);
        foreach(var entry in Directory.EnumerateFileSystemEntries(cache)) Safe(entry);
        start.EnvironmentVariables["WINAPK_CDS_DIR"]=cache;
        start.EnvironmentVariables["MACAPK_JVM_OPTS"]="-Xms32m -XX:MinHeapFreeRatio=20 -XX:MaxHeapFreeRatio=40";
    }
#endif
    internal static ProcessStartInfo Launch(string app) {
#if SR_PROFILES
        return StartFor(Selected,app);
    }
    internal static ProcessStartInfo StartFor(string id,string app) {
            string Home=ProfileBook.Folder(BaseHome,id);
            string Profile=Path.Combine(Home,"Win.apk");
            if(Directory.Exists(Profile)) Safe(Profile);
#endif
            var start = new ProcessStartInfo(Path.Combine(Root, @"Win.apk\bin\winapk-runtime.exe"),
                "--data \"" + Profile + "\" --apk \"" + (app ?? Path.Combine(Root, "RuStore.apk")) + "\"") {
                WorkingDirectory = Root, UseShellExecute = false, CreateNoWindow = true
            };
            var env = start.EnvironmentVariables;
            foreach (string name in env.Keys.Cast<string>().ToArray()) {
                string key = name.ToUpperInvariant();
                if (key.Contains("PROXY") || key.StartsWith("WINAPK_") || key.StartsWith("MACAPK_") ||
                    new[]{"CURL_CA_BUNDLE","REQUESTS_CA_BUNDLE","SSL_CERT_FILE","SSL_CERT_DIR","JAVA_TOOL_OPTIONS",
                          "_JAVA_OPTIONS","JDK_JAVA_OPTIONS","CLASSPATH","JAVA_HOME"}.Contains(key)) env.Remove(name);
            }
            env["LOCALAPPDATA"] = Home;
            env["SR_WINAPK_TRIAL"] = "1";
            env["WINAPK_PLAY_INSTALLER"] = "0";
            env["WEBVIEW2_USER_DATA_FOLDER"] = Path.Combine(Home, app == null ? "WebViewStore" : "WebViewSmartReserve");
            env["MACAPK_USER_FOLDERS"] = "0";
            env["MACAPK_BROKER"] = "0";
#if SR_PROFILES
#if SR_API || SR_SHARED_STORE
            // An idle GMS service may outlive the window. Never reuse Pilot's main slot.
            env["SR_PROBE_PROFILE"]=ApiSlot(BaseHome,id);
#else
            env["SR_PROBE_PROFILE"]="desktop-"+id;
#if SR_PILOT
            if(id=="main") env["SR_PROBE_PROFILE"]="desktop-0ab998f611be438580bb3dc091aad825";
#endif
#endif
#endif
#if SR_PROBE
            env["SR_PROBE_PROFILE"] = Slot ?? "A";
            if (app == null) env["WINAPK_VIEW_URL"]="https://www.rustore.ru/catalog/app/ru.yandex.smartreserve";
#endif
#if SR_DESKTOP || SR_PROBE
            env.Remove("SR_DESKTOP_MODEL");
            env.Remove("SR_DESKTOP_INSTALL");
            env.Remove("SR_STORE_UPDATE_CODE");
            env.Remove("SR_STORE_DISCOVER");
            env.Remove("SR_STORE_OPERATION");
            env.Remove("SR_STORE_PROFILE");
            env.Remove("SR_STORE_UIA");
            env.Remove("SR_DESKTOP_WINDOW");
            if (app != null) {
                env["WINAPK_PHONE_SIZE"] = "1280x800";
                env["SR_DESKTOP_MODEL"] = "Windows";
            }
#endif
            if (app == null) env["JAVA_TOOL_OPTIONS"] = "-Djavax.net.ssl.trustStore=rustore.jks -Djavax.net.ssl.trustStoreType=JKS -Djavax.net.ssl.trustStorePassword=changeit";
            return start;
    }

#if !SR_PROFILES
    [STAThread]
    static int Main(string[] args) {
#if SR_PROBE
        Slot = args.FirstOrDefault()=="--profile-b" ? "B" : "A";
        if (Slot=="B") args=args.Skip(1).ToArray();
        if (args.SequenceEqual(new[]{"--check"})) return RunTrial(args);
        bool first;
        string gateName = @"Local\SmartReserveProbe110"+Slot;
        if (args.SequenceEqual(new[]{"--push-control"})) gateName+=".control";
        using (var gate = new System.Threading.Mutex(true, gateName, out first)) {
            if (!first) return 8;
            return RunTrial(args);
        }
    }

    // The GMS helper can outlive its parent by five minutes. It doesn't own the MCS channel.
    internal static bool Independent(Process process) {
        var options = new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(3) };
        var query = new System.Management.ObjectQuery("SELECT CommandLine FROM Win32_Process WHERE ProcessId=" +
            process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using (var search = new System.Management.ManagementObjectSearcher(new System.Management.ManagementScope(),query,options))
        using (var rows = search.Get()) {
            foreach (System.Management.ManagementObject row in rows) using (row) {
                string command = row["CommandLine"] as string;
                if (command==null || process.HasExited) return false;
                if (command.EndsWith(" --gms token-service",StringComparison.Ordinal)
                    && !command.Contains(" --apk ") && !command.Contains(" --java-test ")) return true;
                string other=Path.Combine(ProbeHome(Slot=="B" ? "A" : "B"), "Win.apk");
                int pos=command.IndexOf(" --data ",StringComparison.Ordinal);
                return pos>=0 && command.Substring(pos).StartsWith(" --data \""+other+"\" ",StringComparison.OrdinalIgnoreCase);
            }
        }
        return false;
    }

    static int RunTrial(string[] args) {
#endif
        bool check = args.SequenceEqual(new[]{"--check"});
        try {
            if (args.Length == 2 && args[0] == "--test-selection")
                return Installed(args[1]) == null ? 10 : 11;
            bool test = false;
#if SR_PUSH
            test = args.SequenceEqual(new[]{"--push-control"});
#endif
            bool receiver = false;
#if SR_PROBE
            receiver = args.SequenceEqual(new[]{"--listen"});
#endif
            if (!check && !test && !receiver && args.Length != 0 && !args.SequenceEqual(new[]{"--store"})) return 2;
            if (new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
                throw new InvalidOperationException("Запустите стенд без прав администратора.");
            Verify();
            if (check) return 0;
            string app = args.Length == 0 || receiver ? Installed(Profile) : null;
            string action = app == null ? "Откроется RuStore. Найдите СмартРезерв от Яндекса." : "Откроется СмартРезерв из RuStore.";
#if SR_PROBE
            if (receiver && app == null) throw new InvalidDataException("Сначала установите СмартРезерв из RuStore в тестовом профиле "+Slot+".");
            if (!test) {
                foreach (var p in Process.GetProcessesByName("winapk-runtime")) using (p) {
                    try {
                        if (String.Equals(p.MainModule.FileName, Path.Combine(Root, @"Win.apk\bin\winapk-runtime.exe"),
                                          StringComparison.OrdinalIgnoreCase) && !Independent(p))
                            throw new InvalidDataException("Сначала закройте приложение или приёмник стенда "+Slot+".");
                    } catch (InvalidOperationException) { if (!p.HasExited) throw; }
                }
            }
            action = "Тестовый профиль "+Slot+". " + (receiver ?
                "Приёмник подключится к Google без запуска приложения. Остановить его можно в трее." : action);
#endif
            if (!test && MessageBox.Show(action + "\n\nТолько для личного теста. Приложения могут читать файлы пользователя Windows и передавать данные через интернет. Не вводите рабочие данные. Продолжить?",
                Title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return 1;
            if (!test) PrepareProfile();
            var start = Launch(app);
            var env = start.EnvironmentVariables;
#if SR_PUSH
#if SR_PROBE
            if (receiver) {
                env.Remove("SR_DESKTOP_MODEL");
                env.Remove("WINAPK_PHONE_SIZE");
                start.Arguments = "--data \"" + Profile + "\" --java-test . com.macapk.gms.PushProbe";
                start.RedirectStandardInput = true;
                return Push110.Run(start, false, true);
            }
#endif
            if (test) {
#if SR_PROBE
                env.Remove("WINAPK_VIEW_URL");
#endif
                string dir = Path.Combine(Path.GetTempPath(), "SRControl-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                Safe(dir);
                env["LOCALAPPDATA"] = dir;
                env["WEBVIEW2_USER_DATA_FOLDER"] = Path.Combine(dir,"WebView");
                start.Arguments = "--data \"" + Path.Combine(dir,"Win.apk") + "\" --java-test . PushControl";
                return Push110.Run(start,true);
            }
            if (app != null) return Push110.Run(start, false);
#endif
            using (var process = Process.Start(start)) {
                if (process == null) return 3;
                if (process.WaitForExit(120000) && process.ExitCode != 0) {
                    MessageBox.Show("Приложение завершилось с ошибкой 0x" + process.ExitCode.ToString("X8") +
                        ". Сообщите код менеджеру. Профиль сохранён.", Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 4;
                }
                return 0;
            }
        } catch (Exception e) {
            if (!check && args.Length < 2) MessageBox.Show(e is InvalidDataException || e is InvalidOperationException ?
                e.Message : "Не удалось открыть стенд. Проверьте файлы и доступ к папке профиля. Код " + e.HResult,
                Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 3;
        }
    }
#endif
}
