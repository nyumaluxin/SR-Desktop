using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// Only known marker codes are logged by Desktop. Never forward Android text.
internal sealed class Push110 : ApplicationContext {
    internal static readonly string[] Keys = {
        "LOGIN","LOGIN_ERROR","PUSH","DISPATCH","BROADCAST","BROADCAST_ERROR",
        "NOTIFY","BLOCKED","CHANNEL_OFF","EMPTY","QUIET","NEW","CANCEL","OTHER",
        "READY","CONNECTED","DISCONNECTED","REQUEST","SHOWN","FAILED","READ_ERROR","CLICK","OUTPUT","MARKER",
        "FCM_NEW","FCM_CANCEL","FCM_OTHER","DIRECT","SOUND","SOUND_ERROR"
    };
    readonly int[] counts = new int[Keys.Length];
    readonly NotifyIcon icon = new NotifyIcon();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    readonly Process child;
    readonly bool control;
    readonly bool receiver;
    volatile bool online, missingRegistration;
#if SR_PROFILES
    // Written only by Receive. Keep lifetime counters intact for diagnostics.
    volatile int disconnectsSinceLogin;
#endif
    long stopping;
#if SR_PROFILES
    internal readonly Restaurant Item;
    internal bool RetryReceiver { get { return receiver && !missingRegistration && Read("BLOCKED")==0 && Read("CHANNEL_OFF")==0; } }
    internal bool Connected { get { return online; } }
    internal bool IsReceiver { get { return receiver; } }
    internal Action OnOpen, OnStoreCheck;
    internal Action<Restaurant> OnSelect;
    readonly ProfileBook book;
    int recorded;
    // One transport only. Android NEW can be a second report of the same delivery.
    internal void Collect() {
        int total=Read("FCM_NEW");
        if(receiver && book.Monitor) Item.Bookings+=total-recorded;
        recorded=total;
    }
    internal void ClearAlerts() {
        pending=0; banners.Clear(); overflow=false;
        ReleaseBanner();
        prevNew=Read("NEW"); prevCancel=Read("CANCEL"); prevOther=Read("OTHER");
        fNew=Read("FCM_NEW"); fCancel=Read("FCM_CANCEL"); fOther=Read("FCM_OTHER");
    }
    // Process.MainWindowHandle can point to a caption tooltip.
    delegate bool VisitWindow(IntPtr window,IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(VisitWindow visit,IntPtr data);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,System.Text.StringBuilder name,int size);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h,int msg,IntPtr w,IntPtr l);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent,IntPtr previous,string name,string title);
    readonly IntPtr embedded;
    IntPtr host;
    internal static bool IsAppWindow(IntPtr h,int process) {
        int pid;
        if(h==IntPtr.Zero || GetWindowThreadProcessId(h,out pid)==0 || pid!=process) return false;
        var name=new System.Text.StringBuilder(64);
        return GetClassName(h,name,name.Capacity)>0 && name.ToString()=="WinApkAppWindow";
    }
    internal IntPtr AppWindow { get {
        if(receiver || child.HasExited) return IntPtr.Zero;
        if(IsAppWindow(host,child.Id)) return host;
        if(embedded!=IntPtr.Zero) {
            host=FindWindowEx(embedded,IntPtr.Zero,"WinApkAppWindow",null);
            if(IsAppWindow(host,child.Id)) return host;
            // A runtime that failed to embed can still be closed via RequestStop.
            if(child.MainWindowHandle==IntPtr.Zero) return IntPtr.Zero;
        }
        host=IntPtr.Zero;
        EnumWindows(delegate(IntPtr h,IntPtr data) {
            if(!IsWindowVisible(h) || !IsAppWindow(h,child.Id)) return true;
            host=h; return false;
        },IntPtr.Zero);
        return host;
    } }
    internal Process Child { get { return child; } }
    internal string Connection { get {
        if(missingRegistration) return "Откройте профиль";
        if(Read("BLOCKED")>0 || Read("CHANNEL_OFF")>0) return "Уведомления выключены";
        if(child.HasExited || Read("READ_ERROR")>0) return "Приём остановлен";
        if(online) return "На связи";
        return Read("DISCONNECTED")==0 && Read("LOGIN_ERROR")==0 &&
            Stopwatch.GetTimestamp()-started<30*Stopwatch.Frequency ? "Подключение…" : "Нет связи";
    } }
    string Caption { get { return "СмартРезерв · "+Item.Name; } }
    internal void Renamed() { titled=IntPtr.Zero; icon.Text=Caption; }
    internal bool RestartRequested {get;private set;}
    internal void RequestRestart(IntPtr window) {
        if(RestartRequested || receiver || child.HasExited || !IsAppWindow(window,child.Id)) return;
        if(!PostMessage(window,0x0010,IntPtr.Zero,IntPtr.Zero))
            throw new InvalidDataException("Не удалось закрыть окно. Повторите попытку.");
        RestartRequested=true;
    }
    internal void RequestStop() {
        if (receiver) StopReceiver();
        else {
            var h=AppWindow;
            if(h!=IntPtr.Zero) PostMessage(h,0x0010,IntPtr.Zero,IntPtr.Zero);
        }
    }
    internal bool WaitForStop() {
        if(!child.WaitForExit(10000)) return false;
        // Process exit precedes EOF on the reader thread. Drain the last
        // receiver events off the UI thread before collecting the badge.
        if(!reader.Join(3000)) {
            DesktopLog.Fault(receiver?"receiver drain timeout":"app drain timeout");
            return false;
        }
        return true;
    }
    // The foreground window owns the only visible icon. The current banner
    // can belong to any restaurant, including a background receiver.
    static Push110 showing,trayOwner;
    static void BannerClicked() {
        var source=showing;
        if(source==null || source.disposed) return;
        source.ReleaseBanner();
        source.Add("CLICK");
        source.Restore();
    }
#else
    static readonly string Caption =
#if SR_PROBE
        "СмартРезерв · Тест " + Trial110.Slot;
#else
        "СмартРезерв";
#endif
#endif
#if !SR_PROFILES
    readonly MemoryMappedFile map;
    readonly MemoryMappedViewAccessor view;
#endif
    readonly Thread reader;
    int sent;
#if !SR_PROFILES
    int ended, exitCode;
#endif
    bool disposed;
    long started = Stopwatch.GetTimestamp();
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr hwnd, int command);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
#if SR_PROBE || SR_PROFILES
    // Both trays run on their own UI threads. Never wait on the other tray's UI.
    readonly Mutex bannerSlot = new Mutex(false, @"Local\SmartReserve110.Banner");
    readonly System.Collections.Generic.Queue<string> banners = new System.Collections.Generic.Queue<string>();
    bool ownsBanner;
    long releaseAt;
    bool overflow;

    void ReleaseBanner() {
        if (!ownsBanner) return;
        ownsBanner=false;
#if SR_PROFILES
        showing=null;
#endif
        bannerSlot.ReleaseMutex();
    }

    void PumpBanners() {
        if (ownsBanner) {
            // Explorer can omit the close callback (for example, after a restart).
            if (Stopwatch.GetTimestamp()>=releaseAt) ReleaseBanner();
            return;
        }
        if (banners.Count==0 && !overflow) return;
#if SR_PROFILES
        if(showing!=null || trayOwner==null || !trayOwner.icon.Visible) return;
#endif
        try { ownsBanner=bannerSlot.WaitOne(0); }
        catch (AbandonedMutexException) { ownsBanner=true; }
        if (!ownsBanner) return;
#if SR_PROFILES
        showing=this;
#endif
        releaseAt=Stopwatch.GetTimestamp()+12*Stopwatch.Frequency;
        string message;
        if (banners.Count!=0) message=banners.Dequeue();
        else { overflow=false; message="Есть ещё события. Проверьте список бронирований."; }
        if (!ShowBanner(message)) ReleaseBanner();
    }

    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr hwnd,uint msg,IntPtr w,string text,uint flags,uint ms,out IntPtr result);
    IntPtr titled;
#endif

#if SR_DESKTOP
    string label;
#endif
    void Add(string key) {
        int index=Array.IndexOf(Keys,key);
        int total=Interlocked.Increment(ref counts[index]);
#if SR_DESKTOP
        if(key=="OUTPUT" || key=="MARKER") return;
        string code=label+" "+Keys[index]+" count="+total;
        if(key.EndsWith("_ERROR",StringComparison.Ordinal) || key=="FAILED") DesktopLog.Fault(code);
        else DesktopLog.Event(code);
#endif
    }
    int Read(string key) { return Volatile.Read(ref counts[Array.IndexOf(Keys,key)]); }

    void Receive() {
        // Bound the parser even for an unbroken line. Ignore all app logs.
        const string marker = "[W] SR110: ";
        byte[] buf = new byte[4096];
        char[] line = new char[80];
        int size = 0;
        try {
            using(var stream = child.StandardError.BaseStream) {
            int n;
            while ((n = stream.Read(buf,0,buf.Length)) > 0) {
                Add("OUTPUT");
                for (int i=0; i<n; ++i) {
                    char ch = (char)buf[i];
                    if (ch == '\n') {
                        if (size > marker.Length && size < line.Length) {
                            var s = new string(line,0,size).TrimEnd('\r');
                            if (s.StartsWith(marker,StringComparison.Ordinal)) {
                                Add("MARKER");
                                string key = s.Substring(marker.Length);
                                if (key=="LOGIN") {
#if SR_PROFILES
                                    disconnectsSinceLogin=0;
#endif
                                    online=true;
                                }
#if SR_PROFILES
                                // A rejected login also ends the connection. Count that attempt once.
                                if(key=="DISCONNECTED" && disconnectsSinceLogin<4) disconnectsSinceLogin++;
#endif
                                if (key=="DISCONNECTED" || key=="LOGIN_ERROR") online=false;
                                if (key=="NO_REGISTRATION") {
                                    missingRegistration=true;
#if SR_DESKTOP
                                    DesktopLog.Event(label+" NO_REGISTRATION");
#endif
                                }
                                int index = Array.IndexOf(Keys,key);
                                if ((index >= 0 && index < Array.IndexOf(Keys,"REQUEST")) ||
                                    (index >= Array.IndexOf(Keys,"FCM_NEW") && index < Array.IndexOf(Keys,"DIRECT")))
                                    Add(Keys[index]);
                            }
                        }
                        size=0;
                    } else if (size < line.Length) line[size++]=ch;
                }
            }
            }
        } catch (IOException) { Add("READ_ERROR"); }
          catch (ObjectDisposedException) { Add("READ_ERROR"); }
    }

    void Restore() {
#if SR_PROFILES
        if(OnOpen!=null) { OnOpen(); return; }
        if(receiver) return;
#endif
        if (child.HasExited) return;
        child.Refresh();
#if SR_PROFILES
        IntPtr h=AppWindow;
#else
        IntPtr h = child.MainWindowHandle;
#endif
        if (h == IntPtr.Zero) return;
        if (IsIconic(h)) ShowWindowAsync(h,9);
        SetForegroundWindow(h);
    }

    void StopReceiver() {
        if (stopping!=0 || child.HasExited) return;
#if SR_DESKTOP
        DesktopLog.Event(label+" receiver stopping");
#endif
        stopping=Stopwatch.GetTimestamp();
        try { child.StandardInput.Close(); }
        catch (IOException) { Add("READ_ERROR"); }
    }

#if SR_PROFILES
    internal Push110(ProcessStartInfo start,Restaurant item,bool listen,ProfileBook settings,IntPtr parent=default(IntPtr),Microsoft.Win32.SafeHandles.SafeFileHandle budget=null) {
        embedded=parent;
        book=settings;
        Item=item;
        receiver=listen;
        control=false;
#else
    Push110(ProcessStartInfo start, bool test, bool listen) {
        receiver=listen;
        control=test;
        map=MemoryMappedFile.CreateNew(@"Local\SR110Push-" + Process.GetCurrentProcess().Id, counts.Length*4);
        view=map.CreateViewAccessor();
#endif
#if SR_DESKTOP
        icon.Icon=Desktop.Branding.Tray;
#else
        icon.Icon=SystemIcons.Information;
#endif
        icon.Text=Caption+" · уведомления";
#if SR_PROFILES
        icon.BalloonTipShown += delegate { if(showing!=null) showing.Add("SHOWN"); };
        icon.BalloonTipClosed += delegate { if(showing!=null) showing.ReleaseBanner(); };
        icon.BalloonTipClicked += delegate { BannerClicked(); };
#else
        icon.BalloonTipShown += delegate { Add("SHOWN"); };
#if SR_PROBE || SR_PROFILES
        icon.BalloonTipClosed += delegate { ReleaseBanner(); };
        icon.BalloonTipClicked += delegate { ReleaseBanner(); };
#endif
        icon.BalloonTipClicked += delegate { Add("CLICK"); Restore(); };
#endif
        icon.DoubleClick += delegate { Restore(); };
        var menu=new ContextMenuStrip();
#if SR_PROFILES
        if(!receiver) {
            menu.Items.Add("Открыть СмартРезерв",null,delegate { Restore(); });
            var switcher=new ToolStripMenuItem("Профили");
            menu.Items.Add(switcher);
            menu.Opening+=delegate {
                while(switcher.DropDownItems.Count!=0) switcher.DropDownItems[0].Dispose();
                switcher.Visible=book.Items.Count>1;
                foreach(var restaurant in book.Items) {
                    var entry=restaurant;
                    var row=new ToolStripMenuItem(entry.Name.Replace("&","&&")) {Checked=entry==Item};
                    row.Click+=delegate {
                        if(entry==Item) Restore();
                        else if(OnSelect!=null) OnSelect(entry);
                    };
                    switcher.DropDownItems.Add(row);
                }
            };
        }
#else
        if (receiver) menu.Items.Add("Остановить приёмник · "+Caption,null,delegate { StopReceiver(); });
        else menu.Items.Add("Открыть СмартРезерв",null,delegate { Restore(); });
#endif
#if SR_DESKTOP
#if SR_PROFILES
        if(!receiver) menu.Items.Add("Проверить обновления СмартРезерва…",null,delegate {
            if(OnStoreCheck!=null) OnStoreCheck();
        });
#if !SR_PILOT || (SR_API && !SR_API_VM216)
        DesktopUpdate.AddMenu(menu);
#endif
#endif
        menu.Items.Add("Сохранить журнал…    Ctrl+S",null,delegate { DesktopLog.Save(); });
#endif
        menu.Items.Add("Счётчики уведомлений",null,delegate {
            MessageBox.Show("Получено через FCM — " + Read("PUSH") + "\nПередано Android — " + Read("BROADCAST")
                + "\nЗапросы уведомлений — " + Read("NOTIFY") + "\nБаннеры отправлены — " + Read("REQUEST")
                + "\nWindows сообщила о показе — " + Read("SHOWN"), Caption);
        });
        icon.ContextMenuStrip=menu;
        start.RedirectStandardError=true;
        start.EnvironmentVariables["SR110_TRAY"]="1";
        start.EnvironmentVariables["MACAPK_LOG_LEVEL"]="5";
#if SR_PROFILES
        child=StoreJob.StartProfile(start,budget);
#else
        child=Process.Start(start);
#endif
#if SR_DESKTOP
        label=DesktopLog.Track(child,receiver?"receiver":"app");
        if(!receiver) Desktop.RuntimeStarted(child.Id);
#endif
        reader=new Thread(Receive) { IsBackground=true };
        reader.Start();
#if SR_PROFILES
        if(!receiver) {
            trayOwner=this;
            icon.Visible=true;
        }
#else
        icon.Visible=true;
#endif
        timer.Interval=250;
        timer.Tick += Tick;
        timer.Start();
    }

    int prevNew, prevCancel, prevOther, prevNotify, fNew, fCancel, fOther;
    int pending;
    long deadline;
#if SR_DESKTOP
    // WinForms only exposes the stock ToolTipIcon values. Modify the same tray
    // entry so clicks and balloon lifecycle messages still reach NotifyIcon.
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Balloon {
        internal int size;
        internal IntPtr window;
        internal int id,flags,callback;
        internal IntPtr icon;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] internal string tip;
        internal int state,mask;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] internal string text;
        internal int timeout;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)] internal string title;
        internal int style;
        internal Guid guid;
        internal IntPtr image;
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
    static extern bool Shell_NotifyIcon(int action,ref Balloon data);
    static bool BrandedBanner(NotifyIcon tray,string title,string text) {
        const System.Reflection.BindingFlags fields=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
        var window=typeof(NotifyIcon).GetField("window",fields);
        var id=typeof(NotifyIcon).GetField("id",fields);
        if(window==null || id==null || id.FieldType!=typeof(int)) return false;
        var owner=window.GetValue(tray) as NativeWindow;
        if(owner==null || owner.Handle==IntPtr.Zero) return false;
        const int NIM_MODIFY=1,NIF_INFO=16,NIIF_USER=4,NIIF_LARGE_ICON=32,NIIF_NOSOUND=16;
        var data=new Balloon {
            size=Marshal.SizeOf(typeof(Balloon)),window=owner.Handle,id=(int)id.GetValue(tray),
            flags=NIF_INFO,timeout=8000,title=title,text=text,style=NIIF_USER|NIIF_LARGE_ICON|NIIF_NOSOUND,
            image=Desktop.Branding.App.Handle
        };
        return Shell_NotifyIcon(NIM_MODIFY,ref data);
    }
#endif
#if SR_PROFILES
    // A short, locally generated chime avoids changing the system sound mixer.
    internal static byte[] Chime(int volume) {
        const int hz=22050, samples=8820;
        using(var stream=new System.IO.MemoryStream())
        using(var writer=new System.IO.BinaryWriter(stream)) {
            writer.Write(0x46464952); writer.Write(36+samples*2); writer.Write(0x45564157);
            writer.Write(0x20746D66); writer.Write(16); writer.Write((short)1); writer.Write((short)1);
            writer.Write(hz); writer.Write(hz*2); writer.Write((short)2); writer.Write((short)16);
            writer.Write(0x61746164); writer.Write(samples*2);
            for(int i=0;i<samples;i++) {
                double t=i/(double)hz;
                double envelope=Math.Min(1,t*150)*Math.Exp(-9*t)*Math.Min(1,(samples-i)/220.0);
                writer.Write((short)(volume*100*envelope*(Math.Sin(2*Math.PI*660*t)+0.6*Math.Sin(2*Math.PI*990*t))));
            }
            return stream.ToArray();
        }
    }
#endif
    bool ShowBanner(string text) {
        try {
            string title=control ? Caption+" · проверка" : Caption;
#if SR_DESKTOP
#if SR_PROFILES
            var target=trayOwner.icon;
#else
            var target=icon;
#endif
            if(!BrandedBanner(target,title,text)) target.ShowBalloonTip(8000,title,text,ToolTipIcon.None);
#else
            icon.ShowBalloonTip(8000,title,text,ToolTipIcon.Info);
#endif
            Add("REQUEST"); sent++;
        } catch (System.ComponentModel.Win32Exception) { Add("FAILED"); return false; }
        try {
#if SR_PROFILES
            if(book.Volume==0) return true;
            using(var stream=new System.IO.MemoryStream(Chime(book.Volume)))
            using(var player=new System.Media.SoundPlayer(stream)) player.Play();
#else
            System.Media.SystemSounds.Exclamation.Play();
#endif
            Add("SOUND");
        }
        catch (InvalidOperationException) { Add("SOUND_ERROR"); }
        return true;
    }

    void Tick(object sender, EventArgs e) {
#if SR_PROBE || SR_PROFILES
        if (!receiver && !control && !child.HasExited) {
            child.Refresh();
#if SR_PROFILES
            var window=AppWindow;
#else
            var window=child.MainWindowHandle;
#endif
            if (window!=IntPtr.Zero && window!=titled) {
                IntPtr result;
                titled=window;
                SendMessageTimeout(window,12,IntPtr.Zero,Caption,2,200,out result);
            }
        }
#endif
#if SR_DESKTOP
        if(child.HasExited) DesktopLog.End(child,receiver && stopping==0 && !missingRegistration &&
            Read("BLOCKED")==0 && Read("CHANNEL_OFF")==0);
#endif
        if (receiver) {
            string state=stopping!=0 ? "остановка" : online ? "есть связь с FCM" : "нет связи с FCM";
            string tip=Caption+" · "+state;
            if(tip.Length>63) tip=tip.Substring(0,63);
            if (icon.Text!=tip) icon.Text=tip;
            if (stopping==0 && (Read("BLOCKED")>0 || Read("READ_ERROR")>0 ||
#if SR_PROFILES
                Read("CHANNEL_OFF")>0 || (!online && disconnectsSinceLogin>=4)))
#else
                Read("DISCONNECTED")>=4 || Stopwatch.GetTimestamp()-started>1800*Stopwatch.Frequency))
#endif
            {
#if SR_PROFILES
                if(Read("READ_ERROR")>0 || (Read("BLOCKED")==0 && Read("CHANNEL_OFF")==0))
                    DesktopLog.Fault(label+" receiver auto-stop");
                else DesktopLog.Event(label+" receiver notifications disabled");
#endif
                StopReceiver();
            }
            if (stopping!=0 && !child.HasExited && Stopwatch.GetTimestamp()-stopping>5*Stopwatch.Frequency) {
                try { child.Kill(); }
                catch (InvalidOperationException) { if (!child.HasExited) throw; }
            }
        }
#if SR_DESKTOP && !SR_PROFILES
        if(!receiver) Desktop.AppStarted(child);
#endif
#if SR_PROFILES
        Collect();
        if(!book.WindowsAlerts || (receiver && !book.Monitor)) {
            ClearAlerts();
            if(child.HasExited) { timer.Stop(); icon.Visible=false; }
            return;
        }
#endif
        int plus=Read("NEW"), minus=Read("CANCEL"), other=Read("OTHER");
        int a=Read("FCM_NEW"), b=Read("FCM_CANCEL"), c=Read("FCM_OTHER");
        // Give Android priority, including quiet or blocked notifications.
        if (a>fNew || b>fCancel || c>fOther) {
            if (pending==0) deadline=Stopwatch.GetTimestamp()+(receiver ? 0 : 3*Stopwatch.Frequency);
            pending |= (a>fNew ? 1:0) | (b>fCancel ? 2:0) | (c>fOther ? 4:0);
            fNew=a; fCancel=b; fOther=c;
        }
        int notify=Read("NOTIFY");
        if (notify>prevNotify) pending=0;
        prevNotify=notify;
        bool direct=pending!=0 && Stopwatch.GetTimestamp()>=deadline;
        if (direct || plus>prevNew || minus>prevCancel || other>prevOther) {
            bool added=plus>prevNew || (pending&1)!=0, cancelled=minus>prevCancel || (pending&2)!=0;
            string text = control ? "Проверка доставки. Это тест, бронирований нет." :
                added && cancelled ? "Новые брони и отмены. Проверьте список." :
                cancelled ? "Онлайн-бронь отменена" :
                added ? "Пришла новая онлайн-бронь" : "Проверьте бронирования в приложении.";
            if (direct) Add("DIRECT");
            pending=0;
            prevNew=plus; prevCancel=minus; prevOther=other;
#if SR_PROBE || SR_PROFILES
            if (banners.Count<16) banners.Enqueue(text);
            else overflow=true;
#else
            ShowBanner(text);
#endif
        }
#if SR_PROBE || SR_PROFILES
        PumpBanners();
#endif
#if SR_PROFILES
        if(child.HasExited) { timer.Stop(); ReleaseBanner(); icon.Visible=false; }
#else
        for (int i=0;i<counts.Length;i++) view.Write(i*4,Volatile.Read(ref counts[i]));
        if (!child.HasExited) {
            if (control && (Stopwatch.GetTimestamp()-started)/Stopwatch.Frequency > 40) {
                child.Kill(); exitCode=7;
            }
            return;
        }
#if SR_PROBE
        if (control && (ownsBanner || banners.Count>0 || pending!=0) &&
            Stopwatch.GetTimestamp()-started<60*Stopwatch.Frequency) return;
#endif
        if (++ended < (control ? 40 : 3)) return;
        if (receiver) {
            timer.Stop();
            icon.Visible=false;
            string reason = missingRegistration ? "Нет регистрации FCM. Откройте СмартРезерв и проверьте уведомления." :
                Read("BLOCKED")>0 ? "Включите уведомления в СмартРезерве и повторите опыт." :
                Read("DISCONNECTED")>=4 ? "Связь прервалась несколько раз. Проверьте сеть." :
                child.ExitCode!=0 || stopping==0 || Read("READ_ERROR")>0 ? "Ошибка приёмника. Повторите опыт." : null;
            exitCode=reason==null ? 0 : 6;
            MessageBox.Show("Приёмник остановлен. " + reason + "\nПолучено через FCM — "+Read("PUSH")+
                "\nНовые брони — "+Read("FCM_NEW")+"\nОтмены — "+Read("FCM_CANCEL")+
                "\nЗапросы баннеров — "+Read("REQUEST")+"\nWindows сообщила о показе — "+Read("SHOWN"), Caption);
            ExitThread();
            return;
        }
        if (child.ExitCode!=0) {
            exitCode=4;
            if (!control) MessageBox.Show("Приложение завершилось с кодом 0x"+child.ExitCode.ToString("X8"),"СмартРезерв");
        } else if (control && (Read("NOTIFY")!=3 || plus!=1 || minus!=1 || Read("QUIET")!=1 || sent==0))
            exitCode=5;
        ExitThread();
#endif
    }

    protected override void Dispose(bool disposing) {
        if (disposing && !disposed) {
            disposed=true;
#if SR_PROFILES
            if(trayOwner==this) {
                if(showing!=null) showing.ReleaseBanner();
                trayOwner=null;
            }
#endif
#if SR_PROBE || SR_PROFILES
            ReleaseBanner();
            bannerSlot.Dispose();
#endif
            timer.Dispose(); icon.Visible=false;
            var menu=icon.ContextMenuStrip;
            icon.ContextMenuStrip=null;
            icon.Dispose();
            if (menu!=null) menu.Dispose();
#if SR_DESKTOP
            DesktopLog.End(child,false);
#endif
            child.Dispose();
#if !SR_PROFILES
            view.Dispose(); map.Dispose();
#endif
        }
        base.Dispose(disposing);
    }

#if !SR_PROFILES
    public static int Run(ProcessStartInfo start, bool test, bool listen=false) {
        using (var ctx=new Push110(start,test,listen)) { Application.Run(ctx); return ctx.exitCode; }
    }
#endif
}
