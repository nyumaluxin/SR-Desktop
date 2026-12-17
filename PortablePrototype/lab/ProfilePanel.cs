using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.Runtime.InteropServices;

internal sealed partial class ProfilePanel : Form {
    readonly ProfileBook book;
    readonly Func<Restaurant,string> status;
    readonly ProfileList list;
    readonly Button add;
    readonly HeaderButton fold,settings,feedback;
    readonly Label header;
    readonly Font small;
    readonly float scale;
    readonly ToolTip tips=new ToolTip();
    internal Action<string,Restaurant> Command;
    static readonly Color Ink=Color.FromArgb(39,38,36), Gold=Color.FromArgb(255,218,48),
        Light=Color.FromArgb(248,246,241), Muted=Color.FromArgb(195,190,181);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h,out Edges r);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h,ref Point p);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
    delegate void LocationChange(IntPtr hook,uint evt,IntPtr window,int obj,int child,uint thread,uint time);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint first,uint last,IntPtr mod,LocationChange callback,uint pid,uint thread,uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    IntPtr hook,anchor;
    LocationChange moved;
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [StructLayout(LayoutKind.Sequential)] struct Edges { public int Left,Top,Right,Bottom; }
    sealed class Host : IWin32Window {
        public IntPtr Handle {get; private set;}
        internal Host(IntPtr h) { Handle=h; }
    }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);
        if(book.Folded) return;
        var g=e.Graphics;
        using(var pen=new Pen(Color.FromArgb(62,60,56))) {
            g.DrawLine(pen,0,0,0,Height);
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
    // Paint header buttons without the default rectangular focus border.
    sealed class HeaderButton : Button {
        readonly float zoom;
        readonly bool gear,bug;
        internal bool Folded;
        internal HeaderButton(float scale,bool settings,bool insect=false) {
            zoom=scale; gear=settings; bug=insect; FlatStyle=FlatStyle.Flat; Cursor=Cursors.Hand;
            DoubleBuffered=true; BackColor=Color.FromArgb(55,53,49);
        }
        protected override void OnPaint(PaintEventArgs e) {
            var g=e.Graphics;
            bool hot=ClientRectangle.Contains(PointToClient(Cursor.Position));
            g.Clear(hot || (Focused && ShowFocusCues)?Color.FromArgb(82,76,60):BackColor);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.TranslateTransform(Width/2f,Height/2f);
            g.ScaleTransform(zoom,zoom);
            using(var pen=new Pen(gear && !hot?Light:Gold,gear?1.65f:2f) {
                LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round}) {
                if(bug) {
                    DrawBug(g,pen);
                } else if(gear) {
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
        DoubleBuffered=true; AutoScaleMode=AutoScaleMode.None; StartPosition=FormStartPosition.Manual;
        Text="Профили SR Desktop"; FormBorderStyle=FormBorderStyle.None; ShowInTaskbar=false;
        BackColor=Ink; ForeColor=Light;
        header=new Label {Text="Профили",Font=Face(21,true),TextAlign=ContentAlignment.MiddleLeft};
        small=Face(13);
        feedback=new HeaderButton(scale,true,true);
        feedback.AccessibleName="Обратная связь";
        feedback.Click+=delegate { Command("feedback",null); };
        tips.SetToolTip(feedback,feedback.AccessibleName);
        settings=new HeaderButton(scale,true);
        settings.AccessibleName="Настройки уведомлений";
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
        fold=new HeaderButton(scale,false);
        add.Click+=delegate { Command("add",null); };
        fold.Click+=delegate { Command("fold",null); };
        Controls.AddRange(new Control[]{header,list,add,feedback,settings,fold});
        KeyPreview=true;
        KeyDown+=delegate(object s,KeyEventArgs e) {
            if(e.KeyCode==Keys.Escape && !book.Folded) { e.Handled=true; Command("fold",null); }
        };
        Rebuild();
    }
    internal void Rebuild() {
        tips.RemoveAll();
        tips.SetToolTip(settings,settings.AccessibleName);
        while(list.Controls.Count>0) list.Controls[0].Dispose();
        foreach(var item in book.Items) {
            var row=new Entry(this,item);
            list.Controls.Add(row);
        }
        fold.Folded=book.Folded; fold.Invalidate(); Invalidate();
        fold.AccessibleName=book.Folded?"Показать профили":"Скрыть профили";
        tips.SetToolTip(fold,fold.AccessibleName);
        if(anchor!=IntPtr.Zero) Follow(anchor);
        Arrange();
    }
    void Arrange() {
        header.Visible=list.Visible=add.Visible=feedback.Visible=settings.Visible=!book.Folded;
        if(book.Folded) {
            fold.Bounds=ClientRectangle;
            var oldButton=fold.Region; fold.Region=null;
            if(oldButton!=null) oldButton.Dispose();
        } else {
            fold.SetBounds(Width-D(54),D(15),D(36),D(36));
            Round(fold,11);
            settings.SetBounds(Width-D(98),D(15),D(36),D(36)); Round(settings,11);
            feedback.SetBounds(Width-D(142),D(15),D(36),D(36)); Round(feedback,11);
        }
        using(var path=new GraphicsPath()) {
            int d=Math.Min(Math.Min(Height,Width),D(book.Folded?24:46));
            if(d<=0) return;
            path.AddLine(0,0,Width-d/2,0);
            path.AddArc(Width-d,0,d,d,270,90);
            path.AddArc(Width-d,Height-d,d,d,0,90);
            path.AddLine(Width-d/2,Height,0,Height);
            path.CloseFigure();
            var old=Region; Region=new Region(path); if(old!=null) old.Dispose();
        }
        if(book.Folded) return;
        if(Width<=D(60)) return; // The next Follow restores the expanded bounds.
        int x=D(18), w=Width-x-D(18);
        header.SetBounds(x,D(15),TextRenderer.MeasureText(header.Text,header.Font).Width,D(36));
        int bottom=Math.Min(Height-D(62),D(93+list.Controls.Count*78));
        list.SetBounds(x,D(82),w,Math.Max(D(64),bottom-D(93)));
        list.ArrangeRows();
        add.SetBounds(x,bottom,w,D(46));
        Round(add,13);
        Invalidate();
    }
    internal void Place(Rectangle app,Rectangle screen) {
        int width=D(book.Folded?32:312);
        int height=book.Folded?D(52):Math.Max(D(236),app.Height);
        int x=Math.Max(screen.Left,Math.Min(app.Right,screen.Right-width));
        // The host can extend past the taskbar. Let Windows clip both windows together.
        int y=app.Top+(book.Folded?D(8):0);
        if(book.Folded && app.Right+width>screen.Right) {
            // No room at the right edge. Stay above the Android surface, clear of
            // the Windows caption buttons, including when the host is maximized.
            height=Math.Min(D(26),Math.Max(D(20),app.Top-screen.Top));
            x=Math.Max(screen.Left,Math.Min(screen.Right,app.Right)-D(192));
            y=Math.Max(screen.Top,app.Top-height);
        }
        var box=new Rectangle(x,y,width,height);
        if(Bounds!=box) { bool resize=Size!=box.Size; Bounds=box; if(resize) Arrange(); }
    }
    internal void Follow(IntPtr h) {
        Edges r; Point origin=Point.Empty;
        if(h==IntPtr.Zero || !IsWindowVisible(h) || IsIconic(h) || !GetClientRect(h,out r) ||
           !ClientToScreen(h,ref origin) || r.Right<=0 || r.Bottom<=0) {
            if(Visible) Hide(); return;
        }
        if(h!=anchor) {
            if(hook!=IntPtr.Zero) UnhookWinEvent(hook);
            anchor=h;
            uint pid;
            uint thread=GetWindowThreadProcessId(h,out pid);
            moved=delegate(IntPtr token,uint evt,IntPtr window,int obj,int child,uint tid,uint time) {
                if(window==anchor && obj==0 && Visible && !IsDisposed) Follow(window);
            };
            hook=thread==0?IntPtr.Zero:SetWinEventHook(0x800B,0x800B,IntPtr.Zero,moved,pid,thread,0);
        }
        Place(new Rectangle(origin.X,origin.Y,r.Right,r.Bottom),Screen.FromHandle(h).WorkingArea);
        if(!Visible) Show(new Host(h));
        foreach(Entry row in list.Controls) row.UpdateState();
    }
    CheckBox Option(Form dlg,int y,int height,string title,string body,bool enabled,string warning=null) {
        var toggle=new CheckBox {Text=title,Checked=enabled,Font=Face(16,true),Cursor=Cursors.Hand,
            Padding=new Padding(D(4),0,0,0),AutoSize=false};
        toggle.SetBounds(D(20),D(y),D(404),D(32));
        var hint=new Label {Text=body,Font=Face(14),ForeColor=Muted};
        int offset=35;
        if(warning!=null) {
            var notice=new Label {Text=warning,Font=Face(14,true),ForeColor=Gold};
            notice.SetBounds(D(42),D(y+offset),D(376),D(24));
            dlg.Controls.Add(notice);
            offset+=24;
        }
        hint.SetBounds(D(42),D(y+offset),D(376),D(height-offset));
        dlg.Controls.AddRange(new Control[]{toggle,hint});
        return toggle;
    }
    internal bool AskSettings(out bool alerts,out bool monitor) {
        using(var dlg=new Form {Text="Настройки уведомлений",BackColor=Ink,ForeColor=Light,
            FormBorderStyle=FormBorderStyle.FixedDialog,StartPosition=FormStartPosition.CenterParent,
            MaximizeBox=false,MinimizeBox=false,ShowInTaskbar=false,AutoScaleMode=AutoScaleMode.None,
            ClientSize=new Size(D(444),D(320))}) {
            var windows=Option(dlg,14,96,"Встроенные уведомления Windows",
                "Windows покажет уведомление о новой онлайн-брони или её отмене.",book.WindowsAlerts);
            var background=Option(dlg,116,138,"Уведомления из неактивных профилей",
                "Программа отслеживает новые брони и отмены в других профилях, чтобы вы могли получать уведомления, не переключаясь между ними.",book.Monitor,
                "Внимание! Расход оперативной памяти возрастёт.");
            var cancel=Make("Отмена",Color.FromArgb(65,63,59),Light,15);
            var ok=Make("Сохранить",Gold,Ink,15);
            cancel.SetBounds(D(156),D(262),D(120),D(42)); ok.SetBounds(D(286),D(262),D(134),D(42));
            Round(cancel,11); Round(ok,11);
            cancel.DialogResult=DialogResult.Cancel; ok.DialogResult=DialogResult.OK;
            dlg.AcceptButton=ok; dlg.CancelButton=cancel;
            dlg.Controls.AddRange(new Control[]{cancel,ok});
            bool saved=dlg.ShowDialog(this)==DialogResult.OK;
            alerts=windows.Checked; monitor=background.Checked;
            return saved;
        }
    }
    internal string AskName(Restaurant item) {
        using(var dlg=new Form { Text=item==null?"Добавить профиль":"Переименовать профиль",
            FormBorderStyle=FormBorderStyle.FixedDialog,StartPosition=FormStartPosition.CenterParent,
            MaximizeBox=false,MinimizeBox=false,ShowInTaskbar=false,BackColor=Ink,ForeColor=Light,
            AutoScaleMode=AutoScaleMode.None,ClientSize=new Size(D(380),D(176)) }) {
            var label=new Label {Text="Название профиля",Font=Face(15,true)};
            label.SetBounds(D(20),D(16),D(340),D(26));
            var field=new TextBox { Font=Face(17),MaxLength=32,Text=item==null?"":item.Name };
            field.SetBounds(D(20),D(50),D(340),D(36));
            var ok=Make(item==null?"Добавить":"Сохранить",Gold,Ink,15);
            var no=Make("Отмена",Color.FromArgb(70,67,63),Light,15);
            no.SetBounds(D(98),D(110),D(120),D(44)); ok.SetBounds(D(230),D(110),D(130),D(44));
            ok.DialogResult=DialogResult.OK; no.DialogResult=DialogResult.Cancel;
            dlg.AcceptButton=ok; dlg.CancelButton=no;
            dlg.Controls.AddRange(new Control[]{field,label,no,ok});
            dlg.Shown+=delegate { field.Focus(); field.SelectAll(); };
            return dlg.ShowDialog(this)==DialogResult.OK?field.Text:null;
        }
    }
    protected override void Dispose(bool disposing) {
        if(disposing) {
            anchor=IntPtr.Zero;
            if(hook!=IntPtr.Zero) {UnhookWinEvent(hook);hook=IntPtr.Zero;}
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
