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

internal sealed class Desktop : Form {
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
    readonly Image logo;
    readonly float scale;
    readonly CancellationTokenSource stop=new CancellationTokenSource();
    readonly System.Windows.Forms.Timer animation=new System.Windows.Forms.Timer();
    readonly Stopwatch watch=Stopwatch.StartNew();
    volatile string status="Проверяем совместимость…", hint="Windows  •  Процессор  •  Место на диске";
    volatile int progress;
    volatile bool failed, request, busy;
    string app;
    bool closing;
    readonly bool preview;
    readonly string profileCaption;
    readonly string profileAction;
    const string Terms="https://www.rustore.ru/help/legal/terms-of-use";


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
    void ShowSetup() {
        setup=true;
        const string linkText="правила RuStore";
        rules.Text="Нажимая «Установить», вы принимаете "+linkText+".";
        rules.LinkArea=new LinkArea(rules.Text.IndexOf(linkText,StringComparison.Ordinal),linkText.Length);
        rules.TextAlign=ContentAlignment.MiddleCenter;
        rules.LinkColor=C("694315");rules.ActiveLinkColor=C("AC6100");
        rules.BackColor=Color.Transparent;
        rules.ForeColor=C("72655D");
        rules.Font=new Font("Segoe UI",13*scale,GraphicsUnit.Pixel);
        rules.Size=new Size((int)(500*scale),(int)(52*scale));
        rules.Location=new Point((int)(30*scale),(int)(309*scale));
        rules.LinkClicked+=delegate {
            try {Process.Start(new ProcessStartInfo(Terms){UseShellExecute=true});}
            catch(System.ComponentModel.Win32Exception) {MessageBox.Show("Откройте в браузере "+Terms);}
        };
        install.Text="Установить";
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
        Shown+=delegate {
            int round=2;
            DwmSetWindowAttribute(Handle,33,ref round,4);
            animation.Start();
            if (!preview && !launched && app==null) {
                if(!File.Exists(Path.Combine(R.Profile,"installer-of-record.properties"))) { DesktopLog.Event("setup shown"); ShowSetup(); }
                else Begin();
            }
        };
        FormClosing+=delegate(object sender,FormClosingEventArgs e) {
            if (busy) { e.Cancel=true; closing=true; stop.Cancel(); Stage("Завершаем запуск…","",-1); }
        };
    }
    protected override void Dispose(bool disposing) {
        if(disposing) { animation.Dispose(); logo.Dispose(); stop.Dispose(); }
        base.Dispose(disposing);
    }
    static Color C(string hex) { return ColorTranslator.FromHtml("#"+hex); }
    string drawnStatus,drawnHint;
    int drawnProgress=-1;
    void RefreshProgress() {
        if(setup) return;
        if(status!=drawnStatus || hint!=drawnHint) {
            drawnStatus=status; drawnHint=hint; drawnProgress=progress;
            Invalidate();
        } else if(progress<0 || progress!=drawnProgress) {
            drawnProgress=progress;
            Invalidate(Rectangle.Ceiling(new RectangleF(105*scale,266*scale,350*scale,18*scale)));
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
        g.DrawImage(logo,239,66,82,82);
        Caption(g,"SR Desktop",181,35,"25130E",true);
        if(setup) {
            Caption(g,"Скачаем актуальную версию из RuStore",301,15,"594B44",false);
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
    void DrawProgress(Graphics g) {
        using(var track=new Pen(C("EEE6DA"),6){StartCap=LineCap.Round,EndCap=LineCap.Round})
        using(var paint=new LinearGradientBrush(new Point(115,0),new Point(445,0),C("FFAB05"),C("FFDA54")))
        using(var bar=new Pen(paint,6){StartCap=LineCap.Round,EndCap=LineCap.Round}) {
            g.DrawLine(track,115,275,445,275);
            if(progress<0) {
                float offset=(float)(113*(1-Math.Cos(watch.Elapsed.TotalSeconds*3.1)));
                g.DrawLine(bar,115+offset,275,219+offset,275);
            } else if(progress>0) g.DrawLine(bar,115,275,115+3.3f*progress,275);
        }
    }
    protected override void OnMouseDown(MouseEventArgs e) {
        if(e.Button!=MouseButtons.Left) return;
        float x=e.X/scale,y=e.Y/scale;
        if(x>508 && y<52) Close();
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
    void Components() {
        var token=stop.Token;
        bool cold=!Directory.Exists(R.Root);
        var duration=Stopwatch.StartNew();
        long free=new DriveInfo(Path.GetPathRoot(R.Home)).AvailableFreeSpace;
        DesktopLog.Event("components cold="+cold+" disk_free="+(free>>20));
        Check(Environment.Is64BitProcess,IsProcessorFeaturePresent(38),free,cold);
        R.PrepareProfile();
        string dir=cold?Path.Combine(R.BaseHome,"stage-"+Guid.NewGuid().ToString("N")):R.Root;
        if(cold) Directory.CreateDirectory(dir);
        R.Safe(dir);
        try {
        LaunchStage(cold?"Загружаем компоненты…":"Проверяем компоненты…",cold?"Распаковываем файлы на этом компьютере":"Проверяем целостность файлов",0);
        using(var files=new StreamReader(Resource("files")))
        using(var archive=new ZipArchive(Resource("payload"),ZipArchiveMode.Read)) {
            long total=0,done=0;
            foreach(var item in archive.Entries) total+=item.Length;
            foreach(var item in archive.Entries) {
                token.ThrowIfCancellationRequested();
                string line=files.ReadLine();
                if(line==null || line.Substring(66)!=item.FullName) throw new InvalidDataException("Повреждён список компонентов.");
                var path=Path.GetFullPath(Path.Combine(dir,item.FullName));
                if(!path.StartsWith(dir+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Недопустимый путь компонента.");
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
                if(R.Hash(path)!=line.Substring(0,64)) throw new InvalidDataException("Компоненты повреждены. Обратитесь к менеджеру.");
                if(!cold) { done+=item.Length; progress=(int)(100*done/total); }
            }
            if(files.ReadLine()!=null) throw new InvalidDataException("Неполный комплект компонентов.");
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
                        if(File.Exists(path)) File.Delete(R.Safe(path));
                        for(string d=Path.GetDirectoryName(path);d.Length>=dir.Length;d=Path.GetDirectoryName(d)) dirs.Add(d);
                    }
                }
                foreach(var d in System.Linq.Enumerable.OrderByDescending(dirs,x=>x.Length))
                    if(Directory.Exists(d) && Directory.GetFileSystemEntries(R.Safe(d)).Length==0) Directory.Delete(d);
            }
            throw;
        }
    }
    static bool Owned(IntPtr h,Process p) {
        int id; return h!=IntPtr.Zero && GetWindowThreadProcessId(h,out id)!=0 && id==p.Id && !p.HasExited;
    }
    const string Welcome="2352E78DE9A18C5BF28CEC8DC7E793292C3F2D3C3612D5789AD090578205F97D";
    const string Approval="84CC34A6FD291B340491E7AD672B6DEA7698CE61F10E8078BC0F9AEC08A53E2D";
    static string Digest(Bitmap b,int x,int y,int w,int h) {
        var bytes=new byte[w*h*3]; int k=0;
        for(int j=y;j<y+h;j++) for(int i=x;i<x+w;i++) {
            Color c=b.GetPixel(i,j);bytes[k++]=c.R;bytes[k++]=c.G;bytes[k++]=c.B;
        }
        using(var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","");
    }
    static int ScreenKind(IntPtr h,bool helper) {
        Rectangle r;
        if(!GetClientRect(h,out r) || r.Width!=(helper?440:360) || r.Height!=(helper?221:800)) return 0;
        using(var b=new Bitmap(r.Width,r.Height)) {
            using(var g=Graphics.FromImage(b)) {
                var dc=g.GetHdc();
                try {if(!PrintWindow(h,dc,3)) return 0;}
                finally {g.ReleaseHdc(dc);}
            }
            if(helper) return Digest(b,12,10,416,201)==Approval?3:0;
            if(b.GetPixel(25,695).B>210 && b.GetPixel(25,695).R<60 && Digest(b,15,483,330,312)==Welcome) return 1;
            return b.GetPixel(110,193).B>200 && Digest(b,105,122,150,106)==Header?2:0;
        }
    }
    static bool SelectAction(IntPtr h,int kind,int x,int y) {
        int pos=(y<<16)+x;
        return ScreenKind(h,kind==3)==kind && PostMessage(h,513,1,pos) && PostMessage(h,514,0,pos);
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
    sealed class StoreHost : Form {
        protected override bool ShowWithoutActivation { get { return true; } }
        internal StoreHost() {
            FormBorderStyle=FormBorderStyle.FixedToolWindow;
            Text="RuStore";
            AutoScaleMode=AutoScaleMode.None;
            ClientSize=new Size(360,800);
            StartPosition=FormStartPosition.CenterScreen;
            ShowInTaskbar=false;
            Opacity=0;
        }
        internal void Present() { Opacity=1; Activate(); }
    }
    StoreHost host;
    IntPtr hostHandle;
    void PresentStore(IntPtr child) {
        if(GetWindow(hostHandle,5)==child) Invoke((Action)host.Present);
        else Reveal(child);
    }
    static void CloseOwn(Process p,IntPtr h,bool opened) {
        if(p.HasExited) return;
        if(Owned(h,p)) PostMessage(h,16,0,0);
        else p.CloseMainWindow();
        if(!p.WaitForExit(8000)) {
            if(!opened) throw new InvalidDataException("RuStore ещё запускается. Дождитесь его закрытия перед повторной попыткой.");
            throw new InvalidDataException("Закройте окно RuStore и повторите запуск.");
        }
    }
    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr process,int info,[Out] IntPtr[] data,int size,out int used);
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
    internal static bool StoreExpired(bool opened,TimeSpan elapsed) {
        return elapsed>=TimeSpan.FromMinutes(opened?8:25);
    }
    internal static ProcessStartInfo StoreStart() {
        var start=R.Launch(null);
        // The converter runs in its own JVM. Keep the process heap ceiling and trust store.
        start.EnvironmentVariables["JAVA_TOOL_OPTIONS"]+=" -XX:TieredStopAtLevel=1";
        return start;
    }
    void Install() {
        if(!approved) throw new InvalidDataException("Для установки подтвердите условия RuStore.");
        var token=stop.Token;
        Stage("Подготавливаем RuStore…","При первом запуске это может занять несколько минут",-1);
        var start=StoreStart();
        start.EnvironmentVariables["WINAPK_VIEW_URL"]=Card;
        Invoke((Action)delegate {
            host=new StoreHost();
            host.FormClosing+=delegate(object sender,FormClosingEventArgs e) {
                if(busy) { e.Cancel=true; Close(); }
            };
            host.Show();
            hostHandle=host.Handle;
        });
        start.EnvironmentVariables["WINAPK_EMBED_PARENT"]=hostHandle.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.EnvironmentVariables["WINAPK_PHONE_SIZE"]="360x800";
        start.EnvironmentVariables["SR_DESKTOP_INSTALL"]="1";
        var elapsed=Stopwatch.StartNew();
        using(var store=Process.Start(start)) {
            DesktopLog.Track(store,"store");
            IntPtr h=IntPtr.Zero, dialog=IntPtr.Zero;
            bool opened=false, slow=false, sent=false, welcome=false, fallback=false, confirmed=false;
            int last=0,unchanged=0;
            bool retried=false;
            long dialogTime=0;
            try {
                while(!store.HasExited && !StoreExpired(opened,elapsed.Elapsed)) {
                    if(token.WaitHandle.WaitOne(250)) token.ThrowIfCancellationRequested();
                    if(!opened && !slow && elapsed.Elapsed.TotalMinutes>=3) {
                        slow=true;
                        Stage("Подготавливаем RuStore…","На медленном компьютере подготовка может занять до 25 минут.",-1);
                    }
                    if(h==IntPtr.Zero) {
                        h=GetWindow(hostHandle,5);
                        if(h==IntPtr.Zero) {
                            store.Refresh(); h=store.MainWindowHandle;
                            if(h==IntPtr.Zero) continue;
                            request=true;
                        }
                    }
                    if(!Owned(h,store)) {h=IntPtr.Zero;continue;}
                    if(!opened) {
                        opened=true;
                        DesktopLog.Event("store window ms="+elapsed.ElapsedMilliseconds);
                        elapsed.Restart();
                        Stage("Подготавливаем приложение…","Открываем страницу СмартРезерва в RuStore",-1);
                    }
                    if(File.Exists(Path.Combine(R.Profile,"installer-of-record.properties"))) {
                        app=R.Installed(R.Profile);
                        if(app!=null) {
                            LaunchStage("Запускаем SmartReserve…","Установка через RuStore завершена",100);
                            DesktopLog.Event("store installed");
                            var done=Helper(store);
                            if(done!=IntPtr.Zero) PostMessage(done,16,0,0);
                            return;
                        }
                    }
                    var helper=Helper(store);
                    if(helper!=IntPtr.Zero) {
                        if(dialog!=helper) {
                            dialog=helper; dialogTime=elapsed.ElapsedMilliseconds;
                            if(fallback) Reveal(helper);
                        }
                        if(!confirmed && !fallback && sent && ScreenKind(helper,true)==3 &&
                           Helper(store)==helper && SelectAction(helper,3,263,190)) {
                            confirmed=true;
                            DesktopLog.Event("store confirm");
                            Stage("Устанавливаем SmartReserve…","Завершаем установку",-1);
                        } else if(!fallback && elapsed.ElapsedMilliseconds-dialogTime>3000) {
                            fallback=true;
                            Stage("Проверьте запрос установки","Подтвердите установку только для ru.yandex.smartreserve",-1);
                            Reveal(helper);
                        }
                        continue;
                    }
                    if(dialog!=IntPtr.Zero && !confirmed) request=true;
                    dialog=IntPtr.Zero;
                    if(request || (!fallback && elapsed.Elapsed.TotalSeconds>300)) {
                        request=false;fallback=true;PresentStore(h);
                        DesktopLog.Event("store manual");
                        Stage("Продолжите в RuStore","Выберите СмартРезерв от Яндекса и нажмите «Скачать»",-1);
                    }
                    if(fallback) continue;
                    if(sent) {
                        // The store sometimes renders the exact card before it accepts
                        // input. Retry once only if the verified Download button remains.
                        unchanged=ScreenKind(h,false)==2?unchanged+1:0;
                        if(unchanged>=12) {
                            if(retried) request=true;
                            else if(Owned(h,store) && SelectAction(h,2,180,205)) retried=true;
                            unchanged=0;
                        }
                        continue;
                    }
                    int kind=ScreenKind(h,false);
                    if(kind!=last) { last=kind;continue; }
                    if(kind==1 && !welcome && Owned(h,store) && SelectAction(h,1,180,724)) {
                        welcome=true;
                        Stage("Подготавливаем приложение…","Проверяем название и издателя",-1);
                    } else if(kind==2 && Owned(h,store) && SelectAction(h,2,180,205)) {
                        sent=true; elapsed.Restart();
                        DesktopLog.Event("store download");
                        Stage("Устанавливаем SmartReserve…","Скачиваем приложение из RuStore",-1);
                    }
                }
                DesktopLog.Event(store.HasExited?"store early exit":"store timeout opened="+opened);
                if(!opened) throw new InvalidDataException(store.HasExited?
                    "RuStore завершился до открытия окна. Повторите запуск.":
                    "Окно RuStore не открылось за 25 минут. Повторите запуск.");
                throw new InvalidDataException("Установка не завершена. Проверьте интернет и повторите.");
            } finally {
                if(dialog!=IntPtr.Zero && Helper(store)==dialog && !confirmed) Reveal(dialog);
                try { if(!store.HasExited) CloseOwn(store,h,opened); }
                catch { if(Owned(h,store)) PresentStore(h); throw; }
                finally { DesktopLog.End(store,false); }
            }
        }
    }
    async void Begin() {
        busy=true;failed=false;request=false;
        try {
            await Task.Run(delegate {
                Components();
                app=R.Installed(R.Profile);
                DesktopLog.Event("installed="+(app!=null));
                if(app==null) Install();
                stop.Token.ThrowIfCancellationRequested();
                if(app==null) throw new InvalidDataException("Повторите установку через RuStore.");
            });
            LaunchStage("Запускаем SmartReserve…","Готовим рабочее окно",-1);
            busy=false;
            if(!closing) {
                Hide();
                splash=this;
                DialogResult=DialogResult.OK;
            }
        } catch(Exception ex) {
            if(ex is OperationCanceledException) DesktopLog.Event("cancelled");
            else DesktopLog.Fault("prepare",ex);
            failed=true;
            Stage("Не удалось запустить SmartReserve",ex is InvalidDataException ? ex.Message : "Проверьте доступ к папке и свободное место. Код "+ex.HResult,0);
        } finally {
            busy=false;
            if(host!=null) { host.Dispose(); host=null; hostHandle=IntPtr.Zero; }
            if(closing) Close();
        }
    }
    internal static void AppStarted(Process p) {
        if(launched || p.HasExited) return;
        p.Refresh();
        if(p.MainWindowHandle!=IntPtr.Zero) {
            launched=true;
            DesktopLog.Event("main window visible");
            splash.animation.Stop(); splash.Hide();
        }
    }
#if SR_PROFILES
    internal static Desktop Prepare(string id,string profileName,bool returning) {
        R.Selected=id;
        launched=false;
        runtimeId=0;
        var f=new Desktop(false,profileName,returning);
        if(f.ShowDialog()!=DialogResult.OK || f.app==null) { f.Dispose(); return null; }
        f.Show();
        return f;
    }
    internal ProcessStartInfo AppLaunch() {
        var start=R.Launch(app);
        if(approved) start.EnvironmentVariables["SR_DESKTOP_WINDOW"]=Handle.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture);
        return start;
    }
#endif
    [STAThread] static int Main(string[] args) {
#if SR_PROFILES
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
        using(var mutex=new Mutex(true,@"Local\SmartReserveDesktop110",out first)) {
            if(!first) {MessageBox.Show("SR Desktop уже запущен. Проверьте окно и значок в трее.","SR Desktop");return 1;}
            if(new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) {
                MessageBox.Show("Запустите SR Desktop без прав администратора.");return 3;
            }
            int result=4;
            try {
                DesktopLog.Start(R.BaseHome);
#if SR_PROFILES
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
            } catch(Exception e) {DesktopLog.Fault("startup",e); MessageBox.Show("Ошибка запуска. Код "+e.HResult,"SR Desktop");return 4;}
            finally {
#if SR_PROFILES
                DesktopUpdate.Finish(result==0);
#endif
                DesktopLog.Stop(result);
            }
        }
    }
}
