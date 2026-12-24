using System;
using System.Drawing;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using R=Trial110;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class StoreVersion
{
    internal readonly int Code;
    internal readonly string Name;
    const string Url = "https://www.rustore.ru/catalog/app/ru.yandex.smartreserve";
    const string VersionPattern = @"[0-9]{1,6}(?:\.[0-9]{1,6}){1,3}";
    const int Limit = 2 * 1024 * 1024;
    internal StoreVersion(int code, string name)
    {
        Code = code;
        Name = name;
    }

    static Match One(string source, string pattern)
    {
        var re = new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(500));
        var m = re.Match(source);
        if (!m.Success || m.NextMatch().Success) throw new InvalidDataException();
        return m;
    }

    internal static StoreVersion Parse(string html)
    {
        // The public storefront is not a stable API. Fail closed on layout changes.
        if (String.IsNullOrEmpty(html) || html.Length > Limit || !html.Contains("<link rel=\"canonical\" href=\"" + Url + "\"/>"))
            throw new InvalidDataException();
        string data = html.Replace("\\\"", "\"");
        int start = data.IndexOf("\"app\":{\"appId\":2063712358,", StringComparison.Ordinal);
        if (start < 0 || start!=data.LastIndexOf("\"app\":{\"appId\":2063712358,",StringComparison.Ordinal)) throw new InvalidDataException();
        int end = data.IndexOf("\"privacyDataCategories\":", start, StringComparison.Ordinal);
        if (end < 0 || end - start > 16384) throw new InvalidDataException();
        string app = data.Substring(start, end - start);
        if (!app.Contains("\"appStatus\":\"PUBLISHED\"") || !app.Contains("\"appType\":\"MAIN\"") ||
            app.IndexOf("\"app\":", 1, StringComparison.Ordinal) >= 0) throw new InvalidDataException();
        string name = One(app, "\"versionName\":\"(" + VersionPattern + ")\"").Groups[1].Value;
        int code;
        if (!int.TryParse(One(app, "\"verCode\":([1-9][0-9]{0,9}),").Groups[1].Value,
            NumberStyles.None,CultureInfo.InvariantCulture,out code)) throw new InvalidDataException();
        if (!html.Contains("itemProp=\"softwareVersion\">" + name + "</span>")) throw new InvalidDataException();
        return new StoreVersion(code, name);
    }

    internal static StoreVersion Fetch(CancellationToken token)
    {
        using(var client=new HttpClient(new HttpClientHandler {
            AllowAutoRedirect=false,UseCookies=false,
            AutomaticDecompression=DecompressionMethods.GZip | DecompressionMethods.Deflate,
            SslProtocols=System.Security.Authentication.SslProtocols.Tls12
        })) {
            client.Timeout=TimeSpan.FromSeconds(15);
            client.MaxResponseContentBufferSize=Limit;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("SR-Desktop");
            using(var response=client.GetAsync(Url,token).GetAwaiter().GetResult()) {
                var type=response.Content.Headers.ContentType;
                if(response.StatusCode!=HttpStatusCode.OK || type==null ||
                   !String.Equals(type.MediaType,"text/html",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException();
                token.ThrowIfCancellationRequested();
                var bytes=response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                return Parse(new UTF8Encoding(false,true).GetString(bytes));
            }
        }
    }

    [DataContract] sealed class Registry {
        [DataMember] public int schema {get;set;}
        [DataMember] public Entry[] apps {get;set;}
    }
    [DataContract] sealed class Entry {
        [DataMember] public string package {get;set;}
        [DataMember] public string state {get;set;}
        [DataMember] public string apkPath {get;set;}
        [DataMember] public string versionName {get;set;}
        [DataMember] public int versionCode {get;set;}
    }
    internal static StoreVersion Read(string profile) {
        string apk=R.Installed(profile);
        if(apk==null) return null;
        string path=R.Safe(Path.Combine(profile,"installed_apps.json"));
        using(var input=File.OpenRead(path)) {
            if(input.Length>1024*1024) throw new InvalidDataException();
            var registry=(Registry)new DataContractJsonSerializer(typeof(Registry)).ReadObject(input);
            if(registry==null || registry.schema!=2 || registry.apps==null) throw new InvalidDataException();
            StoreVersion result=null;
            foreach(var row in registry.apps) {
                if(row==null) throw new InvalidDataException();
                if(row.package!="ru.yandex.smartreserve") continue;
                if(result!=null || row.state!="installed" || row.versionCode<=0 ||
                    !String.Equals(apk,row.apkPath,StringComparison.OrdinalIgnoreCase) ||
                    !Regex.IsMatch(row.versionName??"", @"\A"+VersionPattern+@"\z")) throw new InvalidDataException();
                result=new StoreVersion(row.versionCode,row.versionName);
            }
            if(result==null) throw new InvalidDataException();
            return result;
        }
    }
    internal bool Needed(StoreVersion local) { return local!=null && local.Code<Code; }
#if SR_PILOT
    internal static StoreVersion Candidate(int installed,int code,string name) {
        if(installed<=0 || code<=installed || name==null || name.Length>27 ||
           !Regex.IsMatch(name,@"\A"+VersionPattern+@"\z"))
            throw new InvalidDataException("Не удалось подтвердить новую версию СмартРезерва.");
        return new StoreVersion(code,name);
    }
#endif
    internal bool Matches(StoreVersion local) { return local!=null && local.Code==Code && local.Name==Name; }
}

internal sealed partial class Desktop {
#if SR_PILOT && !SR_API
    bool discovery;
    enum StoreRetry { None, EmptyScreen, ClosedLink }
    StoreRetry storeRetry;
    StoreVersion candidate;
    internal async Task<StoreVersion> Discover(StoreVersion installed) {
        discovery=true;
        StartBatch(installed);
        Text="Проверяем обновления";
        Step("Установлена версия "+installed.Name,1,1);
        try {
            return await Task.Run(delegate {
                var token=stop.Token;
                token.ThrowIfCancellationRequested();
                Components();
                if(!installed.Matches(StoreVersion.Read(R.Profile))) throw new InvalidDataException("Изменилась установленная версия.");
                Install();
                token.ThrowIfCancellationRequested();
                if(!installed.Matches(StoreVersion.Read(R.Profile))) throw new InvalidDataException("Изменилась установленная версия.");
                return candidate;
            });
        } finally {
            if(host!=null) {host.Dispose();host=null;hostHandle=IntPtr.Zero;}
        }
    }
#endif
    string offer,offerNotice;
    internal void Offer(StoreVersion version,int count,bool active=true) {
        setup=true;
        offer=version==null?"":version.Name;
        offerNotice=active?"Сохраните изменения. Окно приложения закроется.":"Текущий профиль останется открытым.";
        hint=count==1?"Обновим один профиль через RuStore.":"Профилей для обновления через RuStore — "+count+".";
#if SR_PILOT
        hint="Обновим приложение сразу для всех профилей.";
#endif
#if SR_API
        offerNotice="После загрузки попросим подтвердить закрытие окна.";
        if(version==null) {
            hint="Не удалось получить обновление автоматически.";
            offerNotice="Сохраните изменения. Уведомления временно остановятся.";
        }
#endif
        Text="Обновление Smart Reserve";
        var later=Choice("Позже",88,146,"F3EBDC",DialogResult.Cancel);
        var yes=Choice(version==null?"Открыть RuStore":count==1?"Обновить":"Обновить все",246,226,"FFCB35",DialogResult.OK);
        ConfigureRules(yes.Text,341,40);
        CancelButton=later;
        Controls.AddRange(new Control[]{later,yes,rules});
        ActiveControl=later;
    }
    Button Choice(string text,int x,int width,string background,DialogResult result) {
        var b=new Button {Text=text,DialogResult=result,FlatStyle=FlatStyle.Flat,Cursor=Cursors.Hand,
            BackColor=C(background),ForeColor=C("291710"),Font=new Font("Segoe UI Semibold",16*scale,GraphicsUnit.Pixel),
            Bounds=new Rectangle((int)(x*scale),(int)(281*scale),(int)(width*scale),(int)(48*scale))};
        b.FlatAppearance.BorderSize=0;
        return b;
    }
    internal static bool Ask(StoreVersion version,int count,bool active) {
        using(var f=new Desktop(true)) {
            f.Offer(version,count,active);
            return f.ShowDialog()==DialogResult.OK;
        }
    }
    internal bool Cancelled {get{return stop.IsCancellationRequested;}}
    internal void Step(string name,int index,int count) {
        updateNotice=null;
        updateProfile=name;
        updateStep=index+"/"+count;
        watch.Restart();
        Stage("Подготавливаем профиль…","",-1);
        Invalidate();
    }
#if !SR_API
    internal async Task<bool> ApplyStoreUpdate(StoreVersion version) {
        request=false;
        app=null;
        Stage("Проверяем компоненты…","",-1);
        Invalidate();
        try {
            return await Task.Run(delegate {
                stop.Token.ThrowIfCancellationRequested();
                Components();
                var local=StoreVersion.Read(R.Profile);
                if(!version.Needed(local)) {
                    if(local==null) throw new InvalidDataException("Установка из RuStore не найдена.");
                    return false;
                }
                stop.Token.ThrowIfCancellationRequested();
                Install();
                if(!version.Matches(StoreVersion.Read(R.Profile)))
                    throw new InvalidDataException("Версия после установки не подтверждена.");
                return true;
            });
        } finally {
            if(host!=null) {host.Dispose();host=null;hostHandle=IntPtr.Zero;}
        }
    }
#endif
    // The pilot can also start a separate write-blocked discovery job after confirmation.
    internal void StartBatch(StoreVersion version) {
        approved=true;
        updateCode=version.Code;
        updateName=version.Name;
        ClientSize=new Size((int)(UpdateWidth*scale),(int)(UpdateHeight*scale));
        busy=true;
        Text="Обновляем Smart Reserve";
        Stage("Подготавливаем профили…","",-1);
        Show();
    }
}
