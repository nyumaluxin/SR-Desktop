using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using R = Trial110;

[assembly: AssemblyTitle("SR Desktop")]
[assembly: AssemblyProduct("SR Desktop")]

#if SR_NATIVE_HOST
public static class DesktopEntry {
    public static int Run(string mode) {
        // The native CLR host can cache legacy path handling before managed entry.
        // Set the framework target before any System.IO calls in the new domain.
        var setup=new AppDomainSetup {TargetFrameworkName=".NETFramework,Version=v4.8"};
        var domain=AppDomain.CreateDomain("SR Desktop",null,setup);
        try {
            return domain.ExecuteAssembly(typeof(DesktopEntry).Assembly.Location,
                mode=="--preview"?new[]{"--preview"}:new string[0]);
        } finally { AppDomain.Unload(domain); }
    }
    static int Main(string[] args) {
        ProfileBook.LongPaths();
        using(var process=Process.GetCurrentProcess()) Desktop.PackagePath=process.MainModule.FileName;
        int result=4;
        var thread=new Thread(new ThreadStart(delegate {
            try {result=Desktop.Main(args);}
            catch(Exception ex) {MessageBox.Show("Ошибка запуска. Код "+ex.HResult,"SR Desktop");}
        }));
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }
}
#endif
internal sealed partial class Desktop : Form {
    internal static string PackagePath=typeof(Desktop).Assembly.Location;
    const string Card = "https://www.rustore.ru/catalog/app/ru.yandex.smartreserve";
    const string Header = "003140608849452AF707230F73EC3BCE4B8F47643D2C5AA0F093467DB97D85C8";
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr h,int cmd);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h,int msg,int w,int l);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h,int msg,int w,IntPtr l);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h,IntPtr dc,uint flags);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h,out Rectangle r);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h,uint cmd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int height,uint flags);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
    [DllImport("kernel32.dll")] static extern bool IsProcessorFeaturePresent(uint feature);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h,int attr,ref int value,int size);
    static Stream Resource(string name) { return Assembly.GetExecutingAssembly().GetManifestResourceStream(name); }
    static Desktop splash;
    static bool launched;
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
    // Shared by all forms and tray icons for the lifetime of this process.
    internal static class Branding {
        internal static readonly Icon App=LoadAppIcon(SystemInformation.IconSize);
        internal static readonly Icon Tray=LoadAppIcon(SystemInformation.SmallIconSize);
    }
    static Icon LoadAppIcon(Size size) {
        using(var stream=Resource("logo"))
        using(var source=new Bitmap(stream))
        using(var bitmap=new Bitmap(source,size)) {
            var handle=bitmap.GetHicon();
            try { return (Icon)Icon.FromHandle(handle).Clone(); }
            finally { DestroyIcon(handle); }
        }
    }
    readonly Image logo;
    readonly float scale;
    readonly CancellationTokenSource stop=new CancellationTokenSource();
    readonly System.Windows.Forms.Timer animation=new System.Windows.Forms.Timer();
    readonly Stopwatch watch=Stopwatch.StartNew();
    volatile string status="Проверяем совместимость…", hint="Windows  •  Процессор  •  Место на диске";
    volatile int progress;
    volatile bool failed, busy;
#if !SR_API_VM216
    volatile bool request;
#endif
    string app;
    bool closing;
    int updateCode;
    string updateName,updateStep,updateProfile;
    volatile bool committing;
    readonly bool preview;
    readonly string profileCaption;
    readonly string profileAction;
    const string Terms="https://www.rustore.ru/help/legal/terms-of-use";


    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr process,int info,[Out] IntPtr[] data,int size,out int used);
    bool permissionAnswered;
    static int runtimeId;
    internal static void RuntimeStarted(int id) { runtimeId=id; }
    protected override void WndProc(ref Message m) {
        if(m.Msg==0x8210) {
            m.Result=IntPtr.Zero;
            if(approved && !permissionAnswered && runtimeId>0 && m.WParam.ToInt64()==runtimeId &&
               m.LParam.ToInt64()>0 && m.LParam.ToInt64()<=int.MaxValue) {
                try {
                    using(var helper=Process.GetProcessById((int)m.LParam.ToInt64())) {
                        int used; var data=new IntPtr[6];
                        if(helper.MainModule.FileName.Equals(Path.Combine(R.Root,@"Win.apk\Win.apk.exe"),StringComparison.OrdinalIgnoreCase)
                           && NtQueryInformationProcess(helper.Handle,0,data,data.Length*IntPtr.Size,out used)==0
                           && used==data.Length*IntPtr.Size && data[5].ToInt64()==runtimeId) {
                            m.Result=new IntPtr(1);
                            permissionAnswered=true;
                        }
                    }
                } catch(ArgumentException) {return;}
                  catch(InvalidOperationException) {return;}
                  catch(System.ComponentModel.Win32Exception) {return;}
            }
            return;
        }
        base.WndProc(ref m);
    }
    readonly LinkLabel rules=new LinkLabel();
    readonly Button install=new Button();
    bool setup,approved;
#if SR_API && !SR_API_VM216
    bool awaitingStore,manualInstall;
    void ShowStoreAction() {
        setup=awaitingStore=true;
        install.Text="Понятно";
        install.Top=(int)(264*scale);
        install.Show();
        install.Focus();
        Invalidate();
    }
#endif
    void ConfigureRules(string action,int top,int height) {
        const string linkText="правила RuStore";
        rules.Text="Нажимая «"+action+"», вы принимаете "+linkText+".";
        rules.LinkArea=new LinkArea(rules.Text.IndexOf(linkText,StringComparison.Ordinal),linkText.Length);
        rules.TextAlign=ContentAlignment.MiddleCenter;
        rules.LinkColor=C("694315");rules.ActiveLinkColor=C("AC6100");
        rules.BackColor=Color.Transparent;
        rules.ForeColor=C("72655D");
        rules.Font=new Font("Segoe UI",13*scale,GraphicsUnit.Pixel);
        rules.Size=new Size((int)(500*scale),(int)(height*scale));
        rules.Location=new Point((int)(30*scale),(int)(top*scale));
        rules.LinkClicked+=delegate {
            try {Process.Start(new ProcessStartInfo(Terms){UseShellExecute=true});}
            catch(System.ComponentModel.Win32Exception) {MessageBox.Show("Откройте в браузере "+Terms);}
        };
    }
    void ShowSetup() {
        setup=true;
        install.Text=repair?"Восстановить":"Установить";
        ConfigureRules(install.Text,309,52);
        install.Font=new Font("Segoe UI Semibold",17*scale,GraphicsUnit.Pixel);
        install.Size=new Size((int)(292*scale),(int)(48*scale));
        install.Location=new Point((int)(134*scale),(int)(226*scale));
        install.FlatStyle=FlatStyle.Flat;
        install.FlatAppearance.BorderSize=0;
        install.Enabled=true;
        install.BackColor=C("FFCB35");
        install.ForeColor=C("291710");
        install.Cursor=Cursors.Hand;
        install.Click+=delegate {
            if(!setup || busy) return;
#if SR_API && !SR_API_VM216
            manualInstall=awaitingStore;
            awaitingStore=false;
#endif
            DesktopLog.Event("install approved");
            approved=true;setup=false; rules.Hide(); install.Hide();
            Begin();
        };
        Controls.AddRange(new Control[]{install,rules});
        install.Focus();
        Invalidate();
    }
    internal Desktop(bool demo,string profileName=null,bool returning=false) {
        preview=demo;
        if(profileName!=null) {
            profileCaption="«"+profileName+"»";
            profileAction=returning?"Возвращаемся в профиль":"Переключаемся на профиль";
            Stage(profileAction,"",-1);
        }
        DoubleBuffered=true;
        FormBorderStyle=FormBorderStyle.None;
        Icon=Branding.App;
        Text="SR Desktop";
        StartPosition=FormStartPosition.CenterScreen;
        AutoScaleMode=AutoScaleMode.None;
        using(var g=CreateGraphics()) scale=g.DpiX/96f;
        var bounds=Screen.PrimaryScreen.WorkingArea;
        scale=Math.Min(scale,Math.Min(bounds.Width/590f,bounds.Height/430f));
        ClientSize=new Size((int)(560*scale),(int)(396*scale));
        using(var stream=Resource("logo")) using(var image=Image.FromStream(stream)) logo=new Bitmap(image);
        BackColor=Color.FromArgb(255,252,247);
        animation.Interval=100;
        animation.Tick+=delegate { RefreshProgress(); };
#if SR_API
        Shown+=delegate {
            repair=false;
#else
        Shown+=async delegate {
#endif
            int round=2;
            DwmSetWindowAttribute(Handle,33,ref round,4);
            animation.Start();
            if (!preview && !launched && app==null) {
#if SR_API
                Begin();
#elif SR_VM_216
                // The private VM starts from the pinned fixture, never from a fresh store install.
                Begin();
#else
                busy=true;
                bool ready=await Task.Run(()=>Ready(R.Profile));
                busy=false;
                if(closing) {Close();return;}
                if(ready) Begin();
                else {
                    repair=File.Exists(Path.Combine(R.Profile,"installer-of-record.properties")) ||
                        File.Exists(Path.Combine(R.Profile,"installed_apps.json"));
                    ShowSetup();
                }
#endif
            }
        };
        FormClosing+=delegate(object sender,FormClosingEventArgs e) {
#if SR_API
            if(committing) {e.Cancel=true;return;}
#endif
            if(busy && updateCode!=0) {
                e.Cancel=true;
                stop.Cancel();
                Stage("Завершаем текущий шаг…","",-1);
                return;
            }
            if (busy) { e.Cancel=true; closing=true; stop.Cancel(); Stage("Завершаем запуск…","",-1); }
        };
    }
    protected override void Dispose(bool disposing) {
        if(disposing) { animation.Dispose(); logo.Dispose(); stop.Dispose(); }
        base.Dispose(disposing);
    }
    static Color C(string hex) { return ColorTranslator.FromHtml("#"+hex); }
    const int UpdateWidth=460, UpdateHeight=210, UpdateBarY=142;
    volatile string updateNotice;
    bool longUpdate;
    string drawnStatus,drawnHint;
    int drawnProgress=-1;
    void RefreshProgress() {
        if(setup) return;
        if(status!=drawnStatus || hint!=drawnHint || (updateCode!=0 && watch.Elapsed.TotalMinutes>=5 && !longUpdate)) {
            longUpdate=watch.Elapsed.TotalMinutes>=5;
            drawnStatus=status; drawnHint=hint; drawnProgress=progress;
            Invalidate();
        } else if(progress<0 || progress!=drawnProgress) {
            drawnProgress=progress;
            var bar=updateCode==0?new RectangleF(105,266,350,18):new RectangleF(25,UpdateBarY-9,410,18);
            Invalidate(Rectangle.Ceiling(new RectangleF(bar.X*scale,bar.Y*scale,bar.Width*scale,bar.Height*scale)));
        }
    }
    static void Caption(Graphics g,string s,float y,float size,string color,bool bold) {
        using(var font=new Font(bold?"Segoe UI Semibold":"Segoe UI",size,FontStyle.Regular,GraphicsUnit.Pixel))
        using(var brush=new SolidBrush(C(color)))
        using(var fmt=new StringFormat { Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center })
            g.DrawString(s,font,brush,new RectangleF(28,y-19,504,38),fmt);
    }
    protected override void OnPaint(PaintEventArgs e) {
        var g=e.Graphics;
        g.ScaleTransform(scale,scale);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.InterpolationMode=InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        if(updateCode!=0) {
            DrawUpdate(g);
            return;
        }
        using(var bg=new LinearGradientBrush(new Point(0,0),new Point(560,396),C("FFF5DD"),C("FFFEFC")))
            g.FillRectangle(bg,0,0,560,396);
        if(g.ClipBounds.Top<=260 || g.ClipBounds.Bottom>=289) DrawContent(g);
        if(!setup) DrawProgress(g);
    }
    void DrawContent(Graphics g) {
        using(var p=new Pen(C("F3E6CC"),1)) {
            for(int i=0;i<4;i++) { g.DrawEllipse(p,-315-i*17,-330-i*17,480+i*34,450+i*34); g.DrawEllipse(p,421-i*16,303-i*16,330+i*32,375+i*32); }
        }
        using(var pen=new Pen(C("71675F"),1.6f)) {g.DrawLine(pen,529,21,539,31);g.DrawLine(pen,539,21,529,31);}
#if SR_PROFILES
        if(offer!=null) {
            g.DrawImage(logo,245,32,70,70);
            Caption(g,"Обновить Smart Reserve?",137,28,"25130E",true);
            Caption(g,offer.Length==0?"Откройте RuStore вручную":"Новая версия "+offer,180,20,"915207",true);
            Caption(g,hint,222,16,"36231C",false);
            Caption(g,offerNotice,249,14,"72655D",false);
            return;
        }
#if SR_API && !SR_API_VM216
        if(awaitingStore) {
            g.DrawImage(logo,248,40,64,64);
            Caption(g,"Требуется ваше участие",139,28,"25130E",true);
            Caption(g,"После подтверждения загрузим и откроем RuStore.",187,18,"594B44",false);
            Caption(g,"В карточке СмартРезерва нажмите «Скачать».",217,18,"291710",true);
            return;
        }
#endif
        if(setup) {
            g.DrawImage(logo,248,24,64,64);
            Caption(g,"SR Desktop",115,31,"25130E",true);
            Caption(g,setupHardware??"Проверка параметров компьютера",161,16,"594B44",false);
            Caption(g,setupMonitoring??"Подберём настройки для этого компьютера",191,16,"915207",true);
#if SR_SHARED_STORE
            Caption(g,repair?"Повторим установку через RuStore. Профиль сохранится":"Загрузим RuStore и установим СмартРезерв",301,15,"594B44",false);
#else
            Caption(g,repair?"Повторим установку через RuStore. Профиль сохранится":"Скачаем актуальную версию из RuStore",301,15,"594B44",false);
#endif
            return;
        }
#endif
        g.DrawImage(logo,239,66,82,82);
        Caption(g,"SR Desktop",181,35,"25130E",true);
        if(setup) {
            Caption(g,repair?"Повторим установку через RuStore. Профиль сохранится":"Скачаем актуальную версию из RuStore",301,15,"594B44",false);
            return;
        }
        bool switching=profileCaption!=null && status==profileAction;
        if(switching) {
            Caption(g,profileAction,221,15,"72655D",false);
            using(var font=new Font("Segoe UI Semibold",18,GraphicsUnit.Pixel)) {
                float width=g.MeasureString(profileCaption,font).Width;
                Caption(g,profileCaption,247,18*Math.Min(1,496/width),"36231C",true);
            }
        } else Caption(g,status,246,17,failed?"A3341B":"36231C",true);
        if(!switching) Caption(g,hint,308,13,"72655D",false);
        if(failed) Caption(g,"Повторить",354,15,"633D07",true);
        else Caption(g,"Для ресторанов",359,12,"8A7A6E",false);
        using(var edge=new Pen(C("EBE3D7"))) g.DrawRectangle(edge,0,0,559,395);
    }
    void DrawUpdate(Graphics g) {
        using(var bg=new LinearGradientBrush(new Point(0,0),new Point(UpdateWidth,UpdateHeight),C("FFF5DD"),C("FFFEFC")))
            g.FillRectangle(bg,0,0,UpdateWidth,UpdateHeight);
        if(g.ClipBounds.Top<UpdateBarY-12 || g.ClipBounds.Bottom>UpdateBarY+12) {
            using(var pen=new Pen(C("857B70"),1.5f)) {
                g.DrawLine(pen,UpdateWidth-28,18,UpdateWidth-18,28);
                g.DrawLine(pen,UpdateWidth-18,18,UpdateWidth-28,28);
            }
            g.DrawImage(logo,32,27,46,46);
            using(var title=new Font("Segoe UI Semibold",23,GraphicsUnit.Pixel))
            using(var ink=new SolidBrush(C("291A12")))
            using(var row=new Font("Segoe UI Semibold",17,GraphicsUnit.Pixel))
            using(var count=new Font("Segoe UI Semibold",16,GraphicsUnit.Pixel))
            using(var accent=new SolidBrush(C("87510C")))
            using(var fmt=new StringFormat {LineAlignment=StringAlignment.Center}) {
#if SR_PILOT && !SR_API
                string heading=discovery?"Проверяем RuStore":"Обновляем Smart Reserve";
#else
                const string heading="Обновляем Smart Reserve";
#endif
                g.DrawString(heading,title,ink,new RectangleF(91,25,330,48),fmt);
                if(updateProfile!=null) {
                    float width=Math.Max(54,g.MeasureString(updateStep,count).Width+2);
                    var box=new RectangleF(31,81,UpdateWidth-74-width,53);
                    using(var face=new Font("Segoe UI Semibold",g.MeasureString(updateProfile,row).Width>box.Width?15:17,GraphicsUnit.Pixel))
                        g.DrawString(updateProfile,face,ink,box,fmt);
                    fmt.Alignment=StringAlignment.Far;
                    g.DrawString(updateStep,count,accent,new RectangleF(UpdateWidth-31-width,81,width,53),fmt);
                }
                string stage=stop.IsCancellationRequested?"Останавливаем очередь…":status;
                string note=committing?"Дождитесь завершения записи файлов":
                    stop.IsCancellationRequested?"Следующие профили обновляться не будут":
                    updateNotice??(watch.Elapsed.TotalMinutes<5?
                        "Обычно до 5 минут на профиль":"Обновление занимает больше времени, чем обычно");
                fmt.Alignment=StringAlignment.Near;
                using(var action=new Font("Segoe UI Semibold",15,GraphicsUnit.Pixel))
                    g.DrawString(stage,action,ink,new RectangleF(31,151,UpdateWidth-62,23),fmt);
                using(var small=new Font("Segoe UI",14,GraphicsUnit.Pixel))
                using(var muted=new SolidBrush(C("76685C")))
                    g.DrawString(note,small,muted,new RectangleF(31,174,UpdateWidth-62,23),fmt);
            }
        }
        DrawProgress(g,35,UpdateBarY,UpdateWidth-70);
    }
    void DrawProgress(Graphics g,int x=115,int y=275,int width=330) {
        using(var track=new Pen(C("EEE6DA"),6){StartCap=LineCap.Round,EndCap=LineCap.Round})
        using(var paint=new LinearGradientBrush(new Point(x,0),new Point(x+width,0),C("FFAB05"),C("FFDA54")))
        using(var bar=new Pen(paint,6){StartCap=LineCap.Round,EndCap=LineCap.Round}) {
            g.DrawLine(track,x,y,x+width,y);
            int value=progress;
            if(value<0) {
                float offset=(float)((width-104)*.5*(1-Math.Cos(watch.Elapsed.TotalSeconds*3.1)));
                g.DrawLine(bar,x+offset,y,x+104+offset,y);
            } else if(value>0) g.DrawLine(bar,x,y,x+width*value/100f,y);
        }
    }
    protected override void OnMouseDown(MouseEventArgs e) {
        if(e.Button!=MouseButtons.Left) return;
        float x=e.X/scale,y=e.Y/scale;
        if(updateCode!=0 ? x>UpdateWidth-46 && y<46 : x>508 && y<52) Close();
        else if(y>330 && x>186 && x<374 && failed) {
            if(!busy) Begin();
        } else {ReleaseCapture();SendMessage(Handle,0xA1,2,IntPtr.Zero);}
    }
    void Stage(string label,string detail,int percent) {
        status=label; hint=detail; progress=percent;
    }
    void LaunchStage(string label,string detail,int percent) {
        if(profileCaption==null) Stage(label,detail,percent);
        else Stage(profileAction,"",percent);
    }
    static void Check(bool x64,bool cpu,long free,bool cold) {
        if(!x64 || !cpu) throw new InvalidDataException("Нужны Windows x64 и процессор с SSE4.2.");
        if(free<(cold?1800L:256L)*1024*1024) throw new InvalidDataException(cold?"Освободите 1,8 ГБ на системном диске.":"Освободите 256 МБ на системном диске.");
    }
    // Reading the embedded ZIP through the CLR touches the entire mapped EXE.
    // Keep reads inside the ZIP and release the file buffer after extraction.
    internal sealed class PayloadStream : Stream {
        readonly FileStream file;
        readonly long start, size;
        internal PayloadStream() {
            using(var index=new BinaryReader(Resource("offset"))) {
                start=index.ReadInt64();
                size=index.ReadInt64();
                if(start<0 || size<=0 || size>536870912) throw new InvalidDataException();
            }
            file=new FileStream(PackagePath,FileMode.Open,
                FileAccess.Read,FileShare.Read,65536);
            try {
                if(start>file.Length-size) throw new InvalidDataException();
                Position=0;
            } catch { file.Dispose(); throw; }
        }
        public override bool CanRead {get{return file.CanRead;}}
        public override bool CanSeek {get{return file.CanSeek;}}
        public override bool CanWrite {get{return false;}}
        public override long Length {get{return size;}}
        public override long Position {
            get{return file.Position-start;}
            set {
                if(value<0 || value>size) throw new InvalidDataException();
                file.Position=start+value;
            }
        }
        public override long Seek(long offset,SeekOrigin origin) {
            if(origin<SeekOrigin.Begin || origin>SeekOrigin.End) throw new ArgumentOutOfRangeException("origin");
            Position=checked(offset+(origin==SeekOrigin.Begin?0:origin==SeekOrigin.Current?Position:size));
            return Position;
        }
        public override int Read(byte[] buffer,int offset,int count) {
            return file.Read(buffer,offset,(int)Math.Min(count,size-Position));
        }
        public override void Flush() {file.Flush();}
        public override void SetLength(long length) {throw new NotSupportedException();}
        public override void Write(byte[] buffer,int offset,int count) {throw new NotSupportedException();}
        protected override void Dispose(bool disposing) {
            if(disposing) file.Dispose();
            base.Dispose(disposing);
        }
    }
    [DllImport("ntdll.dll")]
    static extern int RtlGetVersion([In,Out] int[] version);
    internal static void CheckSystem() {
        // OSVERSIONINFOW, independent of .NET Framework's compatibility manifest.
        int[] version=new int[69];
        version[0]=version.Length*sizeof(int);
        if(RtlGetVersion(version)!=0)
            throw new InvalidDataException("Не удалось проверить версию Windows. Обратитесь в поддержку.");
        if(version[1]<10) throw new InvalidDataException("Для SR Desktop нужна Windows 10 или новее.");

        bool cold=!Directory.Exists(R.Root);
        long free=new DriveInfo(Path.GetPathRoot(R.BaseHome)).AvailableFreeSpace;
        DesktopLog.Event("components cold="+cold+" disk_free="+(free>>20));
        Check(Environment.Is64BitProcess,IsProcessorFeaturePresent(38),free,cold);
    }
    // Only called with canonical paths after the package boundary check.
    // Keep ordinary paths for the directory walk and comparison with dir.
    internal static string ComponentIO(string path) {
#if SR_PROFILES
        if(path.Length>=248) return ProfileBook.Extended(path);
#endif
        return path;
    }
#if SR_API || SR_SHARED_STORE
    sealed class ComponentCheck {
        internal ZipArchiveEntry Entry;
        internal string Path,Digest;
        internal long Size;
        internal bool Repair;
    }
    // Only independent file reads run concurrently. ZIP access and replacement
    // stay on the preparation thread, after all readers have closed their files.
    void VerifyComponents(System.Collections.Generic.List<ComponentCheck> checks,long total,
                          Stopwatch duration,CancellationToken token) {
        long done=0;
        var options=new ParallelOptions {CancellationToken=token,
            MaxDegreeOfParallelism=Math.Min(3,Environment.ProcessorCount)};
        var clock=Stopwatch.StartNew();
        try {
            Parallel.ForEach(checks,options,check=>{
                if(duration.Elapsed.TotalMinutes>=25) throw new InvalidDataException("Проверка компонентов затянулась. Повторите запуск.");
                check.Repair=!File.Exists(check.Path) || R.Hash(check.Path)!=check.Digest;
                lock(checks) {
                    done+=check.Size;
                    if(total>0) progress=(int)(100*done/total);
                }
            });
        } catch(AggregateException errors) {
            throw new InvalidDataException("Не удалось проверить компоненты. Проверьте доступ к файлам и повторите запуск.",errors.GetBaseException());
        }
        DesktopLog.Event("component hashes ms="+clock.ElapsedMilliseconds);
        foreach(var check in checks) {
            token.ThrowIfCancellationRequested();
            if(!check.Repair) continue;
            LaunchStage("Восстанавливаем компоненты…","Данные ресторанов сохранятся",-1);
            RepairComponent(check.Entry,check.Path,check.Digest,token);
            if(R.Hash(check.Path)!=check.Digest) throw new InvalidDataException("Не удалось восстановить компоненты.");
        }
    }
    static void RepairComponent(ZipArchiveEntry item,string path,string digest,CancellationToken cancel) {
        string parent=Path.GetDirectoryName(path);
        R.Safe(parent);
        if(File.Exists(path)) R.Safe(path);
        string tmp=Path.Combine(parent,Guid.NewGuid().ToString("N")+".tmp");
        try {
            using(var source=item.Open())
            using(var target=File.Open(tmp,FileMode.CreateNew)) {
                var buffer=new byte[81920];
                long remaining=item.Length;
                while(remaining>0) {
                    cancel.ThrowIfCancellationRequested();
                    int n=source.Read(buffer,0,(int)Math.Min(buffer.Length,remaining));
                    if(n==0) throw new InvalidDataException("Не удалось восстановить компоненты из EXE.");
                    target.Write(buffer,0,n);
                    remaining-=n;
                }
            }
            if(R.Hash(tmp)!=digest) throw new InvalidDataException("Файлы в EXE повреждены. Получите новую копию SR Desktop.");
            cancel.ThrowIfCancellationRequested();
            if(File.Exists(path)) File.Replace(R.Safe(tmp),R.Safe(path),null);
            else File.Move(R.Safe(tmp),path);
            DesktopLog.Event("component restored");
        } finally {
            if(File.Exists(tmp)) File.Delete(R.Safe(tmp));
        }
    }
#endif
    void Components() {
        var token=stop.Token;
        bool cold=!Directory.Exists(R.Root);
        var duration=Stopwatch.StartNew();
        CheckSystem();
        R.PrepareProfile();
        string dir=cold?Path.Combine(R.BaseHome,"stage-"+Guid.NewGuid().ToString("N")):R.Root;
        if(cold) Directory.CreateDirectory(dir);
        R.Safe(dir);
        try {
        LaunchStage(cold?"Загружаем компоненты…":"Проверяем компоненты…",cold?"Распаковываем файлы на этом компьютере":"Проверяем целостность файлов",0);
        using(var files=new StreamReader(Resource("files")))
        using(var stream=new PayloadStream())
        using(var archive=new ZipArchive(stream,ZipArchiveMode.Read,true)) {
            long total=0,done=0;
#if SR_API || SR_SHARED_STORE
            var checks=new System.Collections.Generic.List<ComponentCheck>();
#endif
            foreach(var item in archive.Entries) total+=item.Length;
            foreach(var item in archive.Entries) {
                if(duration.Elapsed.TotalMinutes>=25) throw new InvalidDataException("Проверка компонентов затянулась. Повторите запуск.");
                token.ThrowIfCancellationRequested();
                string line=files.ReadLine();
                if(line==null || line.Substring(66)!=item.FullName) throw new InvalidDataException("Повреждён список компонентов.");
                var path=Path.GetFullPath(Path.Combine(dir,item.FullName));
                if(!path.StartsWith(dir+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Недопустимый путь компонента.");
                path=ComponentIO(path);
                if(cold) {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    R.Safe(Path.GetDirectoryName(path));
                    using(var input=item.Open())
                    using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                        var buf=new byte[81920]; int count;
                        while((count=input.Read(buf,0,buf.Length))>0) {
                            token.ThrowIfCancellationRequested();
                            output.Write(buf,0,count); done+=count; progress=(int)(100*done/total);
                        }
                    }
                }
                string digest=line.Substring(0,64);
#if SR_API || SR_SHARED_STORE
                if(!cold) {
                    checks.Add(new ComponentCheck {Entry=item,Path=path,Digest=digest,Size=item.Length});
                    continue;
                }
#endif
                if(R.Hash(path)!=digest)
                    throw new InvalidDataException("Компоненты повреждены. Получите новую копию SR Desktop.");
                if(!cold) { done+=item.Length; progress=(int)(100*done/total); }
            }
            if(files.ReadLine()!=null) throw new InvalidDataException("Неполный комплект компонентов.");
#if SR_API || SR_SHARED_STORE
            if(!cold) VerifyComponents(checks,total,duration,token);
#endif
        }
        if(cold) Directory.Move(dir,R.Root);
        DesktopLog.Event("components verified ms="+duration.ElapsedMilliseconds);
        } catch {
            // Discard only known files from this attempt. Never recurse into the profile.
            if(cold && Directory.Exists(dir)) {
                var dirs=new System.Collections.Generic.HashSet<string>();
                using(var files=new StreamReader(Resource("files"))) {
                    string line;
                    while((line=files.ReadLine())!=null) {
                        var path=Path.GetFullPath(Path.Combine(dir,line.Substring(66)));
                        if(!path.StartsWith(dir+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) continue;
                        string file=ComponentIO(path);
                        if(File.Exists(file)) File.Delete(R.Safe(file));
                        for(string d=Path.GetDirectoryName(path);d.Length>=dir.Length;d=Path.GetDirectoryName(d)) dirs.Add(d);
                    }
                }
                foreach(var plain in System.Linq.Enumerable.OrderByDescending(dirs,x=>x.Length)) {
                    var d=ComponentIO(plain);
                    if(Directory.Exists(d) && Directory.GetFileSystemEntries(R.Safe(d)).Length==0) Directory.Delete(d);
                }
            }
            throw;
        }
    }
#if !SR_API_VM216
    static bool Owned(IntPtr h,Process p) {
        int id; return h!=IntPtr.Zero && GetWindowThreadProcessId(h,out id)!=0 && id==p.Id && !p.HasExited;
    }
    const string Welcome="2352E78DE9A18C5BF28CEC8DC7E793292C3F2D3C3612D5789AD090578205F97D";
    const string Approval="84CC34A6FD291B340491E7AD672B6DEA7698CE61F10E8078BC0F9AEC08A53E2D";
    static string Digest(Bitmap b,int x,int y,int w,int h) {
        // Hash the same RGB sequence without crossing into GDI+ for each pixel.
        var bytes=new byte[w*h*3];
        var bits=b.LockBits(new Rectangle(x,y,w,h),System.Drawing.Imaging.ImageLockMode.ReadOnly,
            System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        try {
            for(int j=0;j<h;j++)
                Marshal.Copy(IntPtr.Add(bits.Scan0,j*bits.Stride),bytes,j*w*3,w*3);
        } finally {b.UnlockBits(bits);}
        for(int i=0;i<bytes.Length;i+=3) {
            byte blue=bytes[i]; bytes[i]=bytes[i+2]; bytes[i+2]=blue;
        }
        using(var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","");
    }
    // Only accept complete, byte-identical regions. A colour edge can locate a
    // translated region, but can never authorise input on its own.
    internal struct StoreFrame {
        internal readonly int Kind, Y;
        internal readonly string Result;
        internal string Surface;
        internal StoreFrame(string result,int kind=0,int y=0) {Result=result;Kind=kind;Y=y;Surface=null;}
        internal bool UnknownWelcome {get{return Result=="card_mismatch" || Result=="welcome_mismatch";}}
        internal bool Inspect(bool update) {return UnknownWelcome || (update && Result=="unrecognized");}
        internal bool Same(StoreFrame other) {return Kind!=0 && Kind==other.Kind && Y==other.Y;}
    }
    // Same approved content and same complete regions, independently captured
    // on Windows 10 in VirtualBox. Even a one-level colour difference changes SHA-256.
    const string GuestWelcome="0ACFA042A515C1795E7E954C785C97581C701AEDD8F580BB64197082BFA40E5C";
    const string GuestHeader="3CDDFFA05377C7C478D934731910F66BF3B499E86B33C7EE64F78DFC579458F0";
    const int CompactHeight=689;
    static bool StoreSize(int width,int height) {
        return width==360 && (height==800 || height==CompactHeight);
    }
    static bool WelcomeMatches(Bitmap b,int dy) {
        var hash=Digest(b,15,483+dy,330,312);
        return hash==Welcome || hash==GuestWelcome;
    }
    // Verified title, publisher and Open. This state NEVER permits input.
    const string OpenCard="2CE96E351A82D2912B5BD573C0BF1F5847371E8C5A027281FABFEF2CDDCC352C";
    // After Download, RuStore can refresh the installed state and show Open
    // with an extra settings row or under the optional VK ID sheet. Read only.
    const string OpenWithSettings="614E2C35669A49736EE9BB5F13865F797B22B61D88826A1BBA03A7567D58872B";
    const string OpenDimmed="3DB73335098854EF753E9987948A0D0218D5514E09B19AE9C3E71A9CD2D00B34";
    const string OpenDimmedCompact="21A6B00A45A78EB696A7878ECA5B2B3B7E17AA742785937BABFD0D75723EFF72";
    const string AccountHeading="DED3BEA885263F8F302F15421F5540987029B336EADC7E7DA7AEC64A94B79C13";
    // RuStore usage analytics sheet. Only Android Back is allowed on this screen.
    const string AnalyticsSheet="131D96141FB72708DA0C849ED99F4AEA1E10A621A623A7982C491D546FEFED64";
    const string AccountLoginHeading="F92E5C531AB735AF0031074A8B7AC709D851310213CFDF8736F9B511BF3FF62B";
    static bool OpenUnderAccount(string header,Bitmap b) {
        if(header!=OpenDimmed && header!=OpenDimmedCompact) return false;
        string heading=Digest(b,60,b.Height-460,240,60);
        return heading==AccountHeading || (header==OpenDimmedCompact && heading==AccountLoginHeading);
    }
    static StoreFrame DownloadCard(Bitmap b,int dy) {
        // Reject another copy of the same primary action, even far below the header.
        string button=Digest(b,105,181+dy,150,46);
        for(int y=1;y+46<=b.Height;y++) {
            if(y==181+dy || !Blue(b.GetPixel(110,y)) || Blue(b.GetPixel(110,y-1))) continue;
            if(Digest(b,105,y,150,46)==button) return new StoreFrame("ambiguous_card");
        }
        return new StoreFrame("card",2,dy);
    }
    static bool CardMatches(Bitmap b,int dy) {
        var hash=Digest(b,105,122+dy,150,106);
        return hash==Header || hash==GuestHeader;
    }
    static bool Blue(Color c) {return c.B>210 && c.R<60;}
    internal static StoreFrame IdentifyStore(Bitmap b,bool helper) {
        if(helper && b.Width==440 && b.Height==240)
            return Digest(b,12,10,416,220)=="F3F7797966A4ADDF24A70910209E841BA4F34A9343E764055CA13C5879D0D3EE"?
                new StoreFrame("update",4):new StoreFrame("update_mismatch");
        if(helper && b.Width==440 && b.Height==221)
            return Digest(b,12,10,416,201)==Approval?new StoreFrame("approval",3):new StoreFrame("approval_mismatch");
        if(helper || !StoreSize(b.Width,b.Height)) return new StoreFrame("unexpected_size");
        if(Blue(b.GetPixel(30,b.Height-42)) && Digest(b,8,b.Height-180,344,172)==AnalyticsSheet)
            return new StoreFrame("analytics_sheet",6);
        // Compact layouts round the bottom offset differently (y=614 or 613).
        int baseline=b.Height==CompactHeight?-110:0;
        bool banner=Blue(b.GetPixel(25,695+baseline)),card=b.GetPixel(110,193).B>200;
        if(banner && WelcomeMatches(b,baseline)) return new StoreFrame("welcome",1,baseline);
        int bottom=b.Height-800;
        if(bottom!=baseline && Blue(b.GetPixel(25,695+bottom)) && WelcomeMatches(b,bottom))
            return new StoreFrame("welcome",1,bottom);
        if(card && CardMatches(b,0)) return DownloadCard(b,0);
        string header=Digest(b,105,122,150,106);
        if(header==OpenCard || header==OpenWithSettings) return new StoreFrame("already_open",5);
        if(OpenUnderAccount(header,b))
            return new StoreFrame("open_under_account",5);

        // Limit the search and work even for very noisy or changing frames.
        int candidates=0;
        for(int dy=-80;dy<=80 && candidates<3;dy++) {
            if(dy==0) continue;
            int shift=baseline+dy;
            if(795+shift<=b.Height && Blue(b.GetPixel(50,699+shift)) && b.GetPixel(50,700+shift).R>210 &&
                Blue(b.GetPixel(25,695+shift))) {
                candidates++;
                if(WelcomeMatches(b,shift)) return new StoreFrame("welcome",1,shift);
            }
            if(!Blue(b.GetPixel(50,180+dy)) && Blue(b.GetPixel(50,181+dy)) &&
                b.GetPixel(110,193+dy).B>200) {
                candidates++;
                if(CardMatches(b,dy)) return DownloadCard(b,dy);
            }
        }
        Color sample=b.GetPixel(20,20);
        bool uniform=true;
        for(int y=20;y<b.Height && uniform;y+=80)
            for(int x=20;x<360;x+=80) if(b.GetPixel(x,y)!=sample) {uniform=false; break;}
        return new StoreFrame(uniform?"flat_samples":banner?"welcome_mismatch":card?"card_mismatch":"unrecognized");
    }
    // During first layout the same title can be painted before the rest
    // of the card has settled. Require consecutive identical views of the full card header and action.
    internal sealed class StoreStability {
        StoreFrame previous;
        string surface;
        int samples;
        internal bool Observe(StoreFrame frame,bool update=false) {
            string fingerprint=frame.Surface;
            bool same=(frame.Same(previous) || (frame.Inspect(update) && frame.Result==previous.Result))
                && surface==fingerprint;
            previous=frame;
            surface=fingerprint;
            samples=same?samples+1:1;
            return frame.Kind==2 ? samples>=4 : samples>=2;
        }
    }
    static StoreFrame ReadStore(IntPtr h,bool helper) {
        Rectangle r;
        if(!GetClientRect(h,out r)) return new StoreFrame("no_client");
        if(helper ? (r.Width!=440 || (r.Height!=221 && r.Height!=240)) : !StoreSize(r.Width,r.Height))
            return new StoreFrame("unexpected_size "+r.Width+"x"+r.Height);
        using(var b=new Bitmap(r.Width,r.Height)) {
            using(var g=Graphics.FromImage(b)) {
                var dc=g.GetHdc();
                try {if(!PrintWindow(h,dc,3)) return new StoreFrame("capture_failed");}
                finally {g.ReleaseHdc(dc);}
            }
            var match=IdentifyStore(b,helper);
            if(match.Inspect(true)) match.Surface=Digest(b,0,0,b.Width,b.Height);
            if(match.Kind==2) match.Surface=Digest(b,0,0,b.Width,Math.Min(260+match.Y,b.Height));
            return match;
        }
    }
    sealed class StoreTrace {
        string previous;
        int changes;
        internal StoreFrame Observe(IntPtr h,bool helper) {
            var f=ReadStore(h,helper);
            string state=(helper?"prompt=":"screen=")+f.Result+" dy="+f.Y;
            if(previous!=state && changes++<32) DesktopLog.Event("store "+state);
            previous=state;
            return f;
        }
        internal void Manual(string reason) {
            DesktopLog.Event("store manual reason="+reason+" last="+(previous??"none"));
        }
    }
    bool SelectAction(Process store,IntPtr h,StoreFrame expected,int x,int y,StoreOperation inspection=null) {
        if(!approved || stop.IsCancellationRequested || (expected.Kind!=1 && expected.Kind!=2)) return false;
        var current=ReadStore(h,false);
        if(!expected.Same(current) || (expected.Surface!=null && expected.Surface!=current.Surface) || !Owned(h,store) || stop.IsCancellationRequested) {
            DesktopLog.Event("store input refused recheck="+current.Result);
            return false;
        }
        if(inspection!=null && inspection.Phase!=0) return false;
        int pos=((y+current.Y)<<16)+x;
        bool sent=PostMessage(h,513,1,pos) && PostMessage(h,514,0,pos);
        if(!sent) {request=true;DesktopLog.Event("store input failed kind="+current.Kind);}
        return sent;
    }
    bool ContinueWelcome(Process store,IntPtr h,StoreFrame frame) {
        return frame.Kind==1 && SelectAction(store,h,frame,180,724);
    }
    bool DismissAnalytics(Process store,IntPtr h,StoreOperation op) {
        if(!approved || stop.IsCancellationRequested || !Owned(h,store) ||
           GetWindow(hostHandle,5)!=h || ReadStore(h,false).Kind!=6 ||
           op.Started || op.Phase!=0 || stop.IsCancellationRequested || !Owned(h,store)) return false;
        return PostMessage(h,0x100,27,0x10001) && PostMessage(h,0x101,27,unchecked((int)0xC0010001));
    }
    // A splash screen can resemble an incomplete card before the exact welcome
    // arrives. Inspection alone does not mean the welcome has been processed.
    internal static bool AwaitWelcome(bool inspecting,int phase) {
        return inspecting && phase==0;
    }
    internal static bool ManualDue(long elapsedMs,long stepStart,bool downloading) {
        return elapsedMs-stepStart>=(downloading?120000:45000);
    }
    internal static bool AdvanceDownload(int phase,int detail,long elapsedMs,ref int high,ref long stepStart) {
        if(phase!=9 || detail<1001 || detail>1100 || detail-1000<=high) return false;
        high=detail-1000;
        stepStart=elapsedMs;
        return true;
    }
    static void Reveal(IntPtr h) {
        var area=Screen.PrimaryScreen.WorkingArea;
        Rectangle r;
        if(GetClientRect(h,out r)) SetWindowPos(h,IntPtr.Zero,area.Left+Math.Max(0,(area.Width-r.Width)/2),
            area.Top+Math.Max(0,(area.Height-r.Height-40)/2),0,0,21);
        ShowWindowAsync(h,9); SetForegroundWindow(h);
    }
    // Win.apk needs a visible surface for PrintWindow. Create it as a child of
    // an already transparent, non-activating host, never a standalone store.
    internal sealed class StoreHost : Form {
        // Windows may clamp a top-level form to the working area (e.g. 1024x768).
        // Embed in a fixed child instead. Only resize it once input is manual.
        internal readonly Panel Surface=new Panel {Size=new Size(360,800)};
        protected override bool ShowWithoutActivation { get { return true; } }
        internal StoreHost() {
            FormBorderStyle=FormBorderStyle.FixedToolWindow;
            Text="RuStore";
            AutoScaleMode=AutoScaleMode.None;
            ClientSize=Surface.Size;
            Controls.Add(Surface);
            StartPosition=FormStartPosition.CenterScreen;
            ShowInTaskbar=false;
            Opacity=0;
        }
        internal void FitSurface() {
            var area=Screen.FromControl(this).WorkingArea;
            if(ClientSize.Height<800 || Height>area.Height) {
                Surface.Size=ClientSize=new Size(360,CompactHeight);
                Location=new Point(area.Left+(area.Width-Width)/2,area.Top+Math.Max(0,(area.Height-Height)/2));
            }
        }
        internal void Present(IntPtr child) {
            var area=Screen.FromControl(this).WorkingArea;
            Size=new Size(Math.Min(Width,area.Width),Math.Min(Height,area.Height));
            Location=new Point(area.Left+(area.Width-Width)/2,area.Top+(area.Height-Height)/2);
            Surface.Size=ClientSize;
            if(GetWindow(Surface.Handle,5)==child &&
                !SetWindowPos(child,IntPtr.Zero,0,0,Surface.Width,Surface.Height,0x4014))
                DesktopLog.Event("store manual resize failed");
            Opacity=1;
            Activate();
        }
    }
    StoreHost host;
    IntPtr hostHandle;
    void PresentStore(IntPtr child) {
        if(GetWindow(hostHandle,5)==child) Invoke((Action)delegate {host.Present(child);});
        else Reveal(child);
    }
    static void CloseOwn(Process p,IntPtr h) {
        if(p.HasExited) return;
        if(!Owned(h,p)) {
            p.Refresh();
            try { h=p.MainWindowHandle; }
            catch(InvalidOperationException) { if(p.HasExited) return; throw; }
        }
        if(Owned(h,p)) {
            ShowWindowAsync(h,0);
            PostMessage(h,16,0,0);
            if(p.WaitForExit(8000)) return;
        }
        // No window yet, or a non-responsive runtime. Closing the private job
        // also covers any children, without searching by name or profile.
        DesktopLog.Event("store closing job");
    }
    static IntPtr Helper(Process store) {
        foreach(var p in Process.GetProcessesByName("Win.apk")) using(p) {
            try {
                if(p.HasExited || !p.MainModule.FileName.Equals(Path.Combine(R.Root,@"Win.apk\Win.apk.exe"),StringComparison.OrdinalIgnoreCase)) continue;
                var data=new IntPtr[6]; int used;
                if(NtQueryInformationProcess(p.Handle,0,data,data.Length*IntPtr.Size,out used)==0 &&
                   used==data.Length*IntPtr.Size && data[5].ToInt64()==store.Id && Owned(p.MainWindowHandle,p)) return p.MainWindowHandle;
            } catch(System.ComponentModel.Win32Exception) {continue;}
            catch(InvalidOperationException) {continue;}
        }
        return IntPtr.Zero;
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern int GetClassName(IntPtr window,System.Text.StringBuilder name,int size);

    static void CloseVerifiedHelper(Process store,StoreOperation op) {
        int pid=op.HelperPid;
        if(pid<=0 || op.State!=2) return;
        var window=Helper(store);
        int owner;
        var name=new System.Text.StringBuilder(128);
        if(window==IntPtr.Zero || GetWindowThreadProcessId(window,out owner)==0 || owner!=pid ||
           GetClassName(window,name,name.Capacity)==0 || name.ToString()!="WinApkInstall") return;
        try {
            using(var installer=Process.GetProcessById(pid)) {
                if(installer.StartTime<store.StartTime || !Owned(window,installer) || Helper(store)!=window) return;
                if(PostMessage(window,16,0,0) && installer.WaitForExit(5000))
                    DesktopLog.Event("store helper closed");
            }
        } catch(ArgumentException) {DesktopLog.Event("store helper exited");}
          catch(InvalidOperationException) {DesktopLog.Event("store helper unavailable");}
          catch(System.ComponentModel.Win32Exception) {DesktopLog.Event("store helper inaccessible");}
    }
    internal static bool StoreExpired(bool opened,TimeSpan elapsed) {
        return elapsed>=TimeSpan.FromMinutes(opened?8:25);
    }
    internal static ProcessStartInfo StoreStart() {
        var start=R.Launch(null);
        start.EnvironmentVariables["WINAPK_SR_STORE"]="1";
        // The converter runs in its own JVM. Keep the process heap ceiling and trust store.
        start.EnvironmentVariables["JAVA_TOOL_OPTIONS"]+=" -XX:TieredStopAtLevel=1";
#if SR_DOWNLOAD_STORE
        // The store launcher also starts the installer and DEX tools. Keep their original heap ceilings.
        start.EnvironmentVariables["JAVA_TOOL_OPTIONS"]+=" -Xms32m -XX:+UseSerialGC";
#endif
        return start;
    }
    // Native peer in desktop_helper.py. PID, helper PID, state, offered code,
    // verified code, automatic consent, two bounded UTF-16 version names.
    internal sealed class StoreOperation : IDisposable {
        readonly System.IO.MemoryMappedFiles.MemoryMappedFile map;
        readonly System.IO.MemoryMappedFiles.MemoryMappedViewAccessor view;
        readonly Semaphore gate;
        internal StoreOperation(ProcessStartInfo start,int code,string name) {
            string key=@"Local\SR.Store."+Guid.NewGuid().ToString("N");
            map=System.IO.MemoryMappedFiles.MemoryMappedFile.CreateNew(key,148);
            view=map.CreateViewAccessor(0,148);
            gate=new Semaphore(1,1,key+".write");
#if SR_PILOT && !SR_API
            if(start.EnvironmentVariables["SR_STORE_DISCOVER"]!=null && !CancelBeforeWrite())
                throw new InvalidOperationException();
#endif
            start.EnvironmentVariables["SR_STORE_OPERATION"]=key;
            start.EnvironmentVariables["SR_STORE_PROFILE"]=R.Profile;
            view.Write(12,code);
            if(code!=0) {
                if(String.IsNullOrEmpty(name) || name.Length>27) throw new InvalidDataException();
                var data=System.Text.Encoding.Unicode.GetBytes(name);
                view.WriteArray(24,data,0,data.Length);
            }
        }
        internal void Bind(int pid) {view.Write(0,pid);}
        internal void Automatic(bool enabled) {
            lock(sync) view.Write(20,enabled && !revoked ? 1 : 0);
        }
        // Offsets 120..147 belong to StoreBridge.inc. The UIA slot is
        // independent of the semaphore used by the package writer.
        readonly object sync=new object();
        bool revoked;
        internal int UiaDetail {get{return view.ReadInt32(144);}}
        internal int Phase {get{return view.ReadInt32(120);}}
        internal long Node {get{return view.ReadInt64(128);}}
        internal void Arm(IntPtr window) {
            lock(sync) {
                if(revoked || window==IntPtr.Zero || view.ReadInt32(124)!=0) return;
                view.Write(136,window.ToInt64());
                Thread.MemoryBarrier();
                view.Write(124,1);
            }
        }
        internal bool Permit(int phase,long node) {
            lock(sync) {
                if(revoked || Started || State!=0 || Phase!=phase || node==0 || Node!=node ||
                   (phase!=2 && phase!=4 && phase!=6 && phase!=10 && phase!=12) || view.ReadInt32(124)!=1) return false;
                view.Write(124,phase);
                return true;
            }
        }
        internal void Revoke() {
            lock(sync) {
                revoked=true;
                view.Write(124,-1);
                Thread.MemoryBarrier();
                Automatic(false);
            }
        }
        internal int HelperPid {get{return view.ReadInt32(4);}}
        internal bool Started {get{return HelperPid!=0;}}
        // The callback and the polling thread must agree which side won
        // the one-shot semaphore. Never release it back to the installer.
        bool writeBlocked;
        internal bool CancelBeforeWrite() {
            lock(sync) {
                if(!writeBlocked) writeBlocked=gate.WaitOne(0);
                return writeBlocked;
            }
        }
        internal CancellationTokenRegistration WatchCancellation(CancellationToken token) {
            return token.Register(delegate {
                CancelBeforeWrite();
                Revoke();
            });
        }
        internal int State {get{return view.ReadInt32(8);}}
#if SR_PILOT && !SR_API
        internal bool NoNewerPackage(int installed) {
            int code=view.ReadInt32(16);
            return State==7 && Started && writeBlocked && installed==view.ReadInt32(12) &&
                code>0 && code<=installed;
        }
        internal StoreVersion Candidate(int installed) {
            var data=new byte[56];
            view.ReadArray(64,data,0,data.Length);
            if(State!=6 || !Started || !writeBlocked || installed!=view.ReadInt32(12))
                throw new InvalidDataException("Не удалось проверить ответ RuStore.");
            return StoreVersion.Candidate(installed,view.ReadInt32(16),System.Text.Encoding.Unicode.GetString(data).TrimEnd('\0'));
        }
#endif
        internal bool Verified(int code,string name) {
            var data=new byte[56];
            view.ReadArray(64,data,0,data.Length);
            return State==2 && Started && code>0 && code==view.ReadInt32(16) &&
                name==System.Text.Encoding.Unicode.GetString(data).TrimEnd('\0');
        }
        public void Dispose() {gate.Dispose();view.Dispose();map.Dispose();}
    }
#endif
    internal static string LocalApp(string path) {
#if SR_PROFILES
        if(StoreVersion.Read(path)==null) return null;
#endif
        return R.Installed(path);
    }
    bool repair;
    internal static bool Ready(string path) {
        try {return LocalApp(path)!=null;}
        catch(Exception e) {DesktopLog.Fault("store local",e);return false;}
    }
#if !SR_API_VM216
    internal const string StoreUnavailable="RuStore пока не предлагает обновление. Повторите проверку позже.";
#if SR_PILOT && !SR_API
    internal static bool RetryEmptyScreen(int code,long elapsed,bool interacted,bool started,int phase,string frame) {
        return code>0 && !interacted && !started && phase==0 && frame=="flat_samples" &&
            ManualDue(elapsed,0,false);
    }
    internal static bool RetryClosedLink(int code,bool sent,bool started,string reason,int phase,int detail) {
        // StoreUi.pendingDetail: closed, original card present, not expired.
        return code>0 && !sent && !started && reason=="uia_refused" && phase==-1 && detail==26;
    }
#endif
    void Install() {
        if(!approved) throw new InvalidDataException("Для установки подтвердите условия RuStore.");
#if SR_DOWNLOAD_STORE
        Stage("Загружаем RuStore…","Проверяем файл с сайта магазина",0);
        using(StoreDownload.Open(stop.Token,p=>progress=p)) InstallVerifiedStore();
    }
    void InstallVerifiedStore() {
#endif
        var token=stop.Token;
        Stage("Подготавливаем RuStore…","При первом запуске это может занять несколько минут",-1);
        var start=StoreStart();
#if SR_PILOT && !SR_API
        if(discovery) start.EnvironmentVariables["SR_STORE_DISCOVER"]="1";
#endif
        start.EnvironmentVariables["WINAPK_VIEW_URL"]=Card;
        int storeHeight=800;
        Invoke((Action)delegate {
            host=new StoreHost();
            host.FormClosing+=delegate(object sender,FormClosingEventArgs e) {
                if(busy) { e.Cancel=true; Close(); }
            };
            host.Show();
            host.FitSurface();
            storeHeight=host.Surface.Height;
            hostHandle=host.Surface.Handle;
            DesktopLog.Event("store viewport="+host.ClientSize.Width+"x"+host.ClientSize.Height+
                " surface="+host.Surface.Width+"x"+host.Surface.Height);
        });
        start.EnvironmentVariables["WINAPK_EMBED_PARENT"]=hostHandle.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.EnvironmentVariables["WINAPK_PHONE_SIZE"]="360x"+storeHeight.ToString(System.Globalization.CultureInfo.InvariantCulture);
#if SR_API
        RunStore(start,false,true);
#else
        if(updateCode==0) start.EnvironmentVariables["SR_DESKTOP_INSTALL"]="1";
        else start.EnvironmentVariables["SR_STORE_UPDATE_CODE"]=updateCode.ToString(System.Globalization.CultureInfo.InvariantCulture);
        bool automatic=false;
#if SR_STORE_UIA
        automatic=true;
        if(automatic) start.EnvironmentVariables["SR_STORE_UIA"]="1";
#endif
#if SR_PILOT && !SR_API
        storeRetry=StoreRetry.None;
#endif
        if(!RunStore(start,automatic,false)) return;
        token.ThrowIfCancellationRequested();
#if SR_PILOT && !SR_API
        // Both failures share one retry, after the previous Job is gone.
        if(storeRetry!=StoreRetry.None) {
            bool empty=storeRetry==StoreRetry.EmptyScreen;
            DesktopLog.Event(empty?"store retry empty first screen":"store new card verification");
            Stage(empty?"Повторно открываем RuStore…":"Повторно проверяем ссылку в RuStore…","",-1);
            if(!RunStore(start,true,false)) return;
            token.ThrowIfCancellationRequested();
        }
#endif
        start.EnvironmentVariables.Remove("SR_STORE_UIA");
        start.EnvironmentVariables.Remove("SR_DESKTOP_INSTALL");
        DesktopLog.Event("store manual restart");
        Stage("Открываем RuStore…",updateCode==0?"Продолжите установку вручную":"Продолжите обновление вручную",-1);
        RunStore(start,false,true);
#endif
    }

    // Manual mode never resumes input. Describe only a stable, verified screen.
    internal void ManualGuidance(StoreFrame frame,bool stable,ref int lastKind) {
        if(frame.Kind==lastKind) return;
        if(stable && frame.Kind==1) {
            lastKind=1;
            updateNotice="Если согласны с условиями магазина";
            Stage("Нажмите «Продолжить» в RuStore",updateNotice,-1);
#if SR_PILOT && !SR_API
        } else if(stable && frame.Kind==2 && updateCode>0) {
            lastKind=2;
            updateNotice=discovery?"Установка при проверке заблокирована":"Проверьте издателя — ООО «ЯНДЕКС»";
            Stage("Нажмите «Скачать» под «СмартРезерв»",updateNotice,-1);
#endif
        } else if(lastKind!=0) {
            lastKind=0;
            updateNotice="Дождитесь ответа магазина";
            Stage("Продолжите в RuStore",updateNotice,-1);
        }
    }

    // A private share sink is valid until process exit. Never show that process
    // for manual sharing, even when the automatic request was cancelled.
    bool RunStore(ProcessStartInfo start,bool automatic,bool manual) {
        var token=stop.Token;
        bool restart=false,verified=false;
        request=manual;
        var elapsed=Stopwatch.StartNew();
#if SR_API
        // The interactive installer always receives an empty owner home. Compare
        // with the previous verified version before committing the transaction.
        using(var op=new StoreOperation(start,0,null))
#else
        using(var op=new StoreOperation(start,updateCode,updateName))
#endif
        using(var registration=op.WatchCancellation(token))
        using(var lifetime=StoreJob.Start(start)) {
            var store=lifetime.Child;
            op.Bind(store.Id);
            DesktopLog.Track(store,"store");
            IntPtr h=IntPtr.Zero, dialog=IntPtr.Zero;
            bool opened=false, slow=false, sent=false, welcome=false, inspecting=false, fallback=false;
#if SR_STORE_UIA
            StoreAutomation ui=null;
#endif
            var stability=new StoreStability();
            var trace=new StoreTrace();
            long stepStart=0;
#if SR_STORE_UIA
            int downloaded=0;
#if SR_SHARED_STORE
            int coveredSamples=0;
#endif
#endif
            bool waitingNotice=false,ownerReported=false;
            bool backSent=false,manualSheet=false;
            int manualKind=0;
            string reason=null;
            try {
                while(true) {
                    Thread.Sleep(automatic && welcome && !sent ? 90 : 250);
                    if(token.IsCancellationRequested && !committing && op.CancelBeforeWrite())
                        token.ThrowIfCancellationRequested();
                    // The installer belongs to the job but can outlive the store.
                    // Block a late write or let the winner publish its final result.
                    bool stopping=store.HasExited || StoreExpired(opened,elapsed.Elapsed);
                    if(stopping && op.CancelBeforeWrite()) break;
                    int state=op.State;
#if SR_PILOT && !SR_API
                    if(discovery && state==6) {
                        candidate=op.Candidate(updateCode);
                        return false;
                    }
                    if(discovery && state==7) {
                        if(!op.NoNewerPackage(updateCode)) throw new InvalidDataException("Не удалось проверить версию в RuStore.");
                        DesktopLog.Event("store package not newer");
                        return false;
                    }
                    if(discovery && (state==1 || state==2))
                        throw new InvalidDataException("Не удалось подтвердить режим проверки RuStore.");
#endif
                    if(state==1 || (state==0 && stopping)) {
                        if(!lifetime.HasWriter(op.HelperPid)) {
                            // The final report can race the process exit.
                            state=op.State;
                            if(state==0 || state==1)
                                throw new InvalidDataException("Установщик завершился без подтверждения. Проверьте установку в RuStore.");
                        } else if(state==0) continue;
                    }
                    if(state==3) throw new InvalidDataException("Установка отменена. Можно повторить через RuStore.");
                    if(state==4) throw new InvalidDataException("RuStore: не совпали пакет, подпись или версия.");
                    if(state==5) throw new InvalidDataException("Ошибка установки. Закройте приложение и повторите.");
                    if(state==1) {
                        if(!committing) {
                            committing=true;
                            elapsed.Restart();
                            Stage("Устанавливаем SmartReserve…","Дождитесь завершения записи",-1);
                        }
                        continue;
                    }
                    if(state==2) {
                        Stage("Проверяем установку…","Проверяем источник и версию",-1);
                        app=LocalApp(R.Profile);
#if SR_PROFILES
                        var actual=StoreVersion.Read(R.Profile);
                        if(actual==null || !op.Verified(actual.Code,actual.Name)
#if !SR_API
                           || (updateCode!=0 && (actual.Code!=updateCode || actual.Name!=updateName))
#endif
                           )
                            throw new InvalidDataException("Версия после установки не подтверждена.");
#endif
                        if(app==null) throw new InvalidDataException("Не удалось подтвердить установку через RuStore.");
                        DesktopLog.Event("store installed");
                        verified=true;
                        return false;
                    }
                    if(!opened && !slow && elapsed.Elapsed.TotalMinutes>=3) {
                        slow=true;
                        Stage("Подготавливаем RuStore…","На медленном компьютере подготовка может занять до 25 минут.",-1);
                    }
                    if(h==IntPtr.Zero) {
                        h=GetWindow(hostHandle,5);
                        if(h==IntPtr.Zero) {
                            store.Refresh(); h=store.MainWindowHandle;
                            if(h==IntPtr.Zero) continue;
                            request=true; reason="external_window";
                        }
                    }
                    if(!Owned(h,store)) {
                        if(automatic && opened) {
                            op.Revoke();
                            if(!op.CancelBeforeWrite()) continue;
                            restart=true;
                            return true;
                        }
                        if(!ownerReported) {DesktopLog.Event("store owner mismatch");ownerReported=true;}
                        h=IntPtr.Zero;
                        continue;
                    }
                    if(!opened) {
                        opened=true;
                        Rectangle actual;
                        GetClientRect(h,out actual);
                        DesktopLog.Event("store window ms="+elapsed.ElapsedMilliseconds+" client="+actual.Width+"x"+actual.Height);
                        elapsed.Restart();
                        Stage("Подготавливаем приложение…","Открываем страницу СмартРезерва в RuStore",-1);
                    }
                    var helper=Helper(store);
                    if(helper!=IntPtr.Zero && helper!=dialog) {
                        dialog=helper;
                        fallback=true;
                        op.Revoke();
                        trace.Manual("explicit_prompt");
                        updateNotice="Проверьте разрешения и издателя приложения";
                        Stage("Проверьте запрос установки","Проверьте разрешения и издателя приложения",-1);
                        Reveal(helper);
                    }
                    if(op.Started || helper!=IntPtr.Zero) continue;
                    // A sheet can appear after the welcome page, while the UIA
                    // provider is covered. Never invoke its recommendation button.
                    bool observing=!sent && op.Phase==0;
#if SR_PILOT && !SR_API
                    // The button can change from Download to Open without an
                    // installer ever starting. Do not wait for the transfer timeout.
                    observing|=discovery && (sent || op.Phase<0);
#endif
                    var frame=observing?trace.Observe(h,false):default(StoreFrame);
                    bool stable=observing && stability.Observe(frame,updateCode!=0);
                    if(observing && frame.Kind==6 && !sent && op.Phase==0) {
                        if(!fallback && !backSent && !stable) continue;
                        if(!fallback && !backSent && stable && DismissAnalytics(store,h,op)) {
                            backSent=true;
                            stepStart=elapsed.ElapsedMilliseconds;
                            DesktopLog.Event("store analytics back");
                            continue;
                        }
                        if(fallback) {
                            manualKind=0;
                            manualSheet=true;
                            updateNotice="Закройте предложение клавишей Esc";
                            Stage("Закройте предложение в RuStore","Нажмите Esc в окне RuStore. Включать аналитику не нужно.",-1);
                            continue;
                        }
                        if(backSent && !ManualDue(elapsed.ElapsedMilliseconds,stepStart,false)) continue;
                        request=true;
                        reason="analytics_sheet";
                    } else if(manualSheet && stable) {
                        manualSheet=false;
                        updateNotice="Проверьте приложение и издателя";
                        Stage("Продолжите в RuStore","Проверьте приложение и издателя",-1);
                    }
                    if(manual && fallback && observing) ManualGuidance(frame,stable,ref manualKind);
                    if(frame.Kind==5) {
                        if(!stable || op.Started) continue;
                        DesktopLog.Event("store open only");
#if SR_PILOT && !SR_API
                        if(discovery) return false;
#endif
                        throw new InvalidDataException(updateCode==0?
                            "RuStore предлагает только открыть приложение. Проверьте установку позже.":
                            StoreUnavailable);
                    }
#if SR_STORE_UIA
                    if(automatic && (welcome || inspecting) && !request && !fallback) {
                        if(ui==null) ui=new StoreAutomation(op,store,hostHandle,h);
                        int phase=ui.Observe();
#if SR_SHARED_STORE
                        // Never invoke a covered button. Hand off via the existing revocation
                        // and manual restart path when the obstruction persists.
                        coveredSamples=phase==0 && !sent && updateCode==0 && op.UiaDetail==39
                            ? coveredSamples+1 : 0;
                        if(coveredSamples>=4) {request=true; reason="button_covered";}
#endif
                        if(inspecting && !AwaitWelcome(inspecting,phase)) {
                            inspecting=false;
                            welcome=true;
                        }
                        if(phase<0) {request=true; reason="uia_refused";}
                        else if((phase==8 || phase==9) && !sent) {
                            sent=true;
                            if(!token.IsCancellationRequested) op.Automatic(true);
                            elapsed.Restart(); stepStart=0;
                            DesktopLog.Event("store download");
                            Stage(updateCode==0?"Скачиваем SmartReserve…":"Скачиваем обновление…","Ожидаем загрузку из RuStore",-1);
                        }
                        if(sent && phase==9 && AdvanceDownload(phase,op.UiaDetail,elapsed.ElapsedMilliseconds,ref downloaded,ref stepStart)) {
                            DesktopLog.Event("store download percent="+downloaded);
                            progress=downloaded;
                        }
                    }
#endif
                    if(request || (!fallback && ManualDue(elapsed.ElapsedMilliseconds,stepStart,sent))) {
#if SR_PILOT && !SR_API
                        bool interacted=request || fallback || inspecting || welcome || backSent || sent;
#endif
                        request=false; fallback=true; op.Revoke();
                        if(automatic && !op.CancelBeforeWrite()) continue;
#if SR_PILOT && !SR_API
                        if(automatic && storeRetry==StoreRetry.None) {
                            if(RetryEmptyScreen(updateCode,elapsed.ElapsedMilliseconds,interacted,op.Started,op.Phase,frame.Result))
                                storeRetry=StoreRetry.EmptyScreen;
                            else if(RetryClosedLink(updateCode,sent,op.Started,reason,op.Phase,op.UiaDetail))
                                storeRetry=StoreRetry.ClosedLink;
                            if(storeRetry!=StoreRetry.None) { restart=true; return true; }
                        }
#endif
                        trace.Manual(reason??(sent?"download_wait":welcome?"card_wait":"first_screen_wait"));
                        if(automatic) { restart=true; return true; }
                        PresentStore(h);
                        updateNotice=sent?"Проверьте загрузку в RuStore":"Выполните следующий шаг в окне магазина";
                        Stage("Продолжите в RuStore",updateNotice,-1);
                    }
                    if(fallback || sent || (automatic && welcome)) continue;
                    if(!waitingNotice && elapsed.ElapsedMilliseconds-stepStart>=20000) {
                        waitingNotice=true;
                        Stage("Ждём ответа RuStore…","Если потребуется ваше участие, магазин откроется автоматически.",-1);
                        DesktopLog.Event("store waiting stage="+(welcome?"card":"first_screen"));
                    }
                    if(frame.Result=="ambiguous_card") {request=true; reason="ambiguous_card"; continue;}
                    if(!stable) continue;
                    if(inspecting && !AwaitWelcome(inspecting,op.Phase)) continue;
                    if(!welcome && frame.Kind==1 && (inspecting
                            ? SelectAction(store,h,frame,180,724,op)
                            : ContinueWelcome(store,h,frame))) {
                        if(inspecting) DesktopLog.Event("store late welcome");
                        inspecting=false;
                        welcome=true;
                        stepStart=elapsed.ElapsedMilliseconds;
                        waitingNotice=false;
                        DesktopLog.Event("store welcome");
                        Stage("Подготавливаем приложение…","Проверяем название и издателя",-1);
                    } else if(automatic && !inspecting && (frame.Kind==2 || frame.Inspect(updateCode!=0))) {
                        inspecting=frame.Inspect(updateCode!=0);
                        welcome=!inspecting;
                        if(inspecting) DesktopLog.Event("store inspect welcome");
                        stepStart=elapsed.ElapsedMilliseconds;
                    } else if(!automatic && frame.Kind==2 && SelectAction(store,h,frame,180,205)) {
                        sent=true; op.Automatic(true); elapsed.Restart(); stepStart=0;
                        DesktopLog.Event("store download");
                        Stage(updateCode==0?"Скачиваем SmartReserve…":"Скачиваем обновление…","Ожидаем загрузку из RuStore",-1);
                    }
                }
                DesktopLog.Event(store.HasExited?"store early exit":"store timeout opened="+opened);
                if(!opened) throw new InvalidDataException(store.HasExited?
                    "RuStore завершился до открытия окна. Повторите запуск.":
                    "Окно RuStore не открылось за 25 минут. Повторите запуск.");
                throw new InvalidDataException("Установка не завершена. Проверьте интернет и повторите.");
            } finally {
                op.Revoke();
                committing=false;
                try {
                    if(!store.HasExited) {
                        if(verified) CloseVerifiedHelper(store,op);
                        CloseOwn(store,h);
                    }
                    if(restart && !lifetime.StopBeforeManual(7000))
                        throw new InvalidDataException("RuStore ещё завершает работу. Повторите запуск позже.");
                } finally {
                    lifetime.Stop();
                    DesktopLog.End(store,false);
                }
            }
        }
    }
#endif
#if SR_API
    internal RuStoreApi ApiProgress() {
        updateNotice="Во время загрузки можно продолжать работу";
        return new RuStoreApi(stop.Token,Stage);
    }
#if !SR_API_VM216
    internal void ManualUpdate(RuStoreApi api,StoreVersion local) {
        updateNotice="В RuStore нажмите «Скачать»";
        api.UpdateFromStore(Install,local);
    }
#endif
    internal void WaitingPermission() {
        Stage("Ответьте на запрос СмартРезерва…","",-1);
        updateNotice="После ответа продолжим обновление";
    }
    internal void EndManualStore() {
#if !SR_API_VM216
        if(host!=null) { host.Dispose(); host=null; hostHandle=IntPtr.Zero; }
#endif
    }
    internal void CommitApi(RuStoreApi api,StoreVersion local) {
        committing=true;
        try {api.Commit(local);} finally {committing=false;}
    }
#endif
    async void Begin() {
        busy=true;failed=false;
#if !SR_API_VM216
        request=false;
#endif
        try {
            await Task.Run(delegate {
#if SR_API
                if(!approved && profileCaption==null) RuStoreApi.Sweep(stop.Token);
#endif
                Components();
#if SR_API
                var sharedClock=Stopwatch.StartNew();
                bool existing=RuStoreApi.Existing();
                DesktopLog.Event("shared check ms="+sharedClock.ElapsedMilliseconds);
                if(!existing) {
#if SR_API_VM216
                    using(var api=new RuStoreApi(stop.Token,Stage)) api.PrepareFixture(PackagePath);
#else
                    if(!approved) return;
                    using(var api=new RuStoreApi(stop.Token,Stage)) {
                        if(manualInstall) {
                            api.InstallFromStore(Install);
                            return;
                        }
                        api.Download(null);
                        committing=true;
                        try {api.Commit(null);} finally {committing=false;}
                    }
#endif
                }
                app=LocalApp(R.Profile);
#elif SR_VM_216
                if(!File.Exists(Path.Combine(R.BaseHome,"code.v1"))) PrepareVm216();
                app=LocalApp(R.Profile);
                if(app==null) throw new InvalidDataException("Не удалось проверить установку на стенде.");
#else
                app=approved?null:LocalApp(R.Profile);
                if(app==null && !approved) return;
#endif
                DesktopLog.Event("installed="+(app!=null));
#if !SR_API
                if(app==null) Install();
#if SR_PILOT
                SharedProbe.Verify(approved);
#endif
#endif
                stop.Token.ThrowIfCancellationRequested();
                if(app==null) throw new InvalidDataException("Повторите установку через RuStore.");
            });
            if(app==null && !approved) {
                busy=false;
                if(!closing) ShowSetup();
                return;
            }
            LaunchStage("Запускаем SmartReserve…","Готовим рабочее окно",-1);
            busy=false;
            if(!closing) {
                Hide();
                splash=this;
                DialogResult=DialogResult.OK;
            }
        } catch(Exception ex) {
#if SR_API && !SR_API_VM216
            if(ex is RuStoreApi.Unavailable && approved && !manualInstall && !closing) {
                DesktopLog.Event("api unavailable");
                ShowStoreAction();
                return;
            }
#endif
            if(ex is OperationCanceledException) DesktopLog.Event("cancelled");
            else DesktopLog.Fault("prepare",ex);
            failed=true;
            app=null;
            Stage("Не удалось запустить SmartReserve",ex is InvalidDataException ? ex.Message : "Проверьте доступ к папке и свободное место. Код "+ex.HResult,0);
        } finally {
            busy=false;
#if !SR_API_VM216
            if(host!=null) { host.Dispose(); host=null; hostHandle=IntPtr.Zero; }
#endif
            if(closing) Close();
        }
    }
    internal static void AppStarted(Process p,bool embedded=false) {
        if(launched || p.HasExited) return;
        p.Refresh();
        if(embedded || p.MainWindowHandle!=IntPtr.Zero) {
            launched=true;
            DesktopLog.Event("main window visible");
            splash.animation.Stop(); splash.Hide();
        }
    }
#if SR_PROFILES
    string setupHardware,setupMonitoring;
    internal static string InstallationOwner(string id) {
#if SR_PILOT
        return SharedProbe.Owner;
#else
        return id;
#endif
    }
    internal static Desktop Prepare(string id,string profileName,bool returning,ProfileBook book) {
        R.Selected=InstallationOwner(id);
        launched=false;
        runtimeId=0;
        var f=new Desktop(false,profileName,returning);
        f.setupHardware=book.Hardware;
        f.setupMonitoring="Отслеживание неактивных профилей "+(book.Monitor?"включено":"выключено");
        if(f.ShowDialog()!=DialogResult.OK || f.app==null) { f.Dispose(); return null; }
#if SR_PILOT
        R.Selected=id;
        R.PrepareProfile();
#endif
        f.Show();
        return f;
    }
    internal ProcessStartInfo AppLaunch(Restaurant item) {
        if(item.Id!=R.Selected) throw new InvalidOperationException("Выбран другой профиль.");
        var start=R.Launch(app);
        start.EnvironmentVariables["SR_DESKTOP_MODEL"]=item.Model;
#if !SR_PILOT
        if(approved) start.EnvironmentVariables["SR_DESKTOP_WINDOW"]=Handle.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture);
#endif
        return start;
    }
#endif
    // Locate the UI thread by instance, even when its visible form changes.
    internal sealed class InstanceWindow : NativeWindow, IDisposable {
        static readonly IntPtr MessageOnly=new IntPtr(-3);
        delegate bool Visit(IntPtr hwnd,IntPtr data);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string type,string title);
        [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint thread,Visit visit,IntPtr data);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        internal InstanceWindow(string name) {
            CreateHandle(new CreateParams {Parent=MessageOnly,Caption=name});
        }
        public void Dispose() { DestroyHandle(); }
        internal static bool ActivateExisting(string name) {
            var elapsed=Stopwatch.StartNew();
            do {
                var marker=FindWindowEx(MessageOnly,IntPtr.Zero,null,name);
                int pid;
                uint thread=GetWindowThreadProcessId(marker,out pid);
                if(thread!=0) {
                    IntPtr target=IntPtr.Zero;
                    EnumThreadWindows(thread,delegate(IntPtr hwnd,IntPtr unused) {
                        if(!IsWindowVisible(hwnd) || !IsWindowEnabled(hwnd)) return true;
                        target=hwnd;
                        return false;
                    },IntPtr.Zero);
                    if(target!=IntPtr.Zero) {
                        if(IsIconic(target)) ShowWindowAsync(target,9);
                        SetForegroundWindow(target);
                        return true;
                    }
                }
                Thread.Sleep(50);
            } while(elapsed.ElapsedMilliseconds<2000);
            return false;
        }
    }
    [STAThread] internal static int Main(string[] args) {
#if SR_PROFILES && !SR_NATIVE_HOST
        ProfileBook.LongPaths();
#endif
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        if(args.Length==1 && args[0]=="--preview") {
            using(var f=new Desktop(true)) {
                f.ShowSetup(); f.Opacity=0; f.Show();
                using(var b=new Bitmap(f.Width,f.Height)) {f.DrawToBitmap(b,f.ClientRectangle);b.Save("desktop-preview.png",System.Drawing.Imaging.ImageFormat.Png);}
            }
            return 0;
        }
        if(args.Length!=0) return 2;
        bool first;
#if SR_API
        string instance=@"Local\SmartReserveDesktopApi-"+Path.GetFileName(R.BaseHome);
#else
        string instance=@"Local\SmartReserveDesktop110";
#endif
        using(var mutex=new Mutex(true,instance,out first))
        using(var marker=first?new InstanceWindow(instance):null)
        {
            if(!first) return InstanceWindow.ActivateExisting(instance)?0:1;
            if(new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) {
                MessageBox.Show("Запустите SR Desktop без прав администратора.");return 3;
            }
            int result=4;
            try {
#if SR_API || SR_SHARED_STORE
                try {R.RequireLayout(R.BaseHome);}
                catch(InvalidDataException ex) {MessageBox.Show(ex.Message,"SR Desktop");return 4;}
#endif
                DesktopLog.Start(R.BaseHome);
#if SR_PROFILES
#if !SR_PILOT || (SR_API && !SR_API_VM216)
                DesktopUpdate.Cleanup();
#endif
                DateTime interruptedAt;
                var interrupted=DesktopLog.TakeInterrupted(out interruptedAt);
                if(interrupted!=null) ProfilePanel.OfferCrash(interrupted,interruptedAt,true);
                DesktopLog.BeginSession();
                return result=Profiles.Run();
#else
                using(var f=new Desktop(false)) {
                    if(f.ShowDialog()!=DialogResult.OK || f.app==null) return result=1;
                    f.Show();
                    var start=R.Launch(f.app);
                    start.EnvironmentVariables.Remove("SR_DESKTOP_WINDOW");
                    if(f.approved) start.EnvironmentVariables["SR_DESKTOP_WINDOW"]=f.Handle.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture);
                    return result=Push110.Run(start,false);
                }
#endif
            } catch(Exception e) {
                DesktopLog.Fault("startup",e);
#if SR_PROFILES
                if(!(e is IOException || e is InvalidDataException || e is UnauthorizedAccessException)) {
                    DesktopLog.EndSession();
                    ProfilePanel.OfferCrash(DesktopLog.Report(),DateTime.Now);
                    return 4;
                }
#endif
                MessageBox.Show("Ошибка запуска. Код "+e.HResult,"SR Desktop");return 4;
            }
            finally {
#if SR_PROFILES
#if !SR_PILOT || (SR_API && !SR_API_VM216)
                DesktopUpdate.Finish(result==0);
#endif
#endif
                DesktopLog.Stop(result);
            }
        }
    }
}
