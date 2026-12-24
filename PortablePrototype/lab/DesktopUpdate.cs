using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class DesktopUpdate {
    static CancellationTokenSource active;
    static bool ready, closing, cancelled;
    static string helper;
    static Form window;
    static UpdateCard card;
    static UpdatePackage pending;
    static void Cancel() {
        if(active!=null) {cancelled=true; active.Cancel();}
    }
    internal static void Attach(Form frame) {
        window=frame;
        if(pending==null || frame.IsDisposed) return;
        if(card!=null) card.Dispose();
        card=new UpdateCard(pending,false);
        card.Action.Click+=delegate {
            if(ready) Dismiss();
            else { card.Action.Enabled=false; Cancel(); }
        };
        card.Expired+=Dismiss;
        card.Place(frame);
        if(ready) card.Complete();
    }
    static void Dismiss() {
        pending=null;
        if(card!=null) card.Dispose();
        card=null;
    }
    internal static void Cleanup() {
        try { UpdatePackage.Cleanup(); }
        catch(Exception ex) { DesktopLog.Fault("update",ex); }
    }
    internal static void AddMenu(ContextMenuStrip menu) {
        var item=menu.Items.Add("Проверить обновления SR Desktop…",null,delegate {
            if(active!=null) Cancel();
            else if(!ready) Check(true);
        });
        menu.Opening+=delegate {
            item.Enabled=!ready;
            int progress=UpdateDownload.Percent;
            item.Text=ready?"Обновление при выходе":active!=null?
                (progress<0?"Проверка… Отменить":"Загрузка "+progress+"% · Отменить"):
                "Проверить обновления SR Desktop "+UpdatePackage.Current.ToString(3)+"…";
        };
    }
    internal static async void Check(bool manual) {
        if(active!=null || ready || closing) return;
        UpdateDownload.Percent=-1;
        using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15)))
        using(var data=new MemoryStream()) {
            active=timeout;
            try {
                using(var client=UpdateDownload.Client()) {
                    var token=timeout.Token;
                    var package=await Task.Run(async delegate {
                        if(!await UpdateDownload.Fetch(client,"latest/download/"+UpdatePackage.Manifest,data,1024,false,token)) return null;
                        return UpdatePackage.Parse(data.ToArray());
                    });
                    if(closing || token.IsCancellationRequested) return;
                    if(package==null || package.Version<=UpdatePackage.Current) {
                        if(manual) MessageBox.Show(package==null?"Обновление на GitHub не опубликовано.":"Установлена актуальная версия.","SR Desktop");
                        return;
                    }
                    timeout.CancelAfter(Timeout.Infinite);
                    if(window==null || window.IsDisposed || !UpdateCard.Ask(window,package) || closing || token.IsCancellationRequested) return;
                    UpdateDownload.Percent=0;
                    pending=package;
                    Attach(window);
                    timeout.CancelAfter(TimeSpan.FromMinutes(15));
                    string exe=Desktop.PackagePath;
                    helper=await Task.Run(()=>UpdateDownload.Stage(client,exe,data.ToArray(),token));
                    if(closing || token.IsCancellationRequested) { Cleanup(); return; }
                    ready=true;
                    if(card!=null && !card.IsDisposed) card.Complete();
                }
            } catch(Exception ex) {
                DesktopLog.Fault("update",ex);
                if(!closing && (manual || UpdateDownload.Percent>=0) && !cancelled)
                    MessageBox.Show(UpdateDownload.Percent<0?"Не удалось проверить обновления. Повторите позже.":
                        "Обновление не подготовлено. Проверьте подключение, свободное место и права на папку программы. Имя файла должно быть SmartReserve.exe.","SR Desktop");
            } finally {if(!ready) Dismiss(); active=null; cancelled=false;}
        }
    }
    internal static void Finish(bool success) {
        closing=true;
        Dismiss();
        if(active!=null) active.Cancel();
        if(!ready) return;
        if(!success) { Cleanup(); return; }
        try {
            using(var stream=typeof(DesktopUpdate).Assembly.GetManifestResourceStream("update-helper"))
            using(var sha=System.Security.Cryptography.SHA256.Create())
            using(var locked=File.OpenRead(UpdatePackage.Safe(helper))) {
                var digest=BitConverter.ToString(sha.ComputeHash(stream));
                if(BitConverter.ToString(sha.ComputeHash(locked))!=digest) throw new InvalidDataException();
                using(var self=Process.GetCurrentProcess())
                using(Process.Start(new ProcessStartInfo(helper,self.Id+" \""+Desktop.PackagePath+"\"") {
                    UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(Desktop.PackagePath)
                })) {}
            }
        } catch(Exception ex) {
            Cleanup();
            DesktopLog.Fault("update",ex);
            MessageBox.Show("Не удалось запустить обновление. Повторите проверку при следующем запуске.","SR Desktop");
        }
    }
}

internal sealed class UpdateCard : UserControl {
    static readonly Color Ink=Color.FromArgb(39,38,36), Gold=Color.FromArgb(255,218,48),
        Light=Color.FromArgb(250,248,243), Muted=Color.FromArgb(201,197,188),
        Rail=Color.FromArgb(70,68,63), Mint=Color.FromArgb(119,225,171);
    readonly float scale;
    readonly bool offer;
    readonly string version,size;
    readonly System.Windows.Forms.Timer clock=new System.Windows.Forms.Timer {Interval=150};
    readonly Font heading,body,small;
    internal readonly Button Action,Later;
    internal event Action Expired;
    int percent;
    bool done;
    int D(int n) {return (int)Math.Round(n*scale);}
    Rectangle Box(int x,int y,int w,int h) {return new Rectangle(D(x),D(y),D(w),D(h));}
    static void Round(Control control,int r) {
        using(var path=new GraphicsPath()) {
            int d=r*2,x=control.Width-d,y=control.Height-d;
            path.AddArc(0,0,d,d,180,90); path.AddArc(x,0,d,d,270,90);
            path.AddArc(x,y,d,d,0,90); path.AddArc(0,y,d,d,90,90);
            path.CloseFigure();
            control.Region=new Region(path);
        }
    }
    Button Make(string text,Rectangle bounds,bool primary) {
        var b=new Button {Text=text,FlatStyle=FlatStyle.Flat,Font=body,
            BackColor=primary?Gold:Rail,ForeColor=primary?Ink:Light,Cursor=Cursors.Hand,
            Bounds=bounds,UseVisualStyleBackColor=false};
        b.FlatAppearance.BorderSize=0;
        b.FlatAppearance.MouseOverBackColor=primary?Color.FromArgb(255,230,110):Color.FromArgb(90,87,81);
        Round(b,D(9));
        Controls.Add(b);
        return b;
    }
    internal UpdateCard(UpdatePackage package,bool prompt,float zoom=0) {
        offer=prompt;
        using(var g=CreateGraphics()) scale=zoom>0?zoom:g.DpiX/96f;
        AutoScaleMode=AutoScaleMode.None;
        DoubleBuffered=true;
        BackColor=Ink;
        size=((package.Size+999999)/1000000)+" МБ";
        version=package.Version.ToString(3);
        heading=new Font("Segoe UI Semibold",scale*(offer?23:16),GraphicsUnit.Pixel);
        body=new Font("Segoe UI Semibold",scale*14,GraphicsUnit.Pixel);
        small=new Font("Segoe UI",scale*(offer?15:14),GraphicsUnit.Pixel);
        Size=offer?new Size(D(440),D(230)):new Size(D(360),D(116));
        AccessibleName="Обновление SR Desktop "+version;
        if(offer) {
            Later=Make("Позже",Box(24,164,116,42),false);
            Later.DialogResult=DialogResult.Cancel;
            Action=Make("Скачать обновление",Box(152,164,264,42),true);
            Action.DialogResult=DialogResult.Yes;
        } else {
            Round(this,D(16));
            Action=Make("Отменить",Box(246,68,98,32),false);
            clock.Tick+=delegate {
                if(done) {
                    var frame=FindForm();
                    if(frame!=null && (!frame.Visible || frame.WindowState==FormWindowState.Minimized)) return;
                    clock.Stop();
                    if(Expired!=null) Expired();
                    return;
                }
                int value=UpdateDownload.Percent;
                if(value!=percent) {percent=value; Invalidate();}
            };
            clock.Start();
        }
    }
    internal static bool Ask(Form owner,UpdatePackage package) {
        if(owner.WindowState==FormWindowState.Minimized) Restore(owner.Handle,9);
        using(var dialog=new Form {Text="Обновление SR Desktop",ShowInTaskbar=false,
            StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.None,
            BackColor=Ink,AutoScaleMode=AutoScaleMode.None}) {
            var content=new UpdateCard(package,true);
            dialog.ClientSize=content.Size;
            Round(dialog,content.D(18));
            dialog.Controls.Add(content);
            dialog.CancelButton=content.Later;
            content.ActiveControl=content.Later;
            return dialog.ShowDialog(owner)==DialogResult.Yes;
        }
    }
    [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="ShowWindow")]
    static extern bool Restore(IntPtr handle,int command);
    internal void Place(Form frame) {
        Location=new Point(frame.ClientSize.Width-Width-D(16),frame.ClientSize.Height-Height-D(16));
        frame.Controls.Add(this);
        Anchor=AnchorStyles.Bottom|AnchorStyles.Right;
        BringToFront();
    }
    internal void Complete() {
        done=true;
        AccessibleName="Обновление готово. Установится при закрытии SR Desktop.";
        Action.Text="Понятно";
        Action.Enabled=true;
        clock.Interval=12000;
        Invalidate();
    }
    void Line(Graphics g,string text,Font font,Color color,Rectangle box,bool right=false) {
        TextRenderer.DrawText(g,text,font,box,color,TextFormatFlags.NoPadding|TextFormatFlags.SingleLine|
            TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|(right?TextFormatFlags.Right:TextFormatFlags.Left));
    }
    protected override void OnPaint(PaintEventArgs e) {
        var g=e.Graphics;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        Color accent=done?Mint:Gold;
        int x=offer?24:16,y=offer?24:14,d=offer?48:32;
        using(var fill=new SolidBrush(accent)) g.FillEllipse(fill,Box(x,y,d,d));
        var state=g.Save();
        g.TranslateTransform(D(x+d/2),D(y+d/2));
        float zoom=scale*d/32f;
        g.ScaleTransform(zoom,zoom);
        using(var p=new Pen(Ink,2.4f) {StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round}) {
            if(done) g.DrawLines(p,new[]{new Point(-7,0),new Point(-2,5),new Point(7,-5)});
            else {
                g.DrawLine(p,0,-8,0,3);
                g.DrawLines(p,new[]{new Point(-5,-1),new Point(0,4),new Point(5,-1)});
                g.DrawLine(p,-7,8,7,8);
            }
        }
        g.Restore(state);
        if(offer) {
            Line(g,"Доступно обновление",heading,Light,Box(88,19,330,32));
            Line(g,"SR Desktop  "+version+"   ·   "+size,body,Gold,Box(89,52,326,22));
            Line(g,"Пока идёт загрузка, можно продолжать работу.",small,Light,Box(24,88,396,23));
            Line(g,"Обновление установится при выходе из SR Desktop.",small,Muted,Box(24,113,396,23));
            return;
        }
        if(done) {
            Line(g,"Обновление готово",heading,Light,Box(60,17,284,24));
            Line(g,"При следующем запуске",small,Light,Box(16,54,228,22));
            Line(g,"откроется версия "+version+".",small,Light,Box(16,76,228,22));
        } else {
            Line(g,percent>=100?"Проверяем файл…":"Загрузка обновления",heading,Light,Box(60,17,224,24));
            Line(g,percent+"%",body,Gold,Box(282,17,62,24),true);
            using(var track=new SolidBrush(Rail)) g.FillRectangle(track,Box(16,54,328,4));
            using(var bar=new SolidBrush(Gold)) g.FillRectangle(bar,Box(16,54,328*percent/100,4));
            Line(g,"SR Desktop "+version+"   ·   "+size,small,Muted,Box(16,70,224,28));
        }
    }
    protected override void Dispose(bool disposing) {
        if(disposing) {
            clock.Dispose();
            heading.Dispose(); body.Dispose(); small.Dispose();
        }
        base.Dispose(disposing);
    }
}
