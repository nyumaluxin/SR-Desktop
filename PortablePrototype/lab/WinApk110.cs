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
                                               "SmartReserveLab", "Desktop");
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

    internal static string Installed(string profile) {
        var record = Path.Combine(profile, "installer-of-record.properties");
        if (!File.Exists(record)) return null;
        if (new FileInfo(Safe(record)).Length > 65536) throw new InvalidDataException("Слишком большой список установок.");
        if (!File.ReadLines(record).Contains(Package + "=ru.vk.store")) return null;
        var library = Safe(Path.Combine(profile, "library"));
        var matches = Directory.EnumerateFiles(library, "*.package")
            .Where(f => new FileInfo(Safe(f)).Length <= 4096 && File.ReadLines(f).FirstOrDefault() == Package)
            .SelectMany(f => new[]{".apk", ".apks", ".apkm", ".xapk"}.Select(ext => Path.ChangeExtension(f, ext)))
            .Where(File.Exists).Take(2).ToArray();
        if (matches.Length != 1) throw new InvalidDataException("Проверьте установку СмартРезерва через RuStore.");
        return Safe(matches[0]);
    }

    internal static void PrepareProfile() {
        foreach (string dir in new[]{Path.GetDirectoryName(Home), Home, Profile}) {
            Safe(Path.GetDirectoryName(dir));
            Directory.CreateDirectory(dir);
            Safe(dir);
        }
    }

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
            env["SR_PROBE_PROFILE"]="desktop-"+id;
#endif
#if SR_PROBE
            env["SR_PROBE_PROFILE"] = Slot ?? "A";
            if (app == null) env["WINAPK_VIEW_URL"]="https://www.rustore.ru/catalog/app/ru.yandex.smartreserve";
#endif
#if SR_DESKTOP || SR_PROBE
            env.Remove("SR_DESKTOP_MODEL");
            env.Remove("SR_DESKTOP_INSTALL");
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
