using System;
using System.IO;
using System.IO.Compression;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.Runtime.InteropServices;

internal sealed partial class ProfilePanel : UserControl {
    readonly ProfileBook book;
    readonly Func<Restaurant,string> status;
    readonly ProfileList list;
    readonly Button add;
    readonly IconButton fold,settings,updateButton,feedback;
    readonly Label header,cpu,ram;
    readonly PcLoad load=new PcLoad();
    readonly System.Diagnostics.Stopwatch sampleAge=new System.Diagnostics.Stopwatch();
    readonly Font small;
    readonly float scale;
    readonly ToolTip tips=new ToolTip();
    internal Action<string,Restaurant> Command;
    static readonly Color Ink=Color.FromArgb(39,38,36), Gold=Color.FromArgb(255,218,48),
        Light=Color.FromArgb(248,246,241), Muted=Color.FromArgb(195,190,181);
    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);
        var g=e.Graphics;
        using(var pen=new Pen(Color.FromArgb(62,60,56))) {
            g.DrawLine(pen,0,0,0,Height);
            if(book.Folded) return;
            g.DrawLine(pen,D(20),D(65),Width-D(20),D(65));
        }
        g.SmoothingMode=SmoothingMode.AntiAlias;
        var circle=new Rectangle(header.Right+D(6),D(21),D(26),D(26));
        using(var brush=new SolidBrush(Color.FromArgb(62,60,55))) g.FillEllipse(brush,circle);
        TextRenderer.DrawText(g,book.Items.Count.ToString(),small,circle,Gold,
            TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
    }
    int D(int x) {return (int)Math.Round(x*scale);}
    void Round(Control c,int radius) { RoundPixels(c,D(2*radius)); }
    static void RoundPixels(Control c,int diameter) {
        int d=Math.Min(diameter,Math.Min(c.Width,c.Height));
        if(d<=0) return;
        using(var path=new GraphicsPath()) {
            path.AddArc(0,0,d,d,180,90); path.AddArc(c.Width-d,0,d,d,270,90);
            path.AddArc(c.Width-d,c.Height-d,d,d,0,90); path.AddArc(0,c.Height-d,d,d,90,90);
            path.CloseFigure();
            var old=c.Region; c.Region=new Region(path); if(old!=null) old.Dispose();
        }
    }
    Font Face(int px,bool strong=false) {
        return new Font(strong?"Segoe UI Semibold":"Segoe UI",px*scale,GraphicsUnit.Pixel);
    }
    internal sealed class PcLoad {
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle,out long kernel,out long user);
        long lastIdle,lastKernel,lastUser;
        bool ready;
        internal int? Cpu(bool valid,long idle,long kernel,long user) {
            // Windows includes idle time in the kernel counter.
            long rest=idle-lastIdle,system=kernel-lastKernel,apps=user-lastUser;
            bool compare=ready && valid;
            ready=valid;
            lastIdle=idle; lastKernel=kernel; lastUser=user;
            double total=(double)system+apps;
            if(!compare || system<0 || apps<0 || rest<0 || rest>system || total<=0) return null;
            return (int)Math.Round(100*(total-rest)/total);
        }
        internal int? ReadCpu() {
            long idle,kernel,user;
            bool valid=GetSystemTimes(out idle,out kernel,out user);
            return Cpu(valid,idle,kernel,user);
        }
        internal static string Memory(ulong used,ulong total) {
            if(total==0 || used>total) return "ОЗУ —";
            const double gb=1073741824.0;
            return String.Format(System.Globalization.CultureInfo.GetCultureInfo("ru-RU"),
                "ОЗУ {0:0.#} из {1:0.#} ГБ",used/gb,total/gb);
        }
    }
    void RefreshLoad() {
        if(book.Folded || (sampleAge.IsRunning && sampleAge.ElapsedMilliseconds<1000)) return;
        sampleAge.Restart();
        int? value=load.ReadCpu();
        cpu.Text=value.HasValue?"ЦП "+value.Value+" %":"ЦП —";
        ulong total,used;
        ram.Text=DesktopLog.PhysicalMemory(out total,out used)?PcLoad.Memory(used,total):"ОЗУ —";
    }
    sealed class PanelButton : Button {
        protected override bool ShowFocusCues { get { return false; } }
        public override void NotifyDefault(bool value) { base.NotifyDefault(false); }
        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);
            if(Focused && base.ShowFocusCues) {
                using(var brush=new SolidBrush(BackColor==Gold?Ink:Gold))
                    e.Graphics.FillRectangle(brush,Width/4,Height-4,Width/2,2);
            }
        }
    }
    Button Make(string text, Color bg, Color fg,int size) {
        var b=new PanelButton {Text=text,UseMnemonic=false,FlatStyle=FlatStyle.Flat,Cursor=Cursors.Hand,
            BackColor=bg,ForeColor=fg,Font=Face(size,true),TabStop=true};
        b.FlatAppearance.BorderSize=0;
        return b;
    }
    static void DrawBug(Graphics g,Pen pen) {
        g.DrawArc(pen,-4,-7,8,8,180,180);
        g.DrawRectangle(pen,-5,-3,10,3);
        g.DrawArc(pen,-5,-4,10,12,0,180);
        g.DrawLine(pen,0,0,0,7);
        foreach(int side in new[]{-1,1}) {
            g.DrawLine(pen,side*2,-6,side*4,-9);
            g.DrawLine(pen,side*5,-2,side*8,-5);
            g.DrawLine(pen,side*5,1,side*9,1);
            g.DrawLine(pen,side*5,4,side*8,7);
        }
    }
    enum Symbol { Fold, Settings, Update, Feedback }
    sealed class IconButton : Button {
        readonly float zoom;
        readonly Symbol symbol;
        internal bool Folded;
        internal IconButton(float scale,Symbol icon) {
            zoom=scale; symbol=icon; FlatStyle=FlatStyle.Flat; Cursor=Cursors.Hand;
            DoubleBuffered=true; BackColor=icon==Symbol.Feedback?Ink:Color.FromArgb(55,53,49);
        }
        protected override void OnPaint(PaintEventArgs e) {
            var g=e.Graphics;
            bool hot=ClientRectangle.Contains(PointToClient(Cursor.Position)) || (Focused && ShowFocusCues);
            g.Clear(hot?Color.FromArgb(82,76,60):BackColor);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.TranslateTransform(Width/2f,Height/2f);
            g.ScaleTransform(zoom,zoom);
            Color color=hot || symbol==Symbol.Fold || symbol==Symbol.Update?Gold:symbol==Symbol.Feedback?Color.FromArgb(128,Light):Light;
            using(var pen=new Pen(color,symbol==Symbol.Fold?2f:1.65f) {
                LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round}) {
                if(symbol==Symbol.Feedback) {
                    g.ScaleTransform(.88f,.88f);
                    DrawBug(g,pen);
                } else if(symbol==Symbol.Update) {
                    for(int i=0;i<2;i++) {
                        g.DrawArc(pen,-8,-8,16,16,200,135);
                        g.DrawLines(pen,new[]{new PointF(7.3f,-8),new PointF(7.3f,-3.4f),new PointF(2.7f,-3.4f)});
                        g.RotateTransform(180);
                    }
                } else if(symbol==Symbol.Settings) {
                    var points=new PointF[32];
                    for(int i=0;i<points.Length;i++) {
                        double a=(i-1.5)*Math.PI/16;
                        float r=i%4==1 || i%4==2?9.2f:7f;
                        points[i]=new PointF((float)Math.Cos(a)*r,(float)Math.Sin(a)*r);
                    }
                    g.DrawPolygon(pen,points);
                    g.DrawEllipse(pen,-3,-3,6,6);
                } else {
                    int dx=Folded?-3:3;
                    g.DrawLines(pen,new[]{new Point(-dx,-6),new Point(dx,0),new Point(-dx,6)});
                }
            }
        }
    }
    internal ProfilePanel(ProfileBook data,Func<Restaurant,string> state,float zoom=0) {
        book=data; status=state;
        using(var g=CreateGraphics()) scale=zoom>0?zoom:g.DpiX/96f;
        list=new ProfileList(this);
        DoubleBuffered=true; AutoScaleMode=AutoScaleMode.None;
        BackColor=Ink; ForeColor=Light;
        header=new Label {Text="Профили",Font=Face(21,true),TextAlign=ContentAlignment.MiddleLeft};
        small=Face(13);
        var quiet=Color.FromArgb(144,142,139);
        cpu=new Label {Font=small,ForeColor=quiet,TextAlign=ContentAlignment.MiddleLeft,AccessibleName="Загрузка процессора ПК"};
        ram=new Label {Font=small,ForeColor=quiet,TextAlign=ContentAlignment.MiddleLeft,AccessibleName="Занято оперативной памяти на ПК"};
        updateButton=new IconButton(scale,Symbol.Update);
        updateButton.AccessibleName="Обновить СмартРезерв";
#if SR_PILOT && !SR_API
        updateButton.AccessibleName="Проверить обновления СмартРезерва";
#endif
        updateButton.Click+=delegate { Command("update",null); };
        feedback=new IconButton(scale,Symbol.Feedback);
        feedback.AccessibleName="Обратная связь";
        feedback.Click+=delegate { Command("feedback",null); };
        settings=new IconButton(scale,Symbol.Settings);
        settings.AccessibleName="Настройки";
        settings.Click+=delegate { Command("settings",null); };
        add=Make("Добавить профиль",Gold,Ink,15);
        add.Padding=new Padding(D(22),0,0,0);
        add.FlatAppearance.MouseOverBackColor=Color.FromArgb(255,229,99);
        add.Paint+=delegate(object s,PaintEventArgs e) {
            int x=(add.Width-TextRenderer.MeasureText(add.Text,add.Font).Width)/2-D(6), y=add.Height/2;
            using(var pen=new Pen(Ink,Math.Max(1.6f,scale*1.6f)){StartCap=LineCap.Round,EndCap=LineCap.Round}) {
                e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
                e.Graphics.DrawLine(pen,x-D(5),y,x+D(5),y);
                e.Graphics.DrawLine(pen,x,y-D(5),x,y+D(5));
            }
        };
        fold=new IconButton(scale,Symbol.Fold);
        add.Click+=delegate { Command("add",null); };
        fold.Click+=delegate { Command("fold",null); };
        Controls.AddRange(new Control[]{header,list,add,updateButton,settings,fold,feedback,cpu,ram});
        SizeChanged+=delegate { Arrange(); };
        Rebuild();
    }
    protected override bool ProcessCmdKey(ref Message msg,Keys keyData) {
        if(keyData==Keys.Escape && !book.Folded) { Command("fold",null); return true; }
        return base.ProcessCmdKey(ref msg,keyData);
    }
    bool available;
    internal void SetUpdateAvailable(bool value) {
        available=value;
#if SR_PILOT && !SR_API
        available=true;
#endif
        updateButton.Visible=available && !book.Folded;
    }
    internal void Rebuild() {
        tips.RemoveAll();
        tips.SetToolTip(updateButton,updateButton.AccessibleName);
        tips.SetToolTip(feedback,feedback.AccessibleName);
        tips.SetToolTip(settings,settings.AccessibleName);
        tips.SetToolTip(cpu,cpu.AccessibleName);
        tips.SetToolTip(ram,"Занятая и общая оперативная память ПК");
        while(list.Controls.Count>0) list.Controls[0].Dispose();
        foreach(var item in book.Items) {
            var row=new Entry(this,item);
            list.Controls.Add(row);
        }
        fold.Folded=book.Folded; fold.Invalidate(); Invalidate();
        fold.AccessibleName=book.Folded?"Показать профили":"Скрыть профили";
        tips.SetToolTip(fold,fold.AccessibleName);
        Width=D(book.Folded?40:312);
        Arrange();
        RefreshLoad();
    }
    void Arrange() {
        header.Visible=list.Visible=add.Visible=feedback.Visible=settings.Visible=cpu.Visible=ram.Visible=!book.Folded;
        updateButton.Visible=available && !book.Folded;
        int rowsHeight=D(78*(list.Controls.Count-1))+D(70);
        bool compact=Height<D(272) || (Height>=rowsHeight+D(163) && Height<rowsHeight+D(201));
        if(book.Folded) {
            fold.SetBounds(D(4),D(15),D(32),D(36)); Round(fold,10);
        } else {
            fold.SetBounds(Width-D(54),D(15),D(36),D(36));
            Round(fold,11);
            settings.SetBounds(Width-D(98),D(15),D(36),D(36)); Round(settings,11);
            updateButton.SetBounds(Width-D(142),D(15),D(36),D(36)); Round(updateButton,11);
            feedback.SetBounds(Width-D(54),Height-D(compact?38:52),D(36),D(36)); Round(feedback,11);
        }
        if(book.Folded || Width<=D(60)) return;
        int x=D(18), w=Width-x-D(18);
        header.SetBounds(x,D(15),TextRenderer.MeasureText(header.Text,header.Font).Width,D(36));
        cpu.SetBounds(x,feedback.Top,D(74),feedback.Height);
        ram.SetBounds(x+D(76),feedback.Top,feedback.Left-x-D(80),feedback.Height);
        int top=D(compact?69:82), gap=D(compact?5:11);
        int bottom=Math.Min(feedback.Top-D(compact?51:56),top+gap+D(list.Controls.Count*78));
        list.SetBounds(x,top,w,Math.Max(0,bottom-gap-top));
        list.ArrangeRows();
        // Scroll only the rows. The action and the two counters have separate space.
        add.SetBounds(x,bottom,w,D(46));
        Round(add,13);
        Invalidate();
    }
    internal void RefreshRows() {
        RefreshLoad();
        foreach(Entry row in list.Controls) row.UpdateState();
    }
    sealed class VolumeBar : TrackBar {
        public VolumeBar() {
            SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint,true);
        }
        protected override void OnValueChanged(EventArgs e) { base.OnValueChanged(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e) {
            var g=e.Graphics;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            int r=Height/4,mid=Height/2;
            int pos=r+(Width-2*r)*Value/100;
            using(var track=new Pen(Color.FromArgb(100,96,87),Math.Max(3,r/2)))
            using(var accent=new SolidBrush(Gold)) {
                track.StartCap=track.EndCap=LineCap.Round;
                g.DrawLine(track,r,mid,Width-r,mid);
                track.Color=Gold;
                g.DrawLine(track,r,mid,pos,mid);
                g.FillEllipse(accent,pos-r,mid-r,2*r,2*r);
            }
            if(Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g,ClientRectangle,Light,BackColor);
        }
        protected override void WndProc(ref Message m) {
            // Native trackbars page on click. Use the painted rail's exact endpoints.
            if(m.Msg==0x201 || m.Msg==0x203) {
                Focus(); Capture=true; Seek((short)m.LParam.ToInt64()); return;
            }
            if(m.Msg==0x200 && Capture) {Seek((short)m.LParam.ToInt64()); return;}
            if(m.Msg==0x202 && Capture) {Capture=false; return;}
            base.WndProc(ref m);
        }
        void Seek(int x) {
            Value=Math.Max(0,Math.Min(100,(int)Math.Round((x-Height/4)*100.0/Math.Max(1,Width-Height/2))));
        }
    }
    sealed class SettingSwitch : CheckBox {
        protected override void OnPaint(PaintEventArgs e) {
            var g=e.Graphics;
            // The owner-drawn checkbox may reuse a buffer painted by another control.
            g.Clear(BackColor);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            int h=Height*2/3, r=h/2, x=Width-h*2-2, y=(Height-h)/2;
            using(var rail=new Pen(Checked?Gold:Color.FromArgb(105,101,92),h))
            using(var knob=new SolidBrush(Checked?Ink:Light)) {
                rail.StartCap=rail.EndCap=LineCap.Round;
                g.DrawLine(rail,x+r,y+r,x+r+h,y+r);
                int pad=Math.Max(2,h/7);
                g.FillEllipse(knob,x+pad+(Checked?h:0),y+pad,h-2*pad,h-2*pad);
            }
            TextRenderer.DrawText(g,Text,Font,new Rectangle(0,0,x,Height),Light,
                TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding);
            if(Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g,ClientRectangle,Light,BackColor);
        }
    }
    CheckBox monitorSwitch;
    internal void MonitorDisabled() {
        if(monitorSwitch!=null) {
            monitorSwitch.Checked=false;
            monitorSwitch.Enabled=false;
        }
        RefreshRows();
    }
    internal void MemoryNotice(bool saved,bool stopped) {
        using(var dlg=new Form {Text="SR Desktop",Icon=Desktop.Branding.App,
            FormBorderStyle=FormBorderStyle.FixedDialog,StartPosition=FormStartPosition.CenterParent,
            MaximizeBox=false,MinimizeBox=false,ShowInTaskbar=false,BackColor=Ink,ForeColor=Light,
            AutoScaleMode=AutoScaleMode.None,AutoScroll=true}) {
            var title=new Label {Text="Мало оперативной памяти",Font=Face(22,true)};
            title.SetBounds(D(24),D(20),D(416),D(34));
            var message=new Label {Font=Face(16),Text="Чтобы снизить нагрузку на компьютер, SR Desktop автоматически отключил отслеживание неактивных профилей."};
            message.SetBounds(D(24),D(66),D(416),D(72));
            var hint=new Label {Font=Face(15),ForeColor=Muted,
                Text="Открытый профиль продолжает работать. Уведомления из других профилей не поступают."};
            hint.SetBounds(D(24),D(142),D(416),D(48));
            string next=saved?"Когда память освободится, предложим вернуть отслеживание. Его можно включить и в настройках.":"Не удалось сохранить настройку. После перезапуска проверьте отслеживание.";
            if(!stopped) next="Не все фоновые процессы завершились. Перезапустите SR Desktop.\n"+next;
            var action=new Label {Font=Face(15),ForeColor=Muted,Text=next};
            int height=stopped?56:112;
            action.SetBounds(D(24),D(196),D(416),D(height));
            var ok=Make("Понятно",Gold,Ink,15);
            ok.SetBounds(D(304),D(204+height),D(136),D(44));
            Round(ok,11);
            ok.DialogResult=DialogResult.OK;
            dlg.ClientSize=new Size(D(464),D(270+height));
            dlg.Controls.AddRange(new Control[]{title,message,hint,action,ok});
            dlg.AcceptButton=ok; dlg.CancelButton=ok;
            dlg.ShowDialog(FindForm());
        }
    }
    static string ShellVersion {
        get {
            var version=typeof(ProfilePanel).Assembly.GetName().Version;
            return version.ToString(version.Revision==0?3:4);
        }
    }
    Form InfoWindow(string title,int width,int height) {
        var area=Screen.FromControl(this).WorkingArea;
        var dialog=new Form {Text=title,Icon=Desktop.Branding.App,BackColor=Ink,ForeColor=Light,
            StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,
            ShowInTaskbar=false,MaximizeBox=false,MinimizeBox=false,AutoScaleMode=AutoScaleMode.None,
            AutoScroll=true,ClientSize=new Size(D(width),D(height))};
        dialog.MaximumSize=area.Size;
        return dialog;
    }
    void About(Form owner,string appVersion) {
        using(var dialog=InfoWindow("О программе",490,452))
        using(var stream=typeof(ProfilePanel).Assembly.GetManifestResourceStream("logo"))
        using(var logo=new Bitmap(stream)) {
            Action<Control,int,int,int,int> place=(control,x,y,w,h)=>{
                control.SetBounds(D(x),D(y),D(w),D(h));
                dialog.Controls.Add(control);
            };
            place(new PictureBox {Image=logo,SizeMode=PictureBoxSizeMode.Zoom},24,23,56,56);
            place(new Label {Text="SR Desktop",Font=Face(24,true)},94,18,350,34);
            place(new Label {Text="СмартРезерв для Windows",Font=Face(15),ForeColor=Muted},95,54,350,26);
            var card=new Panel {BackColor=Color.FromArgb(53,51,48)};
            place(card,20,98,450,90);
            Round(card,14);
            Action<int,string,string> row=(y,title,value)=>{
                card.Controls.Add(new Label {Text=title,Font=Face(15),TextAlign=ContentAlignment.MiddleLeft,
                    Bounds=new Rectangle(D(15),D(y),D(210),D(34))});
                card.Controls.Add(new Label {Text=value,Font=Face(15,true),ForeColor=Gold,
                    TextAlign=ContentAlignment.MiddleRight,Bounds=new Rectangle(D(225),D(y),D(210),D(34))});
            };
            row(8,"Оболочка SR Desktop",ShellVersion);
            row(48,"СмартРезерв",String.IsNullOrEmpty(appVersion)?"Версия неизвестна":appVersion);
            place(new Label {Text="Win.apk 1.1.0 — israel2176\nMac.apk — Kaleb Simpson и участники проекта",
                Font=Face(14),ForeColor=Muted},22,202,446,46);
            place(new Label {Text="Изменённый движок распространяется по GNU AGPLv3 без гарантий. Вы можете изучать, изменять и передавать его на условиях лицензии.",
                Font=Face(14),ForeColor=Muted},22,249,446,65);
            var licenses=Make("Лицензии и авторы",Gold,Ink,15);
            var sources=Make("Релизы на GitHub",Color.FromArgb(65,63,59),Light,15);
            place(licenses,20,325,218,44); place(sources,250,325,220,44);
            Round(licenses,11); Round(sources,11);
            licenses.Click+=delegate { ShowLicenses(dialog); };
            sources.Click+=delegate {
                try {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                        "https://github.com/nyumaluxin/SR-Desktop/releases") {UseShellExecute=true});
                } catch(System.ComponentModel.Win32Exception) {
                    MessageBox.Show(dialog,"Не удалось открыть браузер. Адрес страницы сборок\nhttps://github.com/nyumaluxin/SR-Desktop/releases","Исходники");
                }
            };
            place(new Label {Text="Исходники опубликованных версий — в ZIP-файлах релизов.",
                Font=Face(13),ForeColor=Muted,TextAlign=ContentAlignment.MiddleCenter},16,374,458,24);
            var close=Make("Закрыть",Ink,Light,15);
            close.DialogResult=DialogResult.Cancel;
            place(close,175,402,140,40);
            dialog.CancelButton=close;
            dialog.ShowDialog(owner);
        }
    }
    void ShowLicenses(Form owner) {
        try {
            using(var stream=new Desktop.PayloadStream())
            using(var zip=new ZipArchive(stream,ZipArchiveMode.Read))
            using(var dialog=InfoWindow("Лицензии и авторы",660,526)) {
                var list=new ComboBox {DropDownStyle=ComboBoxStyle.DropDownList,FlatStyle=FlatStyle.Flat,
                    Font=Face(15),AccessibleName="Документ",ForeColor=Gold,BackColor=Color.FromArgb(53,51,48),
                    MaxDropDownItems=12,IntegralHeight=true,DrawMode=DrawMode.OwnerDrawFixed,ItemHeight=D(26)};
                list.DrawItem+=(sender,e)=>{
                    if(e.Index<0) return;
                    bool selected=(e.State&DrawItemState.Selected)!=0;
                    using(var brush=new SolidBrush(selected?Color.FromArgb(75,65,38):list.BackColor))
                        e.Graphics.FillRectangle(brush,e.Bounds);
                    TextRenderer.DrawText(e.Graphics,list.Items[e.Index].ToString(),list.Font,
                        Rectangle.Inflate(e.Bounds,-D(4),0),selected?Gold:Light,
                        TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
                };
                list.SetBounds(D(20),D(20),D(620),D(32));
                var documents=new System.Collections.Generic.List<ZipArchiveEntry>();
                Action<string,ZipArchiveEntry> add=(title,entry)=>{
                    if(entry==null) throw new InvalidDataException();
                    documents.Add(entry);
                    list.Items.Add(title);
                };
                add("Win.apk и Mac.apk · GNU AGPLv3",zip.GetEntry("Win.apk/LICENSE.txt"));
                add("Сторонние компоненты · авторы и лицензии",zip.GetEntry("Win.apk/THIRD_PARTY_NOTICES.txt"));
                add("Java · Eclipse Temurin",zip.GetEntry("Win.apk/jre/NOTICE"));
                foreach(var entry in zip.Entries) {
                    string path=entry.FullName;
                    if(path.StartsWith("Win.apk/bin/licenses/",StringComparison.Ordinal) ||
                       path.StartsWith("Win.apk/clang/licenses/",StringComparison.Ordinal) ||
                       path.StartsWith("Win.apk/jre/legal/",StringComparison.Ordinal))
                        add(path.Substring(8).Replace("bin/licenses/","").Replace("clang/licenses/","LLVM · ")
                            .Replace("jre/legal/","Java · "),entry);
                }
                var body=new RichTextBox {ReadOnly=true,DetectUrls=false,Font=Face(15),BackColor=Ink,
                    ForeColor=Light,BorderStyle=BorderStyle.None,AccessibleName="Текст документа"};
                body.SetBounds(D(20),D(64),D(620),D(384));
                var close=Make("Закрыть",Gold,Ink,15);
                close.SetBounds(D(504),D(465),D(136),D(42)); Round(close,11);
                close.DialogResult=DialogResult.Cancel;
                dialog.CancelButton=close;
                dialog.Controls.AddRange(new Control[]{list,body,close});
                var folder=Make("Открыть папку Chromium",Ink,Gold,15);
                folder.SetBounds(D(20),D(465),D(250),D(42));
                var search=new TextBox {Font=Face(15),ForeColor=Light,BackColor=list.BackColor,
                    AccessibleName="Поиск по тексту",MaxLength=128,BorderStyle=BorderStyle.FixedSingle};
                search.SetBounds(D(20),D(474),D(280),D(28));
                var find=Make("Найти далее",Ink,Gold,15);
                find.SetBounds(D(310),D(465),D(144),D(42));
                find.Click+=delegate {
                    if(search.Text.Length==0) {search.Focus();return;}
                    int start=body.SelectionStart+body.SelectionLength;
                    if(body.Find(search.Text,start,RichTextBoxFinds.None)<0 &&
                       body.Find(search.Text,0,RichTextBoxFinds.None)<0) {
                        MessageBox.Show(dialog,"Совпадений нет.","Поиск");
                        search.Focus();
                    } else {body.Focus();body.ScrollToCaret();}
                };
                search.KeyDown+=(sender,e)=>{
                    if(e.KeyCode==Keys.Enter) { e.SuppressKeyPress=true; find.PerformClick(); }
                };
                dialog.Controls.AddRange(new Control[]{folder,search,find});
                list.SelectedIndexChanged+=delegate {
                    var entry=documents[list.SelectedIndex];
                    bool chromium=entry.Name=="LICENSES.chromium.html";
                    folder.Visible=chromium;
                    search.Visible=find.Visible=!chromium;
                    try {
                        if(chromium) {
                            body.Text="Лицензии Chromium, ANGLE и SwiftShader\n\nНажмите «Открыть папку Chromium» и откройте файл LICENSES.chromium.html в браузере. Интернет не нужен.";
                            return;
                        }
                        if(entry.Length>1024*1024) throw new InvalidDataException();
                        using(var reader=new StreamReader(entry.Open())) body.Text=reader.ReadToEnd();
                        body.Select(0,0);
                        body.ScrollToCaret();
                    } catch(IOException) { body.Text="Не удалось прочитать документ. Проверьте файл SR Desktop."; }
                      catch(InvalidDataException) { body.Text="Документ повреждён. Проверьте файл SR Desktop."; }
                };
                folder.Click+=delegate {
                    try {
                        string path=Trial110.Safe(Path.Combine(Trial110.Root,@"Win.apk\bin\licenses"));
                        System.Diagnostics.Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                            "explorer.exe"),"/select,\""+Trial110.Safe(Path.Combine(path,"LICENSES.chromium.html"))+"\"");
                    } catch(Exception ex) {
                        if(!(ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException ||
                             ex is System.ComponentModel.Win32Exception)) throw;
                        MessageBox.Show(dialog,"Не удалось открыть папку лицензий.","Лицензии и авторы");
                    }
                };
                list.SelectedIndex=0;
                dialog.ShowDialog(owner);
            }
        } catch(Exception ex) {
            if(!(ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)) throw;
            MessageBox.Show(owner,"Не удалось открыть лицензии. Проверьте файл SR Desktop.","О программе");
        }
    }
    internal bool AskSettings(out bool alerts,out bool monitor,out int limit,out int volume,Action<int> preview,string appVersion=null) {
        using(var dlg=new Form {Text="Настройки",BackColor=Ink,ForeColor=Light,
            FormBorderStyle=FormBorderStyle.FixedDialog,StartPosition=FormStartPosition.CenterParent,
            MaximizeBox=false,MinimizeBox=false,ShowInTaskbar=false,AutoScaleMode=AutoScaleMode.None,
            AutoScroll=true,ClientSize=new Size(D(490),D(564))}) {
            var card=Color.FromArgb(53,51,48);
            Action<int,int> surface=(top,height)=>{
                dlg.Paint+=(sender,e)=>{
                    int x=D(18)+dlg.AutoScrollPosition.X,y=D(top)+dlg.AutoScrollPosition.Y;
                    int w=D(454),h=D(height),d=D(28);
                    using(var path=new GraphicsPath()) using(var brush=new SolidBrush(card)) {
                        path.AddArc(x,y,d,d,180,90); path.AddArc(x+w-d,y,d,d,270,90);
                        path.AddArc(x+w-d,y+h-d,d,d,0,90); path.AddArc(x,y+h-d,d,d,90,90);
                        path.CloseFigure();
                        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
                        e.Graphics.FillPath(brush,path);
                    }
                };
            };
            Func<int,int,int,int,string,Label> label=(left,top,width,height,text)=>{
                var line=new Label {Text=text,Font=Face(14),ForeColor=Muted,BackColor=card};
                line.SetBounds(D(left),D(top),D(width),D(height));
                dlg.Controls.Add(line);
                return line;
            };
            Func<int,string,bool,CheckBox> option=(y,title,enabled)=>{
                var toggle=new SettingSwitch {Text=title,Checked=enabled,Font=Face(16,true),Cursor=Cursors.Hand,
                    BackColor=card,FlatStyle=FlatStyle.Flat,AccessibleName=title};
                toggle.FlatAppearance.CheckedBackColor=card;
                toggle.FlatAppearance.MouseOverBackColor=Color.FromArgb(65,62,57);
                toggle.SetBounds(D(36),D(y),D(416),D(30));
                dlg.Controls.Add(toggle);
                return toggle;
            };
            var header=label(22,15,440,32,"Настройки приложения");
            header.BackColor=Ink; header.ForeColor=Light; header.Font=Face(22,true);
            var windows=option(68,"Уведомления Windows",book.WindowsAlerts);
            label(36,99,416,25,"Баннеры о новых онлайн-бронях и отменах.");
            var background=option(141,"Отслеживание неактивных профилей",book.Monitor);
            label(36,173,416,45,"Получайте брони и отмены из других профилей. Каждый фоновый профиль занимает память.");
            surface(56,169);
            var sound=label(36,244,265,26,"Громкость приложения");
            sound.Font=Face(16,true); sound.ForeColor=Light;
            var value=label(310,244,142,26,"");
            value.TextAlign=ContentAlignment.TopRight; value.ForeColor=Gold;
            var slider=new VolumeBar {Minimum=0,Maximum=100,Value=book.Volume,TickStyle=TickStyle.None,
                BackColor=card,AutoSize=false,LargeChange=10,AccessibleName=sound.Text};
            slider.SetBounds(D(30),D(272),D(428),D(32));
            slider.ValueChanged+=delegate {
                value.Text=slider.Value==0?"Без звука":slider.Value+" %";
                preview(slider.Value);
            };
            value.Text=slider.Value==0?"Без звука":slider.Value+" %";
            dlg.Controls.Add(slider);
            surface(233,76);
            var heading=label(36,345,236,26,"Лимит ОЗУ для профилей");
            heading.Font=Face(16,true); heading.ForeColor=Light;
            var memory=new ComboBox {DropDownStyle=ComboBoxStyle.DropDownList,Font=Face(15),
                FlatStyle=FlatStyle.Flat,BackColor=Ink,ForeColor=Gold,AccessibleName=heading.Text};
            memory.SetBounds(D(280),D(341),D(172),D(32));
            memory.DrawMode=DrawMode.OwnerDrawFixed;
            memory.ItemHeight=D(24);
            memory.DrawItem+=(sender,e)=>{
                if(e.Index<0) return;
                bool selected=(e.State&DrawItemState.Selected)!=0;
                using(var fill=new SolidBrush(selected?Color.FromArgb(75,65,38):Ink))
                    e.Graphics.FillRectangle(fill,e.Bounds);
                var textArea=Rectangle.Inflate(e.Bounds,-D(4),0);
                TextRenderer.DrawText(e.Graphics,memory.Items[e.Index].ToString(),memory.Font,textArea,
                    selected?Gold:Light,TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine);
                e.DrawFocusRectangle();
            };
            foreach(int gb in ProfileBook.Limits) memory.Items.Add(gb==0?"Без ограничения":gb+" ГБ");
            dlg.Controls.Add(memory);
            label(36,380,418,24,book.Hardware);
            label(36,404,418,24,"Общий для всех профилей. Действует после перезапуска.");
            var note=label(36,434,418,46,"");
            memory.SelectedIndexChanged+=delegate {
                int gb=ProfileBook.Limits[memory.SelectedIndex];
                note.ForeColor=gb==0?Muted:Gold;
                note.Text=gb==0?"Windows управляет памятью автоматически.":
                    (gb<4?"При лимите менее 4 ГБ работа может замедлиться. ":"")+
                    "Если памяти не хватит, приложение может закрыться.";
            };
            memory.SelectedIndex=Array.IndexOf(ProfileBook.Limits,book.LimitGB);
            surface(321,166);
            var about=new PanelButton {Text="О программе",Font=Face(14),ForeColor=Muted,BackColor=Ink,
                FlatStyle=FlatStyle.Flat,Cursor=Cursors.Hand};
            about.FlatAppearance.BorderSize=0;
            about.FlatAppearance.MouseOverBackColor=card;
            about.FlatAppearance.MouseDownBackColor=Color.FromArgb(65,63,59);
            about.SetBounds(D(18),D(500),D(124),D(26));
            about.TextAlign=ContentAlignment.MiddleLeft;
            Round(about,6);
            about.Click+=delegate { About(dlg,appVersion); };
            dlg.Controls.Add(about);
            var version=label(21,527,174,24,"SR Desktop "+ShellVersion);
            version.BackColor=Ink;
            version.ForeColor=Color.FromArgb(165,161,154);
            var cancel=Make("Отмена",Color.FromArgb(65,63,59),Light,15);
            var ok=Make("Сохранить",Gold,Ink,15);
            cancel.SetBounds(D(204),D(504),D(120),D(42)); ok.SetBounds(D(336),D(504),D(136),D(42));
            Round(cancel,11); Round(ok,11);
            cancel.DialogResult=DialogResult.Cancel; ok.DialogResult=DialogResult.OK;
            dlg.AcceptButton=ok; dlg.CancelButton=cancel;
            dlg.Controls.AddRange(new Control[]{cancel,ok});
            bool saved;
            monitorSwitch=background;
            try { saved=dlg.ShowDialog(FindForm())==DialogResult.OK; }
            finally { monitorSwitch=null; }
            alerts=windows.Checked; monitor=background.Checked;
            volume=slider.Value;
            limit=ProfileBook.Limits[memory.SelectedIndex];
            return saved;
        }
    }
    internal ProfileBook.AddChoice ConfirmProfileLoad() {
        using(var dlg=new Form {Text="Добавление профиля",Icon=Desktop.Branding.App,
            FormBorderStyle=FormBorderStyle.FixedDialog,StartPosition=FormStartPosition.CenterParent,
            MaximizeBox=false,MinimizeBox=false,ShowInTaskbar=false,BackColor=Ink,ForeColor=Light,
            AutoScaleMode=AutoScaleMode.None,AutoScroll=true,ClientSize=new Size(D(470),D(300))}) {
            var title=new Label {Text="Отслеживание профилей",Font=Face(21,true)};
            title.SetBounds(D(24),D(19),D(422),D(32));
            var message=new Label {Font=Face(16),Text="Добавление большего количества профилей с включенной настройкой отслеживания может повлиять на производительность системы, все равно продолжить?"};
            message.SetBounds(D(24),D(61),D(422),D(90));
            var hint=new Label {Font=Face(14),ForeColor=Muted,Text="Отключить отслеживание профилей можно в настройках программы."};
            hint.SetBounds(D(24),D(153),D(422),D(42));
            var skip=new CheckBox {Text="Больше не спрашивать",Font=Face(15),Cursor=Cursors.Hand};
            skip.SetBounds(D(24),D(198),D(400),D(28));
            var cancel=Make("Отмена",Color.FromArgb(70,67,63),Light,15);
            var ok=Make("Продолжить",Gold,Ink,15);
            cancel.SetBounds(D(156),D(236),D(126),D(44));
            ok.SetBounds(D(294),D(236),D(152),D(44));
            Round(cancel,11); Round(ok,11);
            cancel.DialogResult=DialogResult.Cancel;
            ok.DialogResult=DialogResult.OK;
            dlg.Controls.AddRange(new Control[]{title,message,hint,skip,cancel,ok});
            dlg.CancelButton=cancel;
            dlg.ActiveControl=cancel;
            if(dlg.ShowDialog(FindForm())!=DialogResult.OK) return ProfileBook.AddChoice.Cancel;
            return skip.Checked?ProfileBook.AddChoice.DoNotAsk:ProfileBook.AddChoice.Continue;
        }
    }
    internal string AskName(Restaurant item,out string model) {
        using(var dlg=new Form { Text=item==null?"Добавить профиль":"Переименовать профиль",
            FormBorderStyle=FormBorderStyle.FixedDialog,StartPosition=FormStartPosition.CenterParent,
            MaximizeBox=false,MinimizeBox=false,ShowInTaskbar=false,BackColor=Ink,ForeColor=Light,
            AutoScaleMode=AutoScaleMode.None,AutoScroll=true,ClientSize=new Size(D(420),D(276)) }) {
            var label=new Label {Text="Название профиля",Font=Face(15,true)};
            label.SetBounds(D(20),D(16),D(380),D(25));
            var field=new TextBox { Font=Face(17),MaxLength=32,Text=item==null?"":item.Name,AccessibleName=label.Text };
            field.SetBounds(D(20),D(45),D(380),D(36));
            var deviceLabel=new Label {Text="Модель устройства",Font=Face(15,true)};
            deviceLabel.SetBounds(D(20),D(90),D(380),D(25));
            var device=new TextBox {Font=Face(17),MaxLength=40,AccessibleName=deviceLabel.Text,
                Text=item==null?Restaurant.DefaultModel:item.Model};
            device.SetBounds(D(20),D(119),D(380),D(36));
            var hint=new Label {Font=Face(14),ForeColor=Muted};
            hint.SetBounds(D(20),D(159),D(380),D(46));
            var ok=Make(item==null?"Добавить":"Сохранить",Gold,Ink,15);
            var no=Make("Отмена",Color.FromArgb(70,67,63),Light,15);
            no.SetBounds(D(138),D(212),D(120),D(44)); ok.SetBounds(D(270),D(212),D(130),D(44));
            Action validate=delegate {
                try {
                    ProfileBook.ValidModel(device.Text);
                    hint.ForeColor=Muted;
                    hint.Text=item==null?"Если оставить поле пустым, будет указано Windows.":
                        "Пустое поле вернёт Windows. Модель изменится при следующем открытии профиля.";
                    ok.Enabled=true;
                } catch(InvalidDataException error) {
                    hint.ForeColor=Gold; hint.Text=error.Message; ok.Enabled=false;
                }
            };
            device.TextChanged+=delegate {validate();};
            validate();
            ok.DialogResult=DialogResult.OK; no.DialogResult=DialogResult.Cancel;
            dlg.AcceptButton=ok; dlg.CancelButton=no;
            dlg.Controls.AddRange(new Control[]{field,device,label,deviceLabel,hint,no,ok});
            dlg.Shown+=delegate { field.Focus(); field.SelectAll(); };
            bool saved=dlg.ShowDialog(FindForm())==DialogResult.OK;
            model=saved?ProfileBook.ValidModel(device.Text):null;
            return saved?field.Text:null;
        }
    }
    protected override void Dispose(bool disposing) {
        if(disposing) {
            tips.Dispose(); small.Dispose();
        }
        base.Dispose(disposing);
    }
    sealed class ProfileList : Panel {
        readonly ProfilePanel owner;
        int offset,limit,grab;
        bool hot,dragging;
        internal ProfileList(ProfilePanel panel) {
            owner=panel;
            DoubleBuffered=true;
            AccessibleName="Список профилей";
        }
        int D(int n) { return owner.D(n); }
        int ThumbHeight { get { return Math.Max(D(30),(int)((long)Height*Height/(Height+limit))); } }
        int Travel { get { return Height-ThumbHeight; } }
        int ThumbTop { get { return (int)Math.Round((double)offset*Travel/limit); } }
        internal void ArrangeRows() {
            limit=Math.Max(0,D(78*(Controls.Count-1))+D(70)-Height);
            if(limit==0) Capture=false;
            MoveTo(offset);
        }
        void MoveTo(int value) {
            offset=Math.Max(0,Math.Min(limit,value));
            int width=Width-(limit>0?D(14):0);
            int index=0;
            foreach(Entry row in Controls)
                row.SetBounds(0,D(78*index++)-offset,width,D(70));
            Invalidate();
        }
        internal void Reveal(Control row) {
            if(row.Top<0) MoveTo(offset+row.Top);
            else if(row.Bottom>Height) MoveTo(offset+row.Bottom-Height);
        }
        protected override void OnMouseWheel(MouseEventArgs e) {
            if(limit>0) MoveTo(offset-(int)Math.Round((double)e.Delta*D(78)/SystemInformation.MouseWheelScrollDelta));
            var wheel=e as HandledMouseEventArgs;
            if(wheel!=null) wheel.Handled=true;
        }
        protected override void OnMouseDown(MouseEventArgs e) {
            if(limit==0 || e.Button!=MouseButtons.Left || e.X<Width-D(14)) return;
            grab=e.Y-ThumbTop;
            if(grab<0 || grab>=ThumbHeight) MoveTo(offset+(grab<0?-Height:Height));
            else { dragging=true; Capture=true; Invalidate(); }
        }
        protected override void OnMouseCaptureChanged(EventArgs e) {
            if(!Capture) { dragging=false; Invalidate(); }
            base.OnMouseCaptureChanged(e);
        }
        protected override void OnMouseMove(MouseEventArgs e) {
            if(dragging && limit>0) MoveTo((int)Math.Round((double)(e.Y-grab)*limit/Travel));
            bool over=limit>0 && e.X>=Width-D(14);
            if(hot!=over) { hot=over; Invalidate(); }
        }
        protected override void OnMouseLeave(EventArgs e) {
            hot=false; Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);
            if(limit==0) return;
            bool highlight=hot || dragging;
            int thickness=D(highlight?6:4);
            float x=Width-D(5), y=ThumbTop+thickness/2f;
            e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
            using(var pen=new Pen(highlight?Muted:Color.FromArgb(104,101,94),thickness) {
                StartCap=LineCap.Round,EndCap=LineCap.Round })
                e.Graphics.DrawLine(pen,x,y,x,y+ThumbHeight-thickness);
        }
    }
    sealed class Entry : Panel {
        readonly ProfilePanel parent;
        readonly Restaurant item;
        readonly Button open,edit,trash;
        readonly bool active;
        string detail;
        int bookings;
        bool hover;
        internal Entry(ProfilePanel panel,Restaurant profile) {
            DoubleBuffered=true; parent=panel; item=profile; active=item.Id==parent.book.Current;
            BackColor=active?Color.FromArgb(68,61,39):Color.FromArgb(51,50,47);
            open=parent.Make("",BackColor,Light,15);
            open.FlatAppearance.MouseOverBackColor=active?BackColor:Color.FromArgb(63,61,58);
            open.FlatAppearance.MouseDownBackColor=Color.FromArgb(74,68,52);
            open.AccessibleName=item.Name;
            edit=parent.Make("\uE70F",BackColor,Light,16);
            trash=parent.Make("\uE74D",BackColor,Light,16);
            foreach(var b in new[]{edit,trash}) b.Font=new Font("Segoe MDL2 Assets",16*parent.scale,GraphicsUnit.Pixel);
            trash.Enabled=parent.book.Items.Count>1;
            edit.AccessibleName="Переименовать "+item.Name;
            trash.AccessibleName=trash.Enabled?"Удалить "+item.Name:"Последний профиль нельзя удалить";
            foreach(var b in new[]{open,edit,trash}) {
                parent.tips.SetToolTip(b,b.AccessibleName);
                b.MouseEnter+=delegate { Hover(true); };
                b.MouseLeave+=delegate { Hover(ClientRectangle.Contains(PointToClient(Cursor.Position))); };
                b.GotFocus+=delegate {
                    if(!parent.ContainsFocus || !parent.Visible) return;
                    parent.list.Reveal(this);
                    Hover(true);
                };
            }
            Leave+=delegate { if(!ClientRectangle.Contains(PointToClient(Cursor.Position))) Hover(false); };
            open.Paint+=Draw;
            open.Click+=delegate { if(!active) parent.Command("select",item); };
            edit.Click+=delegate { parent.Command("edit",item); };
            trash.Click+=delegate { parent.Command("delete",item); };
            Controls.AddRange(new Control[]{open,edit,trash});
            Resize+=delegate { LayoutButtons(); parent.Round(this,12); };
            UpdateState(); LayoutButtons();
        }
        void Hover(bool value) { if(hover!=value) {hover=value; LayoutButtons(); open.Invalidate();} }
        void LayoutButtons() {
            int w=parent.D(34);
            open.SetBounds(0,0,Math.Max(1,Width-(hover?w*2:0)),Height);
            edit.SetBounds(Width-2*w,0,w,Height); trash.SetBounds(Width-w,0,w,Height);
            edit.Visible=trash.Visible=hover;
        }
        internal void UpdateState() {
            string s=(active?"Открыт · ":"")+parent.status(item);
            int count=!active && parent.book.Monitor?item.Bookings:0;
            if(s!=detail || count!=bookings) {
                detail=s; bookings=count;
                open.AccessibleDescription=s+(count>0?" · Новых броней в фоне — "+count:"");
                parent.tips.SetToolTip(open,item.Name+"\n"+open.AccessibleDescription);
                open.Invalidate();
            }
        }
        void Draw(object sender,PaintEventArgs e) {
            var flags=TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter;
            var g=e.Graphics;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            int reserve=0;
            if(bookings>0 && !hover) {
                string value=bookings>999?"999+":bookings.ToString();
                int h=parent.D(26), w=Math.Max(h,TextRenderer.MeasureText(value,open.Font).Width+parent.D(8));
                var badge=new Rectangle(open.Width-w-parent.D(12),(open.Height-h)/2,w,h);
                using(var path=new GraphicsPath()) using(var fill=new SolidBrush(Gold)) {
                    path.AddArc(badge.Left,badge.Top,h,h,90,180);
                    path.AddArc(badge.Right-h,badge.Top,h,h,270,180);
                    path.CloseFigure(); g.FillPath(fill,path);
                }
                TextRenderer.DrawText(g,value,open.Font,badge,Ink,TextFormatFlags.NoPadding|TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
                reserve=w+parent.D(8);
            }
            var r=new Rectangle(parent.D(13),parent.D(11),Math.Max(1,open.Width-parent.D(23)-reserve),parent.D(25));
            TextRenderer.DrawText(e.Graphics,item.Name,open.Font,r,Light,flags);
            r.Y=parent.D(35);
            if(detail.EndsWith("На связи",StringComparison.Ordinal)) {
                using(var b=new SolidBrush(Color.FromArgb(112,210,151)))
                    g.FillEllipse(b,r.X+parent.D(3),r.Y+parent.D(10),parent.D(6),parent.D(6));
                r.X+=parent.D(12); r.Width-=parent.D(12);
            }
            TextRenderer.DrawText(e.Graphics,detail,parent.small,r,active?Gold:Muted,flags);
        }
    }
}

internal sealed class DesktopFrame : Form {
    [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr window);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr window,int index);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window,int command);
    internal readonly Panel Surface=new Panel {Dock=DockStyle.Fill,BackColor=Color.FromArgb(34,33,31)};
    IntPtr child;
    internal DesktopFrame(ProfilePanel panel,string name,Rectangle normal,bool maximized) {
        AutoScaleMode=AutoScaleMode.None;
        StartPosition=FormStartPosition.Manual;
        Text="СмартРезерв · "+name;
        Icon=Desktop.Branding.App;
        var area=(normal.IsEmpty?Screen.PrimaryScreen:Screen.FromRectangle(normal)).WorkingArea;
        float scale;
        using(var g=CreateGraphics()) scale=g.DpiX/96f;
        MinimumSize=new Size(Math.Min(area.Width,(int)(680*scale)),Math.Min(area.Height,(int)(360*scale)));
        if(normal.IsEmpty || !area.IntersectsWith(normal)) {
            ClientSize=new Size((int)(1592*scale),(int)(800*scale));
            Size=new Size(Math.Min(Width,area.Width),Math.Min(Height,area.Height));
            Location=new Point(area.Left+(area.Width-Width)/2,area.Top+(area.Height-Height)/2);
        } else Bounds=normal;
        panel.Dock=DockStyle.Right;
        Controls.Add(Surface);
        Controls.Add(panel);
        Surface.Resize+=delegate { Fit(); };
        if(maximized) WindowState=FormWindowState.Maximized;
    }
    internal void Embed(System.Diagnostics.ProcessStartInfo start) {
        start.EnvironmentVariables["WINAPK_EMBED_PARENT"]=Surface.Handle.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
    internal bool Present(IntPtr window) {
        // IsWindowVisible is false until the enclosing frame is shown.
        if(window==IntPtr.Zero || GetParent(window)!=Surface.Handle || (GetWindowLong(window,-16)&0x10000000)==0) return false;
        child=window;
        Show();
        Fit();
        return true;
    }
    void Fit() {
        var size=Surface.ClientSize;
        if(child!=IntPtr.Zero && size.Width>0 && size.Height>0 && WindowState!=FormWindowState.Minimized &&
           GetParent(child)==Surface.Handle)
            SetWindowPos(child,IntPtr.Zero,0,0,size.Width,size.Height,0x4014); // async, preserve focus and Z order
    }
    internal void BringBack() {
        if(!Visible) return;
        if(WindowState==FormWindowState.Minimized) ShowWindow(Handle,9); // SW_RESTORE keeps previous maximization
        Activate();
    }
}
