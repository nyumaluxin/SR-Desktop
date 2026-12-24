using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using System.Windows.Forms;
using R=Trial110;

// All transitions run on the WinForms thread. A receiver must exit before the
// corresponding application starts, including during rollback.
internal sealed class Profiles : ApplicationContext {
    readonly ProfileBook book;
    readonly string soundKey=@"Local\SRVolume-"+Guid.NewGuid().ToString("N");
    readonly MemoryMappedFile sound;
    readonly MemoryMappedViewAccessor level;
    void SetVolume(int volume) { level.Write(0,volume); }
    Microsoft.Win32.SafeHandles.SafeFileHandle budget;
    readonly Dictionary<string,Push110> sessions=new Dictionary<string,Push110>();
    readonly Timer tick=new Timer {Interval=200};
    Desktop splash;
    ProfilePanel panel;
    DesktopFrame frame;
    System.Drawing.Rectangle normal;
    bool maximized;
    bool busy, initialized, exiting, closeRequested;
    readonly MemoryGuard memory=new MemoryGuard();
    readonly Stopwatch memoryClock=Stopwatch.StartNew();
    bool? memoryNotice;
    Desktop activeBatch;
    int code;
    static string Data(Restaurant item) {return Path.Combine(ProfileBook.Folder(R.BaseHome,item.Id),"Win.apk");}
#if SR_PILOT
    void CheckAllIdle() {
        CheckPaths(book.Items.Select(Data).Concat(new[]{SharedProbe.Store}).ToArray(),false);
    }
    static string PilotTitle(Restaurant item) {
        return "СмартРезерв · "+item.Name+" · "+SharedProbe.Version+" · Тест";
    }
#endif
    static void CheckIdle(Restaurant item,bool deleting) {
        CheckPaths(new[]{Data(item)},deleting);
    }
    static void CheckPaths(string[] paths,bool deleting) {
        var elapsed=Stopwatch.StartNew();
        var options=new EnumerationOptions {Timeout=TimeSpan.FromSeconds(4)};
        using(var search=new ManagementObjectSearcher(new ManagementScope(),
            new ObjectQuery("SELECT CommandLine FROM Win32_Process WHERE Name='winapk-runtime.exe'"),options))
        using(var result=search.Get()) {
            foreach(ManagementObject p in result) using(p) {
                string cmd=p["CommandLine"] as string;
                if(cmd==null) throw new InvalidDataException("Не удалось проверить процессы SR Desktop. Закройте другие экземпляры и повторите.");
                if(!paths.Any(data=>cmd.IndexOf("\""+data+"\"",StringComparison.OrdinalIgnoreCase)>=0 ||
                    cmd.IndexOf(" "+data+" ",StringComparison.OrdinalIgnoreCase)>=0)) continue;
                if(cmd.EndsWith(" --gms token-service",StringComparison.Ordinal)) {
                    if(deleting) throw new InvalidDataException("Служба Google ещё работает. Повторите удаление через пять минут.");
                    continue;
                }
                throw new InvalidDataException("Этот профиль уже используется. Закройте его окно и повторите.");
            }
        }
        DesktopLog.Event("idle wmi ms="+elapsed.ElapsedMilliseconds+" paths="+paths.Length);
    }
    Profiles() {
        string parent=Path.GetDirectoryName(R.BaseHome);
        R.Safe(Path.GetDirectoryName(parent));
        Directory.CreateDirectory(parent);
        book=new ProfileBook(R.BaseHome);
#if SR_PILOT
        if(book.Items.Any(x=>x.Id==SharedProbe.Owner)) throw new InvalidDataException();
#if !SR_API
        nextStoreCheck=DateTime.MaxValue;
#endif
#endif
        DesktopLog.Event("profiles="+book.Items.Count+" monitoring="+book.Monitor+" alerts="+book.WindowsAlerts);
        sound=MemoryMappedFile.CreateNew(soundKey,4);
        level=sound.CreateViewAccessor();
        SetVolume(book.Volume);
        try {
            NetworkChange.NetworkAvailabilityChanged+=NetworkChanged;
            networkWatch=true;
        } catch(NetworkInformationException ex) { DesktopLog.Fault("network watch",ex); }
          catch(PlatformNotSupportedException ex) { DesktopLog.Fault("network watch",ex); }
        tick.Tick+=Check;
        tick.Start();
    }
    internal static int Run() {
#if SR_PILOT
        Directory.CreateDirectory(R.BaseHome);
        string gate=Path.Combine(R.Safe(R.BaseHome),"pilot.lock");
        if(File.Exists(gate)) R.Safe(gate);
        using(var exclusive=File.Open(gate,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
#endif
        using(var ctx=new Profiles()) {
            Application.ThreadException+=ctx.UiError;
            try { Application.Run(ctx); return ctx.code; }
            finally { Application.ThreadException-=ctx.UiError; }
        }
    }
    void UiError(object sender,System.Threading.ThreadExceptionEventArgs args) {
        DesktopLog.Fault("ui",args.Exception);
        if(exiting || closeRequested) return;
        code=4;
        closeRequested=true;
        tick.Stop();
        try { ProfilePanel.OfferCrash(DesktopLog.Report(),DateTime.Now); }
        finally { tick.Start(); }
    }
    internal static bool UnexpectedExit(Process child,bool requested) {
        if(requested || !child.HasExited) return false;
        DesktopLog.End(child,false);
        if(child.ExitCode==0) DesktopLog.Fault("app unexpected exit=0x00000000");
        else DesktopLog.Event("app unexpected exit=0x"+child.ExitCode.ToString("X8"));
        return true;
    }
    bool networkWatch;
    int networkRestored;
    void NetworkChanged(object sender,NetworkAvailabilityEventArgs e) {
        if(e.IsAvailable) System.Threading.Interlocked.Exchange(ref networkRestored,1);
    }
    internal sealed class ReceiverRetry {
        internal void Reconnected() {
            if(Exhausted) { attempts=0; healthy=-1; }
        }
        static readonly int[] delays={5000,20000,60000};
        int attempts;
        long next=-1,healthy=-1;
        internal bool Waiting {get{return next>=0;}}
        internal bool Exhausted {get{return attempts==delays.Length && !Waiting;}}
        internal bool Due(long now,bool failed,bool connected) {
            if(!failed) {
                next=-1;
                if(!connected) healthy=-1;
                else if(healthy<0) healthy=now;
                else if(now-healthy>=60000) attempts=0;
                return false;
            }
            healthy=-1;
            if(Exhausted) return false;
            if(!Waiting) next=now+delays[attempts];
            if(now<next) return false;
            attempts++;
            next=-1;
            return true;
        }
    }
    readonly Dictionary<string,ReceiverRetry> retries=new Dictionary<string,ReceiverRetry>();
    async Task MaintainReceivers() {
        if(!book.Monitor || memory.Pending || memoryNotice.HasValue) return;
        if(System.Threading.Interlocked.Exchange(ref networkRestored,0)!=0)
            foreach(var state in retries.Values) state.Reconnected();
        foreach(var item in book.Items) {
            if(item.Id==book.Current) continue;
            Push110 session;
            bool known=sessions.TryGetValue(item.Id,out session);
            if(known && !session.RetryReceiver) continue;
            ReceiverRetry retry;
            if(!retries.TryGetValue(item.Id,out retry)) continue;
            if(!retry.Due(memoryClock.ElapsedMilliseconds,!known || session.Child.HasExited,known && session.Connected)) continue;
            try {
                if(known) await Stop(item);
                if(!closeRequested && book.Monitor) await Background(item,true);
            } catch(Exception ex) { DesktopLog.Fault("receiver retry",ex); }
            // Never start several JVMs in a single timer tick.
            return;
        }
    }
    bool offerResume;
    long healthySince=-1,lastSample=-1000;
    internal static bool CanResume(ulong total,ulong used,int count) {
        return total>used && count>1 && total-used>=MemoryGuard.Threshold(total)+
            (ulong)Math.Max(2,count-1)*(192UL<<20);
    }
    async Task OfferResume() {
        long now=memoryClock.ElapsedMilliseconds;
        if(!offerResume || book.Monitor || now-lastSample<1000) return;
        if(now-lastSample>3500) healthySince=-1;
        lastSample=now;
        ulong total,used;
        if(!DesktopLog.PhysicalMemory(out total,out used) || !CanResume(total,used,book.Items.Count)) {
            healthySince=-1; return;
        }
        if(healthySince<0) healthySince=now;
        if(now-healthySince<30000) return;
        offerResume=false;
        if(!Confirm("Память освободилась. Возобновить отслеживание остальных ресторанов?") || closeRequested) return;
        try {
            book.Configure(book.WindowsAlerts,true,book.LimitGB,book.Volume);
            foreach(var item in book.Items.Where(x=>x.Id!=book.Current)) {
                if(closeRequested || !book.Monitor) break;
                await Background(item);
            }
        } catch(Exception ex) { Explain(ex); }
    }
    string Status(Restaurant item) {
        if(!book.Monitor && item.Id!=book.Current) return "Фоновый приём выключен";
        Push110 session;
        ReceiverRetry retry;
        if(retries.TryGetValue(item.Id,out retry) &&
           (!sessions.TryGetValue(item.Id,out session) || (session.RetryReceiver && session.Child.HasExited))) {
            if(retry.Waiting) return "Переподключение…";
            if(retry.Exhausted) return "Откройте профиль";
        }
        if(sessions.TryGetValue(item.Id,out session)) return session.RestartRequested?"Перезапуск…":session.Connection;
#if SR_PILOT
        return "Откройте профиль";
#else
        return File.Exists(Path.Combine(Data(item),"installer-of-record.properties"))?"Нет связи":"Нужна установка";
#endif
    }
    sealed class ReportedExit : Exception {}
    internal sealed class MemoryGuard {
        internal static ulong Threshold(ulong total) {
            return Math.Max(384UL<<20,Math.Min(total/20,1024UL<<20));
        }
        long last=-1000;
        int consecutive;
        internal bool Pending { get { return consecutive>0; } }
        internal bool Due(long now) { return now-last>=1000; }
        internal void Reset() { last=-1000; consecutive=0; }
        internal bool Observe(long now,ulong total,ulong used) {
            if(total==0 || used>total || total-used>Threshold(total)) {
                consecutive=0; last=now;
                return false;
            }
            if(consecutive>0 && !Due(now)) return false;
            if(now-last>3500) consecutive=0;
            last=now;
            return ++consecutive>=3;
        }
    }
    internal static bool ReleaseMemory(ProfileBook data,IEnumerable<Push110> running) {
        // The active id can change during a switch. Only stop receiver processes.
        foreach(var session in running) if(session.IsReceiver) {
            try { session.RequestStop(); }
            catch(Exception ex) { DesktopLog.Fault("memory receiver stop",ex); }
        }
        return data.DisableForLowMemory();
    }
    void CheckMemory(bool beforeStart=false) {
        if(!book.Monitor || book.Items.Count<2) { memory.Reset(); return; }
        long now=memoryClock.ElapsedMilliseconds;
        if(!beforeStart && !memory.Due(now)) return;
        ulong total,used;
        DesktopLog.PhysicalMemory(out total,out used);
        if(!memory.Observe(now,total,used)) return;
        DesktopLog.Event("low memory available_mib="+((total-used)>>20)+" threshold_mib="+(MemoryGuard.Threshold(total)>>20));
        memory.Reset();
        memoryNotice=ReleaseMemory(book,sessions.Values);
        if(panel!=null && !panel.IsDisposed) panel.MonitorDisabled();
    }
    async Task CompleteMemoryStop() {
        bool saved=memoryNotice.Value;
        memoryNotice=null;
        bool stopped=true;
        foreach(var session in sessions.Values.Where(x=>x.IsReceiver).ToArray()) {
            try { await Stop(session.Item); }
            catch(Exception ex) { stopped=false; DesktopLog.Fault("memory receiver cleanup",ex); }
        }
        if(!closeRequested && !exiting) {
            panel.RefreshRows();
            retries.Clear();
            offerResume=stopped;
            healthySince=-1;
            panel.MemoryNotice(saved,stopped);
        }
    }
    static void Explain(Exception ex) {
        if(ex is ReportedExit) return;
        DesktopLog.Fault("profiles",ex);
        string reason=ex is ManagementException || ex is System.Runtime.InteropServices.COMException?
            "Не удалось проверить занятые профили через WMI. Обратитесь к администратору. Код "+ex.HResult:
            ex is InvalidDataException?ex.Message:"Проверьте доступ к папке и свободное место. Код "+ex.HResult;
        MessageBox.Show(reason,"Профили SR Desktop",MessageBoxButtons.OK,MessageBoxIcon.Warning);
    }
    long nextProbe;
    int stalled;
    bool warned;
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr SendMessageTimeout(IntPtr window,uint message,IntPtr w,IntPtr l,uint flags,uint ms,out IntPtr result);
    async Task CheckWindow(Push110 live) {
        long now=memoryClock.ElapsedMilliseconds;
        if(now<nextProbe) return;
        nextProbe=now+10000;
        IntPtr window=live.AppWindow;
        if(window==IntPtr.Zero) return;
        bool responsive=await Task.Run(delegate {
            IntPtr result;
            return SendMessageTimeout(window,0,IntPtr.Zero,IntPtr.Zero,2,1500,out result)!=IntPtr.Zero;
        });
        if(responsive) {stalled=0;warned=false;return;}
        if(++stalled<3 || warned || closeRequested || live.Child.HasExited || live.AppWindow!=window) return;
        warned=true;
        if(!Confirm("СмартРезерв не отвечает. Попробовать закрыть окно и открыть профиль заново? Несохранённые изменения могут пропасть.")) return;
        try {
            await CheckPermission(live);
            // WM_CLOSE can sit in a blocked message queue past the usual stop timeout.
            // Remember consent on this session only, until its process actually exits.
            if(!closeRequested && live.AppWindow==window) live.RequestRestart(window);
        } catch(Exception error) {
            warned=false; stalled=0;
            Explain(error);
        }
    }
    async void Check(object sender,EventArgs e) {
        if(exiting) return;
        // Modal windows and update operations keep pumping the UI timer. Signal
        // receivers immediately, but let the current operation finish before cleanup.
        if(initialized && !closeRequested) CheckMemory();
        if(busy) return;
        busy=true;
        bool fatal=false;
        try {
            if(closeRequested) { await Finish(); return; }
            if(!initialized) {
                initialized=true;
#if SR_PILOT
                await Task.Run((Action)CheckAllIdle);
#endif
                Restaurant target=book.Find(book.Current);
                Exception failure=null;
                try {
                    budget=StoreJob.ProfileBudget(book.LimitGB);
                    if(!await Open(target)) { await Finish(); return; }
                } catch(Exception ex) {failure=ex;}
                if(failure!=null && book.LimitGB!=0 && (budget==null || frame!=null) &&
                    Confirm("Не удалось открыть профиль. Повторить запуск без ограничения памяти и сохранить этот выбор?")) {
                    await Stop(target);
                    book.Configure(book.WindowsAlerts,book.Monitor,0,book.Volume);
                    if(budget!=null) budget.Dispose();
                    budget=null;
                    if(!await Open(target)) { await Finish(); return; }
                } else if(failure!=null) {
                    Explain(failure);
                    if(book.LimitGB!=0 && budget==null) {code=1; await Finish(); return;}
                    await Stop(target);
                    var fallback=book.Items.FirstOrDefault(x=>x!=target && Desktop.Ready(Data(x)));
                    if(fallback==null || !Confirm("Открыть профиль «"+fallback.Name+"»?") || !await Open(fallback)) {
                        code=1; await Finish(); return;
                    }
                }
#if !SR_PILOT || (SR_API && !SR_API_VM216)
                DesktopUpdate.Check(false);
#endif
                foreach(var item in book.Items.Where(x=>x.Id!=book.Current)) await Background(item);
            }
            var live=sessions[book.Current];
            if(live.Child.HasExited) {
                if(live.RestartRequested) {
                    if(await Open(live.Item,true)) return;
                } else if(UnexpectedExit(live.Child,closeRequested || exiting)) {
                    if(Confirm("Окно СмартРезерва неожиданно закрылось. Открыть этот профиль снова?")) {
                        await Stop(live.Item);
                        if(await Open(live.Item,true)) return;
                    } else {
                        code=4;
                        ProfilePanel.OfferCrash(DesktopLog.Report(),DateTime.Now);
                    }
                }
                await Finish(); return;
            }
            live.Child.Refresh();
            if(memoryNotice.HasValue) { await CompleteMemoryStop(); return; }
            await OfferResume();
            await MaintainReceivers();
            if(closeRequested || memoryNotice.HasValue) return;
            panel.RefreshRows();
            if(live.RestartRequested) return;
            await CheckWindow(live);
            if(!live.RestartRequested && !exiting && !closeRequested && live.AppWindow!=IntPtr.Zero)
                await CheckStore(live);
        } catch(Exception ex) { code=4; Explain(ex); fatal=true; }
        finally { busy=false; }
        if(fatal) await Finish();
    }
    Task<StoreVersion> checking;
    System.Threading.CancellationTokenSource storeTimeout;
    DateTime nextStoreCheck=DateTime.UtcNow;
    bool manualStore;
    StoreVersion pendingOffer;
    void SetOffer(StoreVersion version) {
        pendingOffer=version;
        if(panel!=null) panel.SetUpdateAvailable(version!=null);
    }
    async Task CheckStore(Push110 live) {
        if(checking==null) {
            if(!manualStore && DateTime.UtcNow<nextStoreCheck) return;
            storeTimeout=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(20));
            var token=storeTimeout.Token;
#if SR_API
            checking=Task.Run(()=>RuStoreApi.Fetch(token));
#else
            checking=Task.Run(()=>StoreVersion.Fetch(token));
#endif
            return;
        }
        if(!checking.IsCompleted) return;
        bool manual=manualStore;
        manualStore=false;
        nextStoreCheck=DateTime.UtcNow.AddHours(6);
#if SR_PILOT && !SR_API
        nextStoreCheck=DateTime.MaxValue;
#endif
        StoreVersion version;
        try { version=await checking; }
        catch(Exception ex) {
            DesktopLog.Fault("store check",ex);
            SetOffer(null);
#if SR_API && !SR_API_VM216
            if(manual && (ex is RuStoreApi.Unavailable || ex is OperationCanceledException)) version=null;
            else {
                if(manual) Explain(ex);
                return;
            }
#elif SR_API
            if(manual && MessageBox.Show("Не удалось проверить обновления. Повторить?","СмартРезерв",
                MessageBoxButtons.RetryCancel,MessageBoxIcon.Warning)==DialogResult.Retry) manualStore=true;
            return;
#elif SR_PILOT
            version=null;
#else
            if(MessageBox.Show("Не удалось проверить версию в RuStore. Повторить проверку?","Smart Reserve",
                MessageBoxButtons.RetryCancel,MessageBoxIcon.Warning)==DialogResult.Retry) manualStore=true;
            return;
#endif
        } finally {
            checking=null; storeTimeout.Dispose(); storeTimeout=null;
        }
        await OfferStore(live,version,manual);
    }
    async Task OfferStore(Push110 live,StoreVersion version,bool manual) {
#if SR_PILOT
        var local=await Task.Run(()=>StoreVersion.Read(SharedProbe.Store));
        if(live.Child.HasExited) return;
        if(local==null) throw new InvalidDataException("Установка из RuStore не найдена.");
#if SR_API
        SetOffer(version!=null && version.Needed(local)?version:null);
        if(version!=null && pendingOffer==null) {
            if(manual) MessageBox.Show("Установлена версия "+local.Name+". Обновлений нет.","СмартРезерв");
            return;
        }
        // Scheduled checks only light up the panel. Open the offer on user action.
        if(!manual || !Desktop.Ask(version,1,true) || live.Child.HasExited) return;
        var current=book.Find(book.Current);
        using(var progress=new Desktop(true)) {
            activeBatch=progress;
            try {
                progress.StartBatch(version??local);
                progress.Step("Все профили",1,1);
                using(var api=progress.ApiProgress()) {
                    bool manualInstall=version==null;
                    if(!manualInstall) {
                        try { await Task.Run(()=>api.Download(version)); }
#if !SR_API_VM216
                        catch(RuStoreApi.Unavailable) { manualInstall=true; }
#endif
                        catch(OperationCanceledException) { throw; }
                        if(closeRequested || live.Child.HasExited || progress.Cancelled) return;
                        progress.Hide();
                        if(manualInstall) {
                            if(!Desktop.Ask(null,1,true)) return;
                        } else if(!Confirm("Версия "+version.Name+" готова. Сохраните изменения.\n\nЗакрыть окно и установить обновление для всех профилей?")) return;
                        progress.Show();
                    }
                    var wait=Stopwatch.StartNew();
                    while(!live.Child.HasExited && await PendingPermission(live.Child.Id)) {
                        progress.WaitingPermission();
                        if(progress.Cancelled || closeRequested) return;
                        if(wait.Elapsed.TotalMinutes>=2)
                            throw new InvalidDataException("Ответьте на запрос разрешений и повторите обновление.");
                        await Task.Delay(500);
                    }
                    if(progress.Cancelled || closeRequested) return;
                    foreach(var item in book.Items.Where(x=>x!=current)) await Stop(item);
                    await Stop(current);
                    DropWindows();
                    R.Selected=SharedProbe.Owner;
                    await Task.Run(delegate {
                        CheckAllIdle();
                        SharedProbe.BeforeUpdate();
#if !SR_API_VM216
                        if(manualInstall) progress.ManualUpdate(api,local);
                        else
#endif
                            progress.CommitApi(api,local);
                    });
                    SetOffer(null);
                }
            } catch(OperationCanceledException) {DesktopLog.Event("api cancelled");}
              catch(Exception ex) {
                progress.Hide();
                Explain(ex);
                nextStoreCheck=DateTime.UtcNow.AddMinutes(5);
            } finally {
                activeBatch=null;
                progress.EndManualStore();
            }
        }
        if(closeRequested) return;
#else
        bool inspect=version==null || !version.Needed(local);
        if(inspect) {
            string web=version==null?"Сайт RuStore недоступен.":"На сайте RuStore указана версия "+version.Name+".";
            if(!Confirm("Установлена версия "+local.Name+". "+web+"\n\nПроверить обновление в приложении RuStore?\n\n"+
                "Сохраните изменения. Окно и фоновые уведомления временно закроются. "+
                "Магазин может скачать обновление. Для установки потребуется отдельное подтверждение.")) return;
        } else if(!Desktop.Ask(version,1,true)) return;
        if(live.Child.HasExited) return;
        var current=book.Find(book.Current);
        try {
            foreach(var item in book.Items.Where(x=>x!=current)) await Stop(item);
            await Stop(current);
            DropWindows();
            await Task.Run(delegate {
                CheckAllIdle();
                SharedProbe.BeforeUpdate();
            });
            R.Selected=SharedProbe.Owner;
            if(inspect) {
                using(var check=new Desktop(true)) version=await check.Discover(local);
                if(version==null) MessageBox.Show("Установлена версия "+local.Name+
                    ". Магазин пока не предложил обновление для этой установки. Проверьте позже.","СмартРезерв");
                else if(!Desktop.Ask(version,1,true)) version=null;
            }
            if(version!=null) {
                using(var progress=new Desktop(true)) {
                    progress.StartBatch(version);
                    progress.Step("Все профили",1,1);
                    bool changed=await progress.ApplyStoreUpdate(version);
                    await Task.Run(()=>SharedProbe.Verify(changed));
                }
            }
        } catch(OperationCanceledException) {DesktopLog.Event("pilot store cancelled");}
          catch(Exception ex) {Explain(ex);}
#endif
        if(!sessions.ContainsKey(current.Id) && !await Open(current,true)) {await Finish();return;}
        foreach(var item in book.Items.Where(x=>x!=current)) await Background(item);
#else
        var unknown=new List<string>();
        var targets=await Task.Run(()=>Outdated(book.Items,version,unknown));
        if(live.Child.HasExited) return;
        SetOffer(targets.Count==0?null:version);
        if(targets.Count==0) {
            if(manual || unknown.Count>0) MessageBox.Show(unknown.Count==0?"В карточке RuStore нет более новой версии для установленных профилей.":
                "Не удалось проверить профили\n"+String.Join("\n",unknown),"Smart Reserve");
            return;
        }
        if(!Desktop.Ask(version,targets.Count,targets.Contains(book.Find(book.Current))) || live.Child.HasExited) return;
        SetOffer(null);
        await UpdateProfiles(version,targets,unknown);
        if(!exiting && unknown.Count>0) await RestoreOffer(version);
#endif
    }
    async Task RestoreOffer(StoreVersion version) {
        var remaining=await Task.Run(()=>Outdated(book.Items,version,new List<string>()));
        SetOffer(remaining.Count==0?null:version);
    }
    internal static List<Restaurant> Outdated(IEnumerable<Restaurant> items,StoreVersion version,List<string> unknown) {
        var targets=new List<Restaurant>();
        foreach(var item in items) {
            try {
                if(version.Needed(StoreVersion.Read(Data(item)))) targets.Add(item);
            } catch(Exception ex) {
                DesktopLog.Fault("store local",ex);
                unknown.Add(item.Name);
            }
        }
        return targets;
    }
    internal static async Task RunQueue(Restaurant current,List<Restaurant> targets,List<string> failed,
        Func<bool> cancelled,Func<Restaurant,Task> apply,Func<Restaurant,Task> resume,Func<Task> resumeCurrent=null) {
        foreach(var item in targets.OrderByDescending(x=>x==current)) {
            if(cancelled()) {failed.Add(item.Name); continue;}
            try {await apply(item);}
            catch(Exception ex) {
                if(ex is OperationCanceledException && cancelled()) DesktopLog.Event("store update cancelled");
                else DesktopLog.Fault("store update",ex);
                failed.Add(item.Name);
            } finally {R.Selected=current.Id;}
            if(item!=current) await resume(item);
            else if(resumeCurrent!=null) await resumeCurrent();
        }
    }
#if !SR_API
    async Task UpdateProfiles(StoreVersion version,List<Restaurant> targets,List<string> failed) {
        var current=book.Find(book.Current);
        bool reopen=false;
        var results=new Dictionary<string,string>();
        int done=0;
        using(var progress=new Desktop(true)) {
            progress.StartBatch(version);
            // Stop only the receiver being updated. Other receivers stay connected.
            activeBatch=progress;
            try {
                await RunQueue(current,targets,failed,()=>progress.Cancelled || closeRequested,async item=>{
                    progress.Step(item.Name,++done,targets.Count);
                    results[item.Id]="не подтверждено";
                    await Stop(item);
                    if(item==current) {reopen=true; DropWindows();}
                    if(progress.Cancelled) {
                        results[item.Id]="отменено до установки";
                        throw new OperationCanceledException();
                    }
                    await Task.Run(()=>CheckIdle(item,false));
                    R.Selected=item.Id;
                    try {
                        bool updated=await progress.ApplyStoreUpdate(version);
                        results[item.Id]=updated?"обновлено":"уже актуально";
                        DesktopLog.Event(updated?"store version verified":"store version already current");
                    } catch(OperationCanceledException) {
                        results[item.Id]="отменено до установки";
                        throw;
                    }
                    catch(InvalidDataException error) {
                        if(error.Message==Desktop.StoreUnavailable) results[item.Id]="RuStore предлагает только «Открыть»";
                        throw;
                    }
                },item=>Background(item),async delegate {
                    // RunQueue has restored Selected. Open binds the app to its own
                    // data directory before another profile can change Selected.
                    if(!reopen || closeRequested) return;
                    progress.Hide();
                    if(!await Open(current,true)) {closeRequested=true;return;}
                    if(done<targets.Count && !progress.Cancelled) progress.Show();
                });
            } finally {activeBatch=null;}
        }
        if(closeRequested) {await Finish();return;}
        if(failed.Count>0 || book.Items.Count>1) {
            var rows=book.Items.Select(item=>item.Name+" — "+(results.ContainsKey(item.Id)?results[item.Id]:
                targets.Contains(item)?"пропущено после отмены":failed.Contains(item.Name)?"не удалось проверить":
                Desktop.Ready(Data(item))?"актуально":"нужна установка"));
            MessageBox.Show(String.Join("\n",rows)+(failed.Count>0?"\n\nПовторите проверку через меню в трее.":""),
                "Smart Reserve",MessageBoxButtons.OK,failed.Count>0?MessageBoxIcon.Warning:MessageBoxIcon.Information);
        }
    }
#endif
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
    async Task Background(Restaurant item,bool retrying=false) {
        if(closeRequested || exiting || !book.Monitor || sessions.ContainsKey(item.Id)) return;
        if(!retrying) retries[item.Id]=new ReceiverRetry();
        try {
            var start=await Task.Run(delegate {
                string path=Data(item);
                if(!Directory.Exists(path)) return null;
                R.Safe(path);
#if SR_PILOT
                var app=Desktop.LocalApp(SharedProbe.Store);
#else
                var app=StoreVersion.Read(path)==null?null:R.Installed(path);
#endif
                if(app==null) return null;
                CheckIdle(item,false);
                return ReceiverStart(item,app);
            });
            if(start==null || !book.Monitor) return;
            // Avoid launching another JVM during the confirmation interval.
            CheckMemory(true);
            for(int i=0;memory.Pending && i<3 && !closeRequested;i++) {
                await Task.Delay(1000);
                CheckMemory(true);
            }
            if(!book.Monitor || memory.Pending || closeRequested || exiting) return;
            start.EnvironmentVariables["WINAPK_SR_VOLUME"]=soundKey;
            var listener=StartSession(start,item,true,IntPtr.Zero);
            listener.OnOpen=delegate { Command("select",item); };
            sessions.Add(item.Id,listener);
            DesktopLog.SampleSoon();
        } catch(Exception ex) {
            if(retrying) DesktopLog.Fault("receiver restart",ex);
            else Explain(ex);
        }
    }
    Push110 StartSession(ProcessStartInfo start,Restaurant item,bool receiver,IntPtr parent) {
#if SR_PILOT
        SharedProbe.Attach(item,start,receiver);
        try {return new Push110(start,item,receiver,book,parent,budget);}
        catch {SharedProbe.Detach(item);throw;}
#else
        return new Push110(start,item,receiver,book,parent,budget);
#endif
    }
    async Task Stop(Restaurant item) {
        Push110 session;
        if(!sessions.TryGetValue(item.Id,out session)) return;
        await StopSession(session);
        sessions.Remove(item.Id);
        session.Dispose();
#if SR_PILOT
        SharedProbe.Detach(item);
#endif
    }
#if SR_PILOT
    static Task<bool> PendingPermission(int pid) {
        return Task.Run(delegate {
            var query=new ObjectQuery("SELECT ProcessId FROM Win32_Process WHERE Name='Win.apk.exe' AND ParentProcessId="+pid);
            using(var search=new ManagementObjectSearcher(new ManagementScope(),query,
                    new EnumerationOptions {Timeout=TimeSpan.FromSeconds(4)}))
            using(var result=search.Get()) return result.Count!=0;
        });
    }
#endif
    static Task CheckPermission(Push110 session) {
#if SR_PILOT
        if(!session.IsReceiver && !session.Child.HasExited) return RequirePermissionAnswer(session.Child.Id);
#endif
        return Task.FromResult(false);
    }
#if SR_PILOT
    static async Task RequirePermissionAnswer(int pid) {
        if(await PendingPermission(pid))
            throw new InvalidDataException("Сначала ответьте на запрос разрешений СмартРезерва. Затем повторите действие.");
    }
#endif
    internal static async Task StopSession(Push110 session) {
        var elapsed=Stopwatch.StartNew();
        DesktopLog.Event("profile stopping");
        await CheckPermission(session);
        session.RequestStop();
        if(!await Task.Run(()=>session.WaitForStop()))
            throw new InvalidDataException("Окно профиля ещё открыто. Завершите действие в нём и повторите.");
        session.Collect();
        DesktopLog.Event("profile stopped ms="+elapsed.ElapsedMilliseconds);
    }
    void DropWindows() {
        if(frame!=null) {
            if(frame.IsHandleCreated) {
                maximized=frame.WindowState==FormWindowState.Maximized;
                normal=frame.WindowState==FormWindowState.Normal?frame.Bounds:frame.RestoreBounds;
            }
            frame.Dispose(); frame=null; panel=null;
        }
        if(panel!=null) { panel.Dispose(); panel=null; }
        if(splash!=null) { splash.Dispose(); splash=null; }
    }
    async Task<bool> Open(Restaurant item,bool returning=false) {
        stalled=0; warned=false; nextProbe=memoryClock.ElapsedMilliseconds+10000;
        retries.Remove(item.Id);
        var opening=Stopwatch.StartNew();
        DesktopLog.Event("profile open returning="+returning);
        await Stop(item);
        DropWindows();
        await Task.Run(delegate { Desktop.CheckSystem(); CheckIdle(item,false); });
        DesktopLog.Event("profile idle ms="+opening.ElapsedMilliseconds);
        splash=Desktop.Prepare(item.Id,returning || item.Id!=book.Current ? item.Name : null,returning,book);
        if(splash==null) { DesktopLog.Event("profile cancelled"); return false; }
        panel=new ProfilePanel(book,Status);
        panel.Command=Command;
        frame=new DesktopFrame(panel,item.Name,normal,maximized);
#if SR_PILOT
        frame.Text=PilotTitle(item);
#endif
        frame.FormClosing+=delegate(object sender,FormClosingEventArgs e) {
#if SR_PILOT
            // WM_CLOSE without a preceding SC_CLOSE is reported as TaskManagerClosing.
            if(e.CloseReason!=CloseReason.UserClosing && e.CloseReason!=CloseReason.TaskManagerClosing) return;
#else
            if(e.CloseReason!=CloseReason.UserClosing) return;
#endif
            e.Cancel=true;
            if(busy) {
                closeRequested=true;
                if(activeBatch!=null) activeBatch.Close();
            }
            else Command("close",item);
        };
        var start=splash.AppLaunch(item);
#if (SR_API && !SR_API_VM216) || SR_SHARED_STORE
        R.ConfigureFramework(start);
#elif SR_API
        start.EnvironmentVariables["MACAPK_JVM_OPTS"]="-Xms32m -XX:MinHeapFreeRatio=20 -XX:MaxHeapFreeRatio=40";
#endif
        start.EnvironmentVariables["WINAPK_SR_VOLUME"]=soundKey;
        frame.Embed(start);
        var session=StartSession(start,item,false,frame.Surface.Handle);
        session.OnOpen=frame.BringBack;
        session.OnSelect=selected=>Command("select",selected);
        session.OnStoreCheck=delegate { manualStore=true; };
        sessions.Add(item.Id,session);
        var elapsed=Stopwatch.StartNew();
        while(!session.Child.HasExited && elapsed.Elapsed.TotalSeconds<90) {
            session.Child.Refresh();
            var window=session.AppWindow;
            if(frame.Present(window)) {
#if !SR_PILOT || (SR_API && !SR_API_VM216)
                DesktopUpdate.Attach(frame);
#endif
                DesktopLog.Event("app window engine_ms="+elapsed.ElapsedMilliseconds+" open_ms="+opening.ElapsedMilliseconds);
                DesktopLog.SampleSoon();
                book.Select(item.Id,book.Folded);
                Desktop.AppStarted(session.Child,true);
                panel.SetUpdateAvailable(pendingOffer!=null);
                panel.Rebuild();
                return true;
            }
            await Task.Delay(150);
        }
        DesktopLog.Event(session.Child.HasExited?"app early exit":"app window timeout");
        if(UnexpectedExit(session.Child,closeRequested || exiting)) {
            ProfilePanel.OfferCrash(DesktopLog.Report(),DateTime.Now);
            throw new ReportedExit();
        }
        throw new InvalidDataException("Окно СмартРезерва не открылось. Проверьте подключение и повторите запуск.");
    }
    async Task<bool> Switch(Restaurant next,bool removing) {
        Restaurant old=book.Find(book.Current);
        if(old==next || !Confirm("Переключиться на профиль «"+next.Name+"»?")) return false;
        frame.Hide();
        try { await Stop(old); }
        catch { if(!frame.IsDisposed) frame.Show(); throw; }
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
        return MessageBox.Show(frame,text,"SR Desktop",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    }
    async Task Remove(Restaurant item) {
        if(book.Items.Count==1) throw new InvalidDataException("Последний профиль удалить нельзя.");
        if(!Confirm("Удалить профиль «"+item.Name+"»?\n\nНа этом компьютере будут удалены вход, данные приложения и магазина этого профиля. Уведомления прекратятся. Восстановить локальные данные будет нельзя.")) return;
        if(item.Id==book.Current && !await Switch(book.Items.First(x=>x!=item),true)) return;
        await Stop(item);
        System.Runtime.ExceptionServices.ExceptionDispatchInfo failure=null;
        try {
            panel.Enabled=false;
            await Task.Run(delegate { CheckIdle(item,true); book.DeleteInactive(item); });
        } catch(Exception ex) { failure=System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex); }
        finally { panel.Enabled=true; }
        if(failure!=null) { await Background(item); failure.Throw(); }
    }
    async Task Settings() {
        bool alerts,monitor;
        int limit,volume;
        bool oldAlerts=book.WindowsAlerts;
        try {
#if SR_PILOT
            string appVersion=SharedProbe.Version;
#else
            var installed=StoreVersion.Read(Data(book.Items.Single(x=>x.Id==book.Current)));
            string appVersion=installed==null?null:installed.Name;
#endif
            if(!panel.AskSettings(out alerts,out monitor,out limit,out volume,SetVolume,appVersion)) return;
            if(memoryNotice.HasValue) monitor=false;
            foreach(var session in sessions.Values) session.Collect();
            book.Configure(alerts,monitor,limit,volume);
            offerResume=false;
            if(!monitor) {memory.Reset(); retries.Clear();}
        } finally { SetVolume(book.Volume); }
        bool changed=alerts!=oldAlerts;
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
            if(action=="close") { await Stop(item); await Finish(); return; }
            if(action=="update") {
#if SR_API
                if(pendingOffer!=null) await OfferStore(sessions[book.Current],pendingOffer,true);
#elif SR_PILOT
                manualStore=true;
#else
                if(pendingOffer!=null) await OfferStore(sessions[book.Current],pendingOffer,false);
#endif
                return;
            }
            if(action=="fold") book.Select(book.Current,!book.Folded);
            else if(action=="feedback") panel.FeedbackDialog();
            else if(action=="settings") await Settings();
            else if(action=="delete") {
                await Remove(item);
#if !SR_PILOT
                if(!exiting && pendingOffer!=null) await RestoreOffer(pendingOffer);
#endif
            }
            else if(action=="select") await Switch(item,false);
            else {
                string model;
                var value=panel.AskName(item,out model);
                if(value==null) return;
                if(action=="add") {
                    var created=book.Add(value,model,panel.ConfirmProfileLoad);
                    if(created==null) return;
                    await Switch(created,false);
                } else if(action=="edit") {
                    book.Rename(item,value,model);
#if SR_PILOT
                    if(item.Id==book.Current) frame.Text=PilotTitle(item);
#else
                    if(item.Id==book.Current) frame.Text="СмартРезерв · "+item.Name;
#endif
                    if(sessions.ContainsKey(item.Id)) sessions[item.Id].Renamed();
                }
            }
        } catch(Exception ex) { Explain(ex); }
        finally {
            busy=false;
            if(!exiting && panel!=null && !panel.IsDisposed) panel.Rebuild();
        }
    }
    static async void ReleaseCheck(Task check,System.Threading.CancellationTokenSource timeout) {
        try {await check.ConfigureAwait(false);}
        catch(Exception ex) {DesktopLog.Fault("store check stopped",ex);}
        finally {timeout.Dispose();}
    }
    async Task Finish() {
        if(exiting) return;
        exiting=true; tick.Stop();
        if(storeTimeout!=null) {
            storeTimeout.Cancel();
            var timeout=storeTimeout;
            ReleaseCheck(checking,timeout);
        }
        foreach(var session in sessions.Values.ToArray()) {
            try { await Stop(session.Item); }
            catch(Exception ex) { Explain(ex); code=4; }
        }
        DropWindows();
        ExitThread();
    }
    protected override void Dispose(bool disposing) {
        if(disposing) {
            if(networkWatch) NetworkChange.NetworkAvailabilityChanged-=NetworkChanged;
            tick.Dispose();
            level.Dispose(); sound.Dispose();
            if(budget!=null) budget.Dispose();
            foreach(var session in sessions.Values) session.Dispose();
#if SR_PILOT
            SharedProbe.ReleaseCode();
#endif
            DropWindows();
        }
        base.Dispose(disposing);
    }
}
