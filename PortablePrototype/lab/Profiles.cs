using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Threading.Tasks;
using System.Windows.Forms;
using R=Trial110;

// All transitions run on the WinForms thread. A receiver must exit before the
// corresponding application starts, including during rollback.
internal sealed class Profiles : ApplicationContext {
    readonly ProfileBook book;
    readonly Dictionary<string,Push110> sessions=new Dictionary<string,Push110>();
    readonly Timer tick=new Timer {Interval=200};
    Desktop splash;
    ProfilePanel panel;
    bool busy, initialized, exiting;
    int code;
    static string Data(Restaurant item) {return Path.Combine(ProfileBook.Folder(R.BaseHome,item.Id),"Win.apk");}
    static void CheckIdle(Restaurant item,bool deleting) {
        string data=Data(item);
        var options=new EnumerationOptions {Timeout=TimeSpan.FromSeconds(4)};
        using(var search=new ManagementObjectSearcher(new ManagementScope(),
            new ObjectQuery("SELECT CommandLine FROM Win32_Process WHERE Name='winapk-runtime.exe'"),options))
        using(var result=search.Get()) {
            foreach(ManagementObject p in result) using(p) {
                string cmd=p["CommandLine"] as string;
                if(cmd==null) throw new InvalidDataException("Не удалось проверить процессы SR Desktop. Закройте другие экземпляры и повторите.");
                if(cmd.IndexOf("\""+data+"\"",StringComparison.OrdinalIgnoreCase)<0 &&
                    cmd.IndexOf(" "+data+" ",StringComparison.OrdinalIgnoreCase)<0) continue;
                if(cmd.EndsWith(" --gms token-service",StringComparison.Ordinal)) {
                    if(deleting) throw new InvalidDataException("Служба Google ещё работает. Повторите удаление через пять минут.");
                    continue;
                }
                throw new InvalidDataException("Этот профиль уже используется. Закройте его окно и повторите.");
            }
        }
    }
    Profiles() {
        string parent=Path.GetDirectoryName(R.BaseHome);
        R.Safe(Path.GetDirectoryName(parent));
        Directory.CreateDirectory(parent);
        book=new ProfileBook(R.BaseHome);
        DesktopLog.Event("profiles="+book.Items.Count+" monitoring="+book.Monitor+" alerts="+book.WindowsAlerts);
        tick.Tick+=Check;
        tick.Start();
    }
    internal static int Run() {
        using(var ctx=new Profiles()) {Application.Run(ctx); return ctx.code;}
    }
    string Status(Restaurant item) {
        if(!book.Monitor && item.Id!=book.Current) return "Фоновый приём выключен";
        Push110 session;
        if(sessions.TryGetValue(item.Id,out session)) return session.Connection;
        return File.Exists(Path.Combine(Data(item),"installer-of-record.properties"))?"Нет связи":"Нужна установка";
    }
    static void Explain(Exception ex) {
        DesktopLog.Fault("profiles",ex);
        string reason=ex is InvalidDataException?ex.Message:"Проверьте доступ к папке и свободное место. Код "+ex.HResult;
        MessageBox.Show(reason,"Профили SR Desktop",MessageBoxButtons.OK,MessageBoxIcon.Warning);
    }
    async void Check(object sender,EventArgs e) {
        if(busy || exiting) return;
        busy=true;
        bool fatal=false;
        try {
            if(!initialized) {
                initialized=true;
                Restaurant target=book.Find(book.Current);
                bool retry=false;
                try {
                    if(!await Open(target)) { await Finish(); return; }
                } catch(Exception ex) {
                    Explain(ex);
                    retry=true;
                }
                if(retry) {
                    await Stop(target);
                    var fallback=book.Items.FirstOrDefault(x=>x!=target && File.Exists(Path.Combine(Data(x),"installer-of-record.properties")));
                    if(fallback==null || !Confirm("Открыть профиль «"+fallback.Name+"»?") || !await Open(fallback)) {
                        code=1; await Finish(); return;
                    }
                }
                DesktopUpdate.Check(false);
                foreach(var item in book.Items.Where(x=>x.Id!=book.Current)) await Background(item);
            }
            var live=sessions[book.Current];
            if(live.Child.HasExited) {
                DesktopLog.End(live.Child,false);
                if(live.Child.ExitCode!=0) {code=4; Explain(new InvalidDataException("СмартРезерв завершился с ошибкой. Повторите запуск."));}
                await Finish(); return;
            }
            live.Child.Refresh();
            panel.Follow(live.AppWindow);
        } catch(Exception ex) { code=4; Explain(ex); fatal=true; }
        finally { busy=false; }
        if(fatal) await Finish();
    }
    internal static ProcessStartInfo ReceiverStart(Restaurant item,string app) {
        var info=R.StartFor(item.Id,app);
        info.EnvironmentVariables.Remove("SR_DESKTOP_MODEL");
        info.EnvironmentVariables.Remove("WINAPK_PHONE_SIZE");
        // No Android UI in this JVM. Let a burst grow the heap up to the original limit.
        info.EnvironmentVariables["MACAPK_JVM_OPTS"]="-Xms16m -XX:MinHeapFreeRatio=15 -XX:MaxHeapFreeRatio=30";
        info.Arguments="--data \""+Data(item)+"\" --java-test . com.macapk.gms.PushProbe";
        info.RedirectStandardInput=true;
        return info;
    }
    async Task Background(Restaurant item) {
        if(!book.Monitor || sessions.ContainsKey(item.Id)) return;
        try {
            var start=await Task.Run(delegate {
                string path=Data(item);
                if(!Directory.Exists(path)) return null;
                R.Safe(path);
                var app=R.Installed(path);
                if(app==null) return null;
                CheckIdle(item,false);
                return ReceiverStart(item,app);
            });
            if(start==null) return;
            var listener=new Push110(start,item,true,book);
            listener.OnOpen=delegate { Command("select",item); };
            sessions.Add(item.Id,listener);
            DesktopLog.SampleSoon();
        } catch(Exception ex) { Explain(ex); }
    }
    async Task Stop(Restaurant item) {
        Push110 session;
        if(!sessions.TryGetValue(item.Id,out session)) return;
        DesktopLog.Event("profile stopping");
        session.RequestStop();
        if(!await Task.Run(()=>session.Child.WaitForExit(10000)))
            throw new InvalidDataException("Окно профиля ещё открыто. Завершите действие в нём и повторите.");
        session.Collect();
        sessions.Remove(item.Id);
        session.Dispose();
    }
    void DropWindows() {
        if(panel!=null) { panel.Dispose(); panel=null; }
        if(splash!=null) { splash.Dispose(); splash=null; }
    }
    async Task<bool> Open(Restaurant item,bool returning=false) {
        var opening=Stopwatch.StartNew();
        DesktopLog.Event("profile open returning="+returning);
        await Stop(item);
        DropWindows();
        await Task.Run(()=>CheckIdle(item,false));
        DesktopLog.Event("profile idle ms="+opening.ElapsedMilliseconds);
        splash=Desktop.Prepare(item.Id,returning || item.Id!=book.Current ? item.Name : null,returning);
        if(splash==null) { DesktopLog.Event("profile cancelled"); return false; }
        var session=new Push110(splash.AppLaunch(),item,false,book);
        sessions.Add(item.Id,session);
        var elapsed=Stopwatch.StartNew();
        while(!session.Child.HasExited && elapsed.Elapsed.TotalSeconds<90) {
            session.Child.Refresh();
            var window=session.AppWindow;
            if(window!=IntPtr.Zero) {
                DesktopLog.Event("app window engine_ms="+elapsed.ElapsedMilliseconds+" open_ms="+opening.ElapsedMilliseconds);
                DesktopLog.SampleSoon();
                book.Select(item.Id,book.Folded);
                panel=new ProfilePanel(book,Status);
                panel.Command=Command;
                panel.Follow(window);
                return true;
            }
            await Task.Delay(150);
        }
        DesktopLog.Event(session.Child.HasExited?"app early exit":"app window timeout");
        throw new InvalidDataException("Окно СмартРезерва не открылось. Проверьте подключение и повторите запуск.");
    }
    async Task<bool> Switch(Restaurant next,bool removing) {
        Restaurant old=book.Find(book.Current);
        if(old==next || !Confirm("Переключиться на профиль «"+next.Name+"»?")) return false;
        panel.Hide();
        try { await Stop(old); }
        catch { if(!panel.IsDisposed) panel.Show(); throw; }
        if(!removing) await Background(old);
        try {
            if(await Open(next)) return true;
        } catch(Exception ex) { Explain(ex); }
        // The user cancelled installation, or the new profile failed to start.
        bool failed=false;
        try {
            await Stop(next);
            await Background(next);
            if(!await Open(old,true)) await Finish();
        } catch(Exception ex) { Explain(ex); code=4; failed=true; }
        if(failed) await Finish();
        return false;
    }
    bool Confirm(string text) {
        return MessageBox.Show(panel,text,"SR Desktop",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    }
    async Task Remove(Restaurant item) {
        if(book.Items.Count==1) throw new InvalidDataException("Последний профиль удалить нельзя.");
        if(!Confirm("Удалить профиль «"+item.Name+"»?\n\nНа этом компьютере будут удалены вход, данные приложения и магазина этого профиля. Уведомления прекратятся. Восстановить локальные данные будет нельзя.")) return;
        if(item.Id==book.Current && !await Switch(book.Items.First(x=>x!=item),true)) return;
        await Stop(item);
        Exception failure=null;
        try {
            panel.Enabled=false;
            await Task.Run(delegate { CheckIdle(item,true); book.DeleteInactive(item); });
        } catch(Exception ex) { failure=ex; }
        finally { panel.Enabled=true; }
        if(failure!=null) { await Background(item); throw failure; }
    }
    async Task Settings() {
        bool alerts,monitor;
        if(!panel.AskSettings(out alerts,out monitor)) return;
        foreach(var session in sessions.Values) session.Collect();
        bool changed=alerts!=book.WindowsAlerts;
        book.Configure(alerts,monitor);
        DesktopLog.Event("monitoring="+monitor+" alerts="+alerts);
        if(changed) foreach(var session in sessions.Values) session.ClearAlerts();
        panel.Enabled=false;
        try {
            foreach(var item in book.Items.Where(x=>x.Id!=book.Current)) {
                if(monitor) await Background(item);
                else try { await Stop(item); } catch(Exception ex) { Explain(ex); }
            }
        } finally { panel.Enabled=true; }
    }
    async void Command(string action,Restaurant item) {
        if(busy || exiting) return;
        busy=true;
        try {
            if(new[]{"fold","feedback","settings","delete","select","add","edit"}.Contains(action)) DesktopLog.Event("command "+action);
            if(action=="fold") book.Select(book.Current,!book.Folded);
            else if(action=="feedback") panel.FeedbackDialog();
            else if(action=="settings") await Settings();
            else if(action=="delete") await Remove(item);
            else if(action=="select") await Switch(item,false);
            else {
                var value=panel.AskName(item);
                if(value==null) return;
                if(action=="add") {
                    var created=book.Add(value);
                    await Switch(created,false);
                } else if(action=="edit") {
                    book.Rename(item,value);
                    if(sessions.ContainsKey(item.Id)) sessions[item.Id].Renamed();
                }
            }
        } catch(Exception ex) { Explain(ex); }
        finally {
            busy=false;
            if(!exiting && panel!=null && !panel.IsDisposed) panel.Rebuild();
        }
    }
    async Task Finish() {
        if(exiting) return;
        exiting=true; tick.Stop();
        foreach(var session in sessions.Values.ToArray()) {
            try { await Stop(session.Item); }
            catch(Exception ex) { Explain(ex); code=4; }
        }
        DropWindows();
        ExitThread();
    }
    protected override void Dispose(bool disposing) {
        if(disposing) {
            tick.Dispose();
            foreach(var session in sessions.Values) session.Dispose();
            DropWindows();
        }
        base.Dispose(disposing);
    }
}
