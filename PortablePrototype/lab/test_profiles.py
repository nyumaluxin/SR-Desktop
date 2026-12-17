"""Compile UI and profile checks against production code. Only use temporary fixtures."""
import os
import subprocess
import tempfile
from pathlib import Path
from build_winapk_110 import BASE, LAB

tests = r'''
using System;
using System.IO;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using System.Reflection;

class Checks {
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr h,int msg,IntPtr w,IntPtr l);
    static void Wheel(Control target,int delta) {
        SendMessage(target.Handle,0x20A,(IntPtr)(delta<<16),IntPtr.Zero);
    }
    static void Preview(ProfilePanel ui,Panel list,string path) {
        using(var bmap=new Bitmap(ui.Width,ui.Height)) {
            ui.DrawToBitmap(bmap,ui.ClientRectangle);
            // DrawToBitmap ignores HWND regions. Reapply the actual UI clipping
            // against a synthetic client surface for the layout preview.
            using(var frame=new Bitmap(ui.Width+52,ui.Height+48))
            using(var g=Graphics.FromImage(frame)) {
                g.Clear(Color.FromArgb(17,16,15));
                g.TranslateTransform(28,24);
                using(var fill=new SolidBrush(Color.FromArgb(34,33,31)))
                    g.FillRectangle(fill,-28,0,28,ui.Height);
                using(var title=new SolidBrush(Color.FromArgb(247,242,239)))
                    g.FillRectangle(title,-28,-24,28,24);
                g.Clip=ui.Region;
                using(var fill=new SolidBrush(ui.BackColor)) g.FillRectangle(fill,ui.ClientRectangle);
                foreach(Control button in ui.Controls) {
                    if(button.Region==null) continue;
                    using(var area=button.Region.Clone()) {
                        area.Translate(button.Left,button.Top);
                        using(var rect=new Region(button.Bounds)) {rect.Exclude(area);g.ExcludeClip(rect);}
                    }
                }
                foreach(Control entry in list.Controls) {
                    using(var area=entry.Region.Clone()) {
                        area.Translate(list.Left+entry.Left,list.Top+entry.Top);
                        using(var rect=new Region(new Rectangle(list.Left+entry.Left,list.Top+entry.Top,entry.Width,entry.Height))) {
                            rect.Intersect(list.Bounds);
                            rect.Exclude(area);g.ExcludeClip(rect);
                        }
                    }
                }
                g.DrawImageUnscaled(bmap,0,0);
                frame.Save(path,System.Drawing.Imaging.ImageFormat.Png);
            }
        }
    }
    // DrawToBitmap skips WinForms regions. Use the window's real clip for each child.
    static void DrawRegions(Graphics g,Control c,Bitmap snapshot,int x,int y) {
        var state=g.Save();
        g.IntersectClip(new Rectangle(x,y,c.Width,c.Height));
        if(c.Region!=null) using(var area=c.Region.Clone()) {
            area.Translate(x,y);
            g.SetClip(area,System.Drawing.Drawing2D.CombineMode.Intersect);
        }
        using(var fill=new SolidBrush(c.BackColor)) g.FillRectangle(fill,x,y,c.Width,c.Height);
        var layer=g.Save();
        foreach(Control child in c.Controls)
            if(child.Visible) g.ExcludeClip(new Rectangle(x+child.Left,y+child.Top,child.Width,child.Height));
        g.DrawImageUnscaled(snapshot,0,0);
        g.Restore(layer);
        foreach(Control child in c.Controls)
            if(child.Visible) DrawRegions(g,child,snapshot,x+child.Left,y+child.Top);
        g.Restore(state);
    }
    static void CheckEdge(Control target) {
        using(var image=new Bitmap(target.Width,target.Height)) {
            target.DrawToBitmap(image,target.ClientRectangle);
            Must(image.GetPixel(target.Width/2,0).GetBrightness()<0.9f);
            Must(image.GetPixel(0,target.Height/2).GetBrightness()<0.9f);
        }
    }
    static void Must(bool value,[System.Runtime.CompilerServices.CallerLineNumber] int line=0) {
        if(!value) throw new Exception("check failed at C# line "+line);
    }
    static bool HasBadge(Control button) {
        using(var image=new Bitmap(button.Width,button.Height)) {
            button.DrawToBitmap(image,button.ClientRectangle);
            int gold=0;
            for(int x=button.Width*3/4;x<button.Width;x++)
                for(int y=0;y<button.Height;y++)
                    if(image.GetPixel(x,y).ToArgb()==Color.FromArgb(255,218,48).ToArgb()) gold++;
            return gold>100;
        }
    }
    static void Deliver(System.Diagnostics.ProcessStartInfo info,ProfileBook book,Restaurant item) {
        using(var session=new Push110(info,item,item.Id!=book.Current,book)) {
            Must(session.Child.WaitForExit(5000));
            var priv=BindingFlags.Instance|BindingFlags.NonPublic;
            Must(((System.Threading.Thread)typeof(Push110).GetField("reader",priv).GetValue(session)).Join(3000));
            session.Collect();
            session.Collect();
        }
    }
    static void Reject(Action run) {
        try {run();} catch(InvalidDataException) {return;}
        throw new Exception("expected rejection");
    }
    [STAThread] static void Main(string[] args) {
        if(args[0]=="events") {
            Console.Error.WriteLine("[W] SR110: UNTRUSTED_TEXT");
            foreach(var key in new[]{"FCM_NEW","NOTIFY","NEW","FCM_CANCEL","CANCEL","FCM_OTHER","FCM_NEW"})
                Console.Error.WriteLine("[W] SR110: "+key);
            return;
        }
        ProfileBook.LongPaths();
        Application.EnableVisualStyles();
        string root=Path.Combine(Environment.CurrentDirectory,"Sample");
        var book=new ProfileBook(root);
        if(args[0]=="links") {
            var victim=book.Find(File.ReadAllText("fixture-id"));
            string path=ProfileBook.Folder(root,victim.Id);
            book.DeleteInactive(victim);
            Must(!Directory.Exists(path) && Directory.Exists(Path.Combine(root,"runtime-example")));
            Console.WriteLine("OK: removed only fixture data, internal symlinks and JVM cache");
            return;
        }
        if(args[0]=="preflight") {
            var scan=typeof(ProfileBook).GetMethod("CheckedTree",BindingFlags.Static|BindingFlags.NonPublic);
            var links=new System.Collections.Generic.List<string>();
            string folder=args[1];
            var files=(System.Collections.Generic.IEnumerable<string>)scan.Invoke(null,new object[]{folder,folder,links});
            Console.WriteLine("Preflight: {0} entries, {1} internal links",files.Count(),links.Count);
            return;
        }
        if(args[0]=="junction") {
            var victim=book.Find(File.ReadAllText("fixture-id"));
            Reject(()=>book.DeleteInactive(victim));
            Must(new ProfileBook(root).Find(victim.Id).Name==victim.Name);
            Console.WriteLine("OK: junction rejected before deletion");
            return;
        }
        var flags=BindingFlags.Instance|BindingFlags.NonPublic;
        foreach(string name in new[]{null,"На набережной",new string('Ш',32)})
        foreach(bool returning in new[]{false,true}) {
            using(var splash=new Desktop(true,name,returning)) {
                var status=typeof(Desktop).GetField("status",flags);
                string action=returning?"Возвращаемся в профиль":"Переключаемся на профиль";
                Must((string)status.GetValue(splash)==(name==null?"Проверяем совместимость…":action));
                var launch=typeof(Desktop).GetMethod("LaunchStage",flags);
                launch.Invoke(splash,new object[]{"Проверяем компоненты…","",60});
                var refreshBar=typeof(Desktop).GetMethod("RefreshProgress",flags);
                var handle=splash.Handle;
                int invalidations=0;
                Rectangle dirty=Rectangle.Empty;
                splash.Invalidated+=delegate(object sender,InvalidateEventArgs e) {
                    invalidations++; dirty=e.InvalidRect;
                };
                refreshBar.Invoke(splash,null);
                Must(invalidations>0);
                int initial=invalidations;
                refreshBar.Invoke(splash,null);
                Must(invalidations==initial);
                launch.Invoke(splash,new object[]{"Проверяем компоненты…","",61});
                refreshBar.Invoke(splash,null);
                Must(invalidations>initial && dirty.Height<splash.Height/5);
                Must((string)status.GetValue(splash)==(name==null?"Проверяем компоненты…":action));
                if(name!=null) {
                    Must((string)typeof(Desktop).GetField("profileCaption",flags).GetValue(splash)=="«"+name+"»");
                    using(var image=new Bitmap(splash.Width,splash.Height)) {
                        splash.DrawToBitmap(image,splash.ClientRectangle);
                        if(!returning) image.Save(name.Length==32?"long.png":"switch.png",System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
                typeof(Desktop).GetMethod("Stage",flags).Invoke(splash,new object[]{"Продолжите в RuStore","",0});
                Must((string)status.GetValue(splash)=="Продолжите в RuStore");
                launch.Invoke(splash,new object[]{"Запускаем SmartReserve…","",-1});
                Must((string)status.GetValue(splash)==(name==null?"Запускаем SmartReserve…":action));
            }
        }
        Console.WriteLine("OK: startup, switch, restore, RuStore prompts and long profile name");
        var a=book.Find("main");
        Must(!Desktop.StoreExpired(false,TimeSpan.FromMinutes(8)));
        Must(Desktop.StoreExpired(false,TimeSpan.FromMinutes(25)));
        Must(!Desktop.StoreExpired(true,TimeSpan.FromSeconds(479)));
        Must(Desktop.StoreExpired(true,TimeSpan.FromMinutes(8)));
        var storeStart=Desktop.StoreStart();
        var live=Trial110.StartFor("main","sample.apk");
        var listener=Profiles.ReceiverStart(a,"sample.apk");
        Must(listener.EnvironmentVariables["MACAPK_JVM_OPTS"].Contains("-Xms16m"));
        Must(!listener.EnvironmentVariables["MACAPK_JVM_OPTS"].Contains("-Xmx"));
        Must(listener.RedirectStandardInput && listener.Arguments.EndsWith("com.macapk.gms.PushProbe"));
        Must(live.EnvironmentVariables["MACAPK_JVM_OPTS"]==null && storeStart.EnvironmentVariables["MACAPK_JVM_OPTS"]==null);
        Must(live.EnvironmentVariables["JAVA_TOOL_OPTIONS"]==null && listener.EnvironmentVariables["JAVA_TOOL_OPTIONS"]==null);
        Must(storeStart.EnvironmentVariables["JAVA_TOOL_OPTIONS"].Contains("trustStore=rustore.jks"));
        Must(storeStart.EnvironmentVariables["JAVA_TOOL_OPTIONS"].Contains("TieredStopAtLevel=1"));
        Console.WriteLine("OK: separate preparation timeout, receiver and store JVM settings");
        Must(a.Name=="Основной профиль" && ProfileBook.Folder(root,a.Id)==root);
        Reject(()=>book.DeleteInactive(a));
        Reject(()=>book.Add("   "));
        Reject(()=>book.Add("  ОСНОВНОЙ профиль  "));
        Reject(()=>book.Add("a\nb"));
        Reject(()=>ProfileBook.Folder(root,@"..\other"));
        var b=book.Add("  На Покровке ");
        var home=ProfileBook.Folder(root,b.Id);
        Directory.CreateDirectory(home);
        File.WriteAllText(Path.Combine(home,"sample"),"fixture");
        var cache=Path.Combine(home,"cache.jsa");
        File.WriteAllText(cache,"sample");
        File.SetAttributes(cache,FileAttributes.ReadOnly);
        var deep=@"\\?\"+home;
        while(deep.Length<275) deep=Path.Combine(deep,"nested");
        Directory.CreateDirectory(deep);
        File.WriteAllText(Path.Combine(deep,"sample"),"test");
        book.Rename(b,"На набережной");
        Reject(()=>book.Rename(a,b.Name));
        Must(ProfileBook.Folder(root,b.Id)==home && File.Exists(Path.Combine(home,"sample")));
        Must(new ProfileBook(root).Current==a.Id);
        book.Select(b.Id,true);
        Reject(()=>book.DeleteInactive(b));
        var again=new ProfileBook(root);
        Must(again.Folded && again.Current==b.Id && again.Find(b.Id).Name==b.Name);
        book.Select(a.Id,false);
        Must(new ProfileBook(root).Current==a.Id);
        var c=book.Add("Веранда");
        Must(!book.WindowsAlerts && book.Monitor);
        var info=new System.Diagnostics.ProcessStartInfo(Application.ExecutablePath,"events") {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true
        };
        string recovery=Path.Combine(root,"diagnostics","last-error.log");
        Directory.CreateDirectory(Path.GetDirectoryName(recovery));
        File.WriteAllText(recovery,"expired");
        File.SetLastWriteTimeUtc(recovery,DateTime.UtcNow.AddDays(-8));
        DesktopLog.Start(root);
        Must(System.Threading.SpinWait.SpinUntil(()=>!File.Exists(recovery),5000));
        using(var session=new Push110(info,b,true,book)) {
            Must(session.Child.WaitForExit(5000));
            var priv=BindingFlags.Instance|BindingFlags.NonPublic;
            Must(((System.Threading.Thread)typeof(Push110).GetField("reader",priv).GetValue(session)).Join(3000));
            typeof(Push110).GetMethod("Tick",priv).Invoke(session,new object[]{null,EventArgs.Empty});
            session.Collect();
            Must(b.Bookings==2 && a.Bookings==0);
            Must((int)typeof(Push110).GetMethod("Read",priv).Invoke(session,new object[]{"REQUEST"})==0);
            book.Configure(true,false);
            var prefs=new ProfileBook(root);
            Must(!prefs.Monitor && prefs.WindowsAlerts && b.Bookings==0);
            session.Collect(); Must(b.Bookings==0);
            book.Configure(false,true);
            session.Collect(); Must(b.Bookings==0);
        }
        Must(DesktopLog.Report().Contains("FCM_NEW count=2"));
        for(int i=0;i<1000;i++) DesktopLog.Event("noise "+i);
        DesktopLog.Event("before incident");
        try { throw new IOException("UNTRUSTED_TEXT "+root); }
        catch(Exception ex) { DesktopLog.Fault("fixture",ex); }
        Must(System.Threading.SpinWait.SpinUntil(()=>File.Exists(recovery),5000));
        for(int i=0;i<20000;i++) DesktopLog.Event("overflow "+i+" "+new string('x',600));
        string export=Path.Combine(root,"Журнал проверки.log");
        DesktopLog.Export(export);
        string report=File.ReadAllText(export);
        Must(report.Length<350000 && report.Contains("launcher build=") && report.Contains("Windows build="));
        Must(report.Contains("working=") && report.Contains("logical_cpu=") && report.Contains("ram="));
        Must(!report.Contains("UNTRUSTED_TEXT") && !report.Contains(root) && !report.Contains("overflow 100 "));
        Must(report.Contains("before incident") && report.Contains("overflow 19999 ") && report.Contains("IOException hr="));
        try { DesktopLog.Export(export); throw new Exception("expected collision"); }
        catch(IOException) { Must(File.ReadAllText(export)==report); }
        for(int i=0;i<80;i++) DesktopLog.Fault("burst "+i);
        DesktopLog.Stop(4);
        string saved=File.ReadAllText(recovery);
        Must(saved.Contains("burst 79") && saved.Contains("total=82") && !saved.Contains("UNTRUSTED_TEXT"));
        Must(Directory.GetFiles(Path.GetDirectoryName(recovery)).Length==1);
        Console.WriteLine("OK: metrics, 21000 events, error context, expiry, recovery, privacy, export collision");
        Console.WriteLine("OK: new bookings, no Android double count, silent mode, reset and preferences");
        Deliver(info,book,a);
        Must(a.Bookings==0);
        Deliver(info,book,b);
        Must(b.Bookings==2 && a.Bookings==0);
        using(File.Open(Path.Combine(root,"restaurants.v1"),FileMode.Open,FileAccess.Read,FileShare.None)) {
            try { book.Select(b.Id,false); throw new Exception("expected save failure"); }
            catch(IOException) {}
        }
        Must(book.Current==a.Id && b.Bookings==2);
        book.Select(b.Id,false);
        Must(a.Bookings==0 && b.Bookings==0);
        Deliver(info,book,a);
        Must(a.Bookings==2 && b.Bookings==0);
        book.Select(a.Id,false);
        Must(a.Bookings==0 && b.Bookings==0);
        Console.WriteLine("OK: only background events count, opening clears them, A-B-A");
        foreach(float scale in new[]{1f,1.25f,1.5f,2f}) {
            b.Bookings=12;
            c.Bookings=5;
            using(var ui=new ProfilePanel(book,x=>x==c?"Нужна установка":"На связи",scale)) {
                ui.Command=delegate {};
                var bounds=new Rectangle(-1920,0,1920,1080);
                var app=new Rectangle(-1880,45,1100,780);
                ui.Place(app,bounds);
                Must(bounds.Contains(ui.Bounds));
                int edge=0;
                Must(ui.Top==app.Top && ui.Bottom==app.Bottom && ui.Left+edge==app.Right);
                Must(!ui.Region.IsVisible(ui.Width-1,0) && !ui.Region.IsVisible(ui.Width-1,ui.Height-1));
                Must(ui.Region.IsVisible(edge,1) && ui.Region.IsVisible(edge,ui.Height-2));
                ui.Opacity=0;ui.Show();
                var lowered=new Rectangle(app.Left,bounds.Bottom-30,app.Width,app.Height);
                ui.Place(lowered,bounds);
                Must(ui.Top==lowered.Top && ui.Bottom==lowered.Bottom && ui.Left==lowered.Right);
                var tall=new Rectangle(app.Left,-120,app.Width,bounds.Height+240);
                ui.Place(tall,bounds);
                Must(ui.Top==tall.Top && ui.Bottom==tall.Bottom);
                ui.Place(app,bounds);
                Must(ui.Top==app.Top && ui.Bottom==app.Bottom);
                var toggle=ui.Controls.OfType<Button>().Single(x=>x.AccessibleName=="Скрыть профили");
                var gear=ui.Controls.OfType<Button>().Single(x=>x.AccessibleName=="Настройки уведомлений");
                Must(gear.Visible && gear.Right<toggle.Left);
                var bug=ui.Controls.OfType<Button>().Single(x=>x.AccessibleName=="Обратная связь");
                Must(bug.Visible && bug.Right<gear.Left && ui.Controls.OfType<Label>().First().Right+34*scale<bug.Left);
                using(var stop=new Timer {Interval=80}) {
                    stop.Tick+=delegate {
                        stop.Stop();
                        var dlg=Application.OpenForms.Cast<Form>().Single(x=>x.Text=="Обратная связь");
                        Must(dlg.Controls.OfType<Button>().Any(x=>x.Text=="Отправить с журналом"));
                        var radios=dlg.Controls.OfType<RadioButton>().ToArray();
                        Must(radios[0].Checked);
                        Must(dlg.Region!=null && !dlg.Region.IsVisible(0,0));
                        Must(radios.All(x=>x.Region!=null && !x.Region.IsVisible(0,0)));
                        var entry=(TextBox)dlg.GetType().GetField("input",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(dlg);
                        var hint=(Label)dlg.GetType().GetField("prompt",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(dlg);
                        Must(hint.Visible && hint.Text.StartsWith("Что произошло"));
                        if(scale==1) using(var snap=new Bitmap(dlg.Width,dlg.Height)) {
                            dlg.DrawToBitmap(snap,new Rectangle(Point.Empty,dlg.Size));
                            // WinForms draws overlapping siblings in reverse Z order in DrawToBitmap.
                            Must(hint.Parent.Controls.GetChildIndex(hint)==0);
                            hint.DrawToBitmap(snap,new Rectangle(dlg.PointToClient(hint.PointToScreen(Point.Empty)),hint.Size));
                            using(var frame=new Bitmap(dlg.Width,dlg.Height))
                            using(var g=Graphics.FromImage(frame)) {
                                DrawRegions(g,dlg,snap,0,0);
                                frame.Save("feedback.png",System.Drawing.Imaging.ImageFormat.Png);
                            }
                        }
                        foreach(Control control in dlg.Controls)
                            Must(!dlg.Controls.Cast<Control>().Any(x=>x!=control && x.Bounds.IntersectsWith(control.Bounds)));
                        radios[1].Checked=true;
                        Must(radios[1].Checked && !radios[0].Checked && hint.Text.StartsWith("Что вы хотите"));
                        entry.Text=new string('Ж',4000);
                        Must(!hint.Visible && dlg.Controls.OfType<Label>().Any(x=>x.Text=="4000 / 4000"));
                        entry.Clear();
                        Must(hint.Visible);
                        dlg.Controls.OfType<Button>().Single(x=>x.Text=="Отправить с журналом").PerformClick();
                        Must(dlg.Controls.OfType<Label>().Any(x=>x.Text.StartsWith("Заполните")));
                        dlg.Close();
                    };
                    stop.Start();
                    ui.FeedbackDialog();
                }
                using(var close=new Timer {Interval=60}) {
                    close.Tick+=delegate {
                        var dlg=Application.OpenForms.Cast<Form>().Single(x=>x.Text=="Настройки уведомлений");
                        close.Stop();
                        var options=dlg.Controls.OfType<CheckBox>().ToArray();
                        Must(options.Length==2 && !options[0].Checked && options[1].Checked);
                        foreach(Control control in dlg.Controls)
                            Must(dlg.ClientRectangle.Contains(control.Bounds) && !dlg.Controls.Cast<Control>().Any(x=>x!=control && x.Bounds.IntersectsWith(control.Bounds)));
                        Must(!Push110.IsAppWindow(dlg.Handle,System.Diagnostics.Process.GetCurrentProcess().Id));
                        foreach(var label in dlg.Controls.OfType<Label>())
                            Must(TextRenderer.MeasureText(label.Text,label.Font,new Size(label.Width,10000),TextFormatFlags.WordBreak).Height<=label.Height);
                        if(scale==1) using(var snap=new Bitmap(dlg.Width,dlg.Height)) {
                            dlg.DrawToBitmap(snap,new Rectangle(Point.Empty,dlg.Size));
                            snap.Save("settings.png",System.Drawing.Imaging.ImageFormat.Png);
                        }
                        options[0].Checked=true; options[1].Checked=false;
                        dlg.DialogResult=DialogResult.OK;
                    };
                    close.Start();
                    bool alerts,background;
                    Must(ui.AskSettings(out alerts,out background) && alerts && !background);
                }
                Must(toggle.Left>ui.Width*0.75 && toggle.Top<50*scale);
                var list=ui.Controls.OfType<Panel>().Single();
                Must(list.Controls.Count==3);
                Must(list.Controls[0].Width==list.Width);
                var row=list.Controls[1];
                var hover=row.GetType().GetMethod("Hover",BindingFlags.Instance|BindingFlags.NonPublic);
                var refresh=row.GetType().GetMethod("UpdateState",BindingFlags.Instance|BindingFlags.NonPublic);
                foreach(var card in new[]{list.Controls[0],row}) {
                    var item=card==row?b:a;
                    var open=card.Controls[0];
                    hover.Invoke(card,new object[]{false});
                    bool inactive=item.Id!=book.Current;
                    Must(HasBadge(open)==inactive);
                    var enter=typeof(Control).GetMethod("OnMouseEnter",BindingFlags.Instance|BindingFlags.NonPublic);
                    foreach(Control part in card.Controls) {
                        enter.Invoke(part,new object[]{EventArgs.Empty});
                        Must(part.Visible && !HasBadge(open));
                    }
                    item.Bookings++;
                    refresh.Invoke(card,null);
                    Must(!HasBadge(open));
                    hover.Invoke(card,new object[]{false});
                    Must(HasBadge(open)==inactive);
                    Must(open.AccessibleDescription.EndsWith(item.Bookings.ToString())==inactive);
                    item.Bookings--;
                    refresh.Invoke(card,null);
                }
                hover.Invoke(row,new object[]{true});
                Must(row.Controls.Cast<Control>().All(x=>x.Visible && row.ClientRectangle.Contains(x.Bounds)));
                if(scale==1) Preview(ui,list,args[0]);
                book.Select(a.Id,true);
                ui.Rebuild(); ui.Place(app,bounds);
                Must(ui.Width==(int)Math.Round(32*scale) && !list.Visible && ui.Left==app.Right);
                Must(ui.Region==null || ui.Region.IsVisible(ui.Width/2,ui.Height/2));
                ui.Place(lowered,bounds);
                Must(ui.Top==lowered.Top+(int)Math.Round(8*scale) && ui.Left==lowered.Right);
                Rectangle full=new Rectangle(bounds.Left,70,bounds.Width,bounds.Height-70);
                ui.Place(full,bounds);
                Must(bounds.Contains(ui.Bounds) && !full.IntersectsWith(ui.Bounds));
                book.Select(a.Id,false);
                ui.Rebuild(); ui.Place(app,bounds);
                Must(list.Visible && list.Controls.Count==3);
                book.Select(b.Id,false);
                ui.Rebuild();
                Must(!HasBadge(list.Controls[0].Controls[0]) && !HasBadge(list.Controls[1].Controls[0]));
                Must(HasBadge(list.Controls[2].Controls[0]) && c.Bookings==5 && b.Bookings==0);
                book.Select(a.Id,false);
            }
        }
        var many=new ProfileBook(Path.Combine(root,"scroll"));
        for(int i=1;i<=8;i++) many.Add("Ресторан "+i);
        many.Items[1].Bookings=4;
        foreach(float scale in new[]{1f,1.25f,1.5f,2f})
        using(var ui=new ProfilePanel(many,x=>"На связи",scale)) {
            ui.Command=delegate {};
            var screen=new Rectangle(0,0,1920,1080);
            ui.Place(new Rectangle(0,0,800,800),screen);
            ui.Opacity=0; ui.Show();
            var list=ui.Controls.OfType<Panel>().Single();
            var first=list.Controls[0];
            var last=list.Controls[8];
            Must(!list.AutoScroll && first.Width<list.Width && last.Bottom>list.Height);
            Wheel(first.Controls[0],-120);
            Must(first.Top<0);
            Wheel(list,120);
            Must(first.Top==0);
            int x=list.Width-5;
            SendMessage(list.Handle,0x201,(IntPtr)1,(IntPtr)(x+(5<<16)));
            SendMessage(list.Handle,0x200,(IntPtr)1,(IntPtr)(x+(list.Height<<16)));
            SendMessage(list.Handle,0x202,IntPtr.Zero,(IntPtr)(x+(list.Height<<16)));
            Must(last.Bottom==list.Height && !list.Capture);
            Must(last.Controls[0].Focus());
            Must(first.Controls[0].Focus());
            Must(first.Top==0);
            foreach(Control button in first.Controls) {
                Must(button.Focus());
                CheckEdge(button);
            }
            SendMessage(list.Handle,0x2A3,IntPtr.Zero,IntPtr.Zero);
            if(scale==1) Preview(ui,list,"scroll.png");
            ui.Place(new Rectangle(0,0,800,500),screen);
            Wheel(list,-120*12);
            Must(last.Bottom==list.Height);
            ui.Place(new Rectangle(0,0,800,800),screen);
            Must(last.Bottom==list.Height);
        }
        Console.WriteLine("OK: wheel, thumb drag, focus, resize and button edges 100-200%");
        book.DeleteInactive(b);
        Must(!Directory.Exists(home) && !new ProfileBook(root).Items.Any(x=>x.Id==b.Id));
        string original=Path.Combine(root,"Win.apk");
        Directory.CreateDirectory(original);
        string keep=Path.Combine(root,"runtime-example");
        Directory.CreateDirectory(keep);
        var linked=book.Add("Тест ссылки");
        Directory.CreateDirectory(ProfileBook.Folder(root,linked.Id));
        File.WriteAllText("fixture-id",linked.Id);
        book.Select(c.Id,false);
        book.DeleteInactive(a);
        Must(!Directory.Exists(original) && Directory.Exists(keep));
        Console.WriteLine("OK: validation, persistence, A-B-A, deletion, hover and live badge updates, panel 100-200%");
    }
}
'''

with tempfile.TemporaryDirectory(prefix="Панель тест ", dir=BASE) as folder:
    tmp = Path(folder)
    csc = Path(os.environ["SystemRoot"])/"Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    src = tmp/"Checks.cs"
    src.write_text(tests, "utf-8-sig")
    exe = tmp/"Checks.exe"
    subprocess.run([csc, "/nologo","/platform:x64","/codepage:65001","/main:Checks",
                    "/define:SR_PROFILES;SR_DESKTOP;SR_PUSH", "/r:System.Management.dll",
                    "/r:System.Net.Http.dll","/r:System.Runtime.Serialization.dll","/r:System.IO.Compression.dll","/resource:"+str(src)+",files","/out:"+str(exe),
                    "/resource:"+str(LAB/"SmartReserve.png")+",logo",
                    src, *[LAB/(n+".cs") for n in ("Desktop","Feedback","DesktopLog","DesktopUpdate","UpdatePackage","UpdateDownload","Profiles","ProfileBook","ProfilePanel","WinApk110","Push110")]],
                   cwd=tmp,check=True,timeout=60)
    subprocess.run([exe, tmp/"preview.png"],cwd=tmp,check=True,timeout=30)
    if os.environ.get("SR_CHECK_TEST_FOLDER"):
        folder_to_check=Path(os.environ["SR_CHECK_TEST_FOLDER"]).resolve(strict=True)
        subprocess.run([exe,"preflight",folder_to_check],cwd=tmp,check=True,timeout=30)
    fixture = (tmp/"fixture-id").read_text("utf8")
    if len(fixture)!=32 or any(ch not in "0123456789abcdef" for ch in fixture):
        raise ValueError("Fixture id")
    link = tmp/"Sample"/("p-"+fixture)/"link"
    target = tmp/"Sample/runtime-example"
    env = dict(os.environ, SR_TEST_LINK=str(link), SR_TEST_TARGET=str(target))
    subprocess.run(["powershell.exe", "-NoProfile", "-Command",
                    "$ErrorActionPreference='Stop'; New-Item -ItemType Junction -Path $env:SR_TEST_LINK "
                    "-Target $env:SR_TEST_TARGET | Out-Null"], cwd=tmp, env=env, check=True, timeout=15)
    if not link.is_junction() or link.resolve()!=target or target.resolve()!=target:
        raise RuntimeError("Unexpected fixture link")
    subprocess.run([exe, "junction"],cwd=tmp,check=True,timeout=15)
    if not link.is_junction() or not target.is_dir():
        raise RuntimeError("Changed fixture link")
    link.rmdir()
    inner = link.parent/"inner"
    inner.mkdir()
    (inner/"sample").write_bytes(b"sample")
    try:
        link.symlink_to(target, target_is_directory=True)
    except OSError as error:
        if getattr(error,"winerror",None)!=1314:
            raise
        print("Symlink creation unavailable for this Windows user")
    else:
        subprocess.run([exe,"junction"],cwd=tmp,check=True,timeout=15)
        if not link.is_symlink() or link.resolve()!=target:
            raise RuntimeError("External link fixture changed")
        link.unlink()
        link.symlink_to("inner",target_is_directory=True)
        (link.parent/"file-link").symlink_to(Path("inner")/"sample")
        subprocess.run([exe,"links"],cwd=tmp,check=True,timeout=15)
    preview=BASE/"profiles-panel.png"
    if preview.resolve()!=preview:
        raise ValueError("Unexpected preview path")
    (tmp/"preview.png").replace(preview)
    settings=BASE/"profiles-settings.png"
    if settings.resolve()!=settings:
        raise ValueError("Unexpected settings preview path")
    (tmp/"settings.png").replace(settings)
    scroll=BASE/"profiles-scroll.png"
    if scroll.resolve()!=scroll:
        raise ValueError("Unexpected preview path")
    (tmp/"scroll.png").replace(scroll)
    for name in ("switch","long","feedback"):
        target=BASE/("profiles-"+name+".png")
        if target.resolve()!=target:
            raise ValueError("Unexpected splash preview path")
        (tmp/(name+".png")).replace(target)
