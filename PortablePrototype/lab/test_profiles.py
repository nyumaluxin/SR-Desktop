"""Compile UI and profile checks against production code. Only use temporary fixtures."""
import os
import sys
import subprocess
import tempfile
import zipfile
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
    static void DeleteTest() {
        try {
            // A standalone managed test already targets 4.8 and misses the native
            // host's legacy path defaults. Check the domain before touching data.
            Must(AppDomain.CurrentDomain.SetupInformation.TargetFrameworkName==".NETFramework,Version=v4.8");
            string root=Path.Combine(Environment.CurrentDirectory,"Проверка удаления "+Guid.NewGuid().ToString("N"));
            var book=new ProfileBook(root,8192,4);
            string keep=Path.Combine(root,"sample");
            File.WriteAllText(keep,"keep");
            var item=book.Add("Ресторан 2");
            string folder=ProfileBook.Folder(root,item.Id);
            string deep=ProfileBook.Extended(Path.Combine(folder,"Win.apk"));
            while(deep.Length<275) deep=Path.Combine(deep,"nested");
            Directory.CreateDirectory(deep);
            File.WriteAllText(Path.Combine(deep,"sample"),"test");
            System.Threading.Tasks.Task.Run(()=>book.DeleteInactive(item)).GetAwaiter().GetResult();
            Must(!Directory.Exists(folder) && File.ReadAllText(keep)=="keep");
            Must(new ProfileBook(root,8192,4).Items.Single().Id=="main");
            File.WriteAllText("delete-ok","ok");
        } catch(Exception ex) {
            File.WriteAllText("delete-error",ex.HResult+" "+ex);
        }
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool IsProcessInJob(IntPtr child,Microsoft.Win32.SafeHandles.SafeFileHandle job,out bool inside);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool QueryInformationJobObject(Microsoft.Win32.SafeHandles.SafeFileHandle job,int kind,
        [System.Runtime.InteropServices.Out] byte[] data,int size,IntPtr returned);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr h,int msg,IntPtr w,IntPtr l);
    static void Wheel(Control target,int delta) {
        SendMessage(target.Handle,0x20A,(IntPtr)(delta<<16),IntPtr.Zero);
    }
    static void CheckFooter(ProfilePanel ui) {
        var add=ui.Controls.OfType<Button>().Single(x=>x.Text=="Добавить профиль");
        var bug=ui.Controls.OfType<Button>().Single(x=>x.AccessibleName=="Обратная связь");
        var list=ui.Controls.OfType<Panel>().Single();
        var cpu=ui.Controls.OfType<Label>().Single(x=>x.Text.StartsWith("ЦП "));
        var ram=ui.Controls.OfType<Label>().Single(x=>x.Text.StartsWith("ОЗУ "));
        Must(cpu.Visible && ram.Visible && cpu.Right<=ram.Left && ram.Right<bug.Left);
        Must(cpu.Top==bug.Top && ram.Top==bug.Top && bug.Bottom<=ui.Height);
        Must(list.Bottom<add.Top && add.Bottom<cpu.Top && list.Height>=list.Controls[0].Height);
        Must(TextRenderer.MeasureText("ЦП 100 %",cpu.Font).Width<=cpu.Width);
        Must(TextRenderer.MeasureText("ОЗУ 127,9 из 128 ГБ",ram.Font).Width<=ram.Width);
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
                g.SetClip(ui.ClientRectangle);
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
    // Optional local reference. Render only the RuStore client area into an invisible
    // test form. The test does not run the store, write an image or accept real terms.
    static void CompactWelcomeCheck(Bitmap source,int sourceShift) {
        foreach(int shift in new[]{-110,-111}) using(var frame=new Bitmap(360,689)) {
            using(var g=Graphics.FromImage(frame)) g.DrawImageUnscaled(source,0,shift-sourceShift);
            var match=Desktop.IdentifyStore(frame,false);
            Must(match.Kind==1 && match.Y==shift);
            Must(!match.Same(new Desktop.StoreFrame("welcome",1,shift==-111?-110:-111)));
            foreach(int y in new[]{540,724,788}) {
                var pixel=frame.GetPixel(180,y+shift);
                frame.SetPixel(180,y+shift,Color.FromArgb(pixel.ToArgb()^1));
                Must(Desktop.IdentifyStore(frame,false).Kind==0);
                frame.SetPixel(180,y+shift,pixel);
            }
        }
        Console.WriteLine("OK: both 689px offsets, single-bit changes rejected");
    }
    sealed class SheetWindow : Panel {
        internal int down,up,clicks;
        protected override void WndProc(ref Message m) {
            if(m.Msg==0x100 && (int)m.WParam==27) down++;
            if(m.Msg==0x101 && (int)m.WParam==27) up++;
            if(m.Msg==513 || m.Msg==514) clicks++;
            base.WndProc(ref m);
        }
    }
    static void AnalyticsCheck(StoreVersion version) {
        string path=Environment.GetEnvironmentVariable("SR_ANALYTICS_IMAGE");
        if(String.IsNullOrEmpty(path)) return;
        int x=int.Parse(Environment.GetEnvironmentVariable("SR_ANALYTICS_X")??"0");
        int y=int.Parse(Environment.GetEnvironmentVariable("SR_ANALYTICS_Y")??"0");
        using(var source=new Bitmap(path))
        using(var card=source.Clone(new Rectangle(x,y,360,800),System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        using(var host=new Desktop.StoreHost())
        using(var child=new SheetWindow {Size=card.Size,BackgroundImage=card,BackgroundImageLayout=ImageLayout.None})
        using(var owner=System.Diagnostics.Process.GetCurrentProcess())
        using(var batch=new Desktop(true))
        using(var op=new Desktop.StoreOperation(Desktop.StoreStart(),version.Code,version.Name)) {
            var priv=BindingFlags.Instance|BindingFlags.NonPublic;
            host.Surface.Controls.Add(child);
            host.Show();
            Application.DoEvents();
            var frame=Desktop.IdentifyStore(card,false);
            var stable=new Desktop.StoreStability();
            Must(frame.Kind==6 && !stable.Observe(frame,true) && stable.Observe(frame,true));
            var back=typeof(Desktop).GetMethod("DismissAnalytics",priv);
            var args=new object[]{owner,child.Handle,op};
            typeof(Desktop).GetField("hostHandle",priv).SetValue(batch,host.Surface.Handle);
            Must(!(bool)back.Invoke(batch,args));
            batch.Opacity=0;
            batch.StartBatch(version);
            Must((bool)back.Invoke(batch,args));
            Application.DoEvents();
            Must(child.down==1 && child.up==1 && child.clicks==0);
            card.SetPixel(180,754,Color.Red);
            child.Refresh();
            Must(Desktop.IdentifyStore(card,false).Kind!=6 && !(bool)back.Invoke(batch,args));
            Application.DoEvents();
            Must(child.down==1 && child.up==1 && child.clicks==0);
        }
        Console.WriteLine("OK: analytics sheet, only Back, changed image rejected");
    }
    static void WelcomeCheck(StoreVersion version) {
        string path=Environment.GetEnvironmentVariable("SR_WELCOME_IMAGE");
        if(String.IsNullOrEmpty(path)) return;
        int x=int.Parse(Environment.GetEnvironmentVariable("SR_WELCOME_X")??"0");
        int y=int.Parse(Environment.GetEnvironmentVariable("SR_WELCOME_Y")??"0");
        int height=int.Parse(Environment.GetEnvironmentVariable("SR_WELCOME_HEIGHT")??"800");
        using(var source=new Bitmap(path))
        using(var card=source.Clone(new Rectangle(x,y,360,height),System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        using(var window=new Form {Opacity=0,ShowInTaskbar=false,FormBorderStyle=FormBorderStyle.None,
            ClientSize=new Size(360,height),BackgroundImageLayout=ImageLayout.None,BackgroundImage=card})
        using(var owner=System.Diagnostics.Process.GetCurrentProcess())
        using(var batch=new Desktop(true)) {
            var press=typeof(Desktop).GetMethod("ContinueWelcome",BindingFlags.Instance|BindingFlags.NonPublic);
            int clicks=0;
            int expectedY=0;
            window.MouseDown+=delegate(object sender,MouseEventArgs e){Must(e.X==180 && e.Y==expectedY);clicks++;};
            window.Show();
            Application.DoEvents();
            var match=Desktop.IdentifyStore(card,false);
            int expectedShift=int.Parse(Environment.GetEnvironmentVariable("SR_WELCOME_SHIFT")??"0");
            Must(match.Kind==1 && (height==800?match.Y==expectedShift:match.Y==-110 || match.Y==-111));
            expectedY=724+match.Y;
            CompactWelcomeCheck(card,match.Y);
            var input=new object[]{owner,window.Handle,match};
            Must(!(bool)press.Invoke(batch,input));
            batch.Opacity=0;
            batch.StartBatch(version);
            int manualKind=0;
            batch.ManualGuidance(match,false,ref manualKind);
            Must(manualKind==0);
            batch.ManualGuidance(match,true,ref manualKind);
            var stage=typeof(Desktop).GetField("status",BindingFlags.Instance|BindingFlags.NonPublic);
            Must(manualKind==1 && ((string)stage.GetValue(batch)).Contains("Продолжить"));
            batch.ManualGuidance(new Desktop.StoreFrame("unrecognized"),false,ref manualKind);
            Application.DoEvents();
            Must(manualKind==0 && !((string)stage.GetValue(batch)).Contains("Продолжить") && clicks==0);
            Must(!(bool)press.Invoke(batch,new object[]{owner,IntPtr.Zero,match}));
            Must((bool)press.Invoke(batch,input));
            Application.DoEvents();
            Must(clicks==1 && window.Opacity==0);
            card.SetPixel(25,height==800?695:585,Color.Red);
            window.Refresh();
            Must(!(bool)press.Invoke(batch,input));
            Application.DoEvents();
            Must(clicks==1);
        }
        Console.WriteLine("OK: hidden welcome, approval required, click at Continue, unknown screen rejected");
    }
    // Optional user-provided screenshots. Test both the actual compact window
    // and the same complete, bottom-aligned welcome on a taller surface.
    static void GuestStoreChecks(StoreVersion version) {
        string welcome=Environment.GetEnvironmentVariable("SR_GUEST_WELCOME");
        string card=Environment.GetEnvironmentVariable("SR_GUEST_CARD");
        if(String.IsNullOrEmpty(welcome) || String.IsNullOrEmpty(card)) return;
        using(var first=new Bitmap(welcome))
        using(var second=new Bitmap(card))
        using(var compact=first.Clone(new Rectangle(224,31,360,689),System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        using(var listing=second.Clone(new Rectangle(224,31,360,689),System.Drawing.Imaging.PixelFormat.Format32bppArgb)) {
            CompactWelcomeCheck(compact,-110);
            using(var host=new Desktop.StoreHost())
            using(var owner=System.Diagnostics.Process.GetCurrentProcess())
            using(var batch=new Desktop(true))
            using(var child=new Panel {Size=listing.Size,BackgroundImageLayout=ImageLayout.None}) {
                host.ClientSize=new Size(360,749);
                host.Surface.Controls.Add(child);
                host.Show();
                host.FitSurface();
                Application.DoEvents();
                var press=typeof(Desktop).GetMethod("SelectAction",BindingFlags.Instance|BindingFlags.NonPublic);
                batch.Opacity=0;
                batch.StartBatch(version);
                int clicks=0;
                child.MouseDown+=delegate(object sender,MouseEventArgs e){
                    Must(e.X==180 && e.Y==(clicks==0?614:205));
                    clicks++;
                };
                foreach(var image in new[]{compact,listing}) {
                    child.BackgroundImage=image;
                    child.Refresh();
                    var known=Desktop.IdentifyStore(image,false);
                    var input=new object[]{owner,child.Handle,known,180,clicks==0?724:205};
                    Must((bool)press.Invoke(batch,input));
                    Application.DoEvents();
                }
                Must(clicks==2);
            }
            foreach(int height in new[]{800,689}) {
                using(var frame=new Bitmap(360,height)) {
                    int offset=height==800?110:0;
                    using(var g=Graphics.FromImage(frame)) g.DrawImageUnscaled(compact,0,offset);
                    var match=Desktop.IdentifyStore(frame,false);
                    Console.WriteLine("Guest welcome {0}: {1}",height,match.Result);
                    Must(match.Kind==1 && 724+match.Y==614+offset);
                    foreach(int y in new[]{425,614,670}) {
                        var pixel=frame.GetPixel(180,y+offset);
                        frame.SetPixel(180,y+offset,Color.Magenta);
                        Must(Desktop.IdentifyStore(frame,false).Kind==0);
                        frame.SetPixel(180,y+offset,pixel);
                    }
                    using(var g=Graphics.FromImage(frame)) g.DrawImageUnscaled(listing,0,0);
                    Must(Desktop.IdentifyStore(frame,false).Kind==2);
                    frame.SetPixel(145,161,Color.Magenta);
                    Must(Desktop.IdentifyStore(frame,false).Kind==0);
                }
            }
        }
        Console.WriteLine("OK: Windows 10 welcome and card, altered logo/button/terms/publisher refused");
    }
    static void StoreScreenChecks(StoreVersion version) {
        Must(!Desktop.ManualDue(44999,0,false) && Desktop.ManualDue(45000,0,false));
        Must(!Desktop.ManualDue(45000,30000,false) && Desktop.ManualDue(75000,30000,false));
        Must(!Desktop.ManualDue(119999,0,true) && Desktop.ManualDue(120000,0,true));
        long lastAdvance=0;
        int high=0;
        Must(!Desktop.AdvanceDownload(8,1040,1000,ref high,ref lastAdvance));
        Must(Desktop.AdvanceDownload(9,1020,90000,ref high,ref lastAdvance));
        Must(!Desktop.ManualDue(120000,lastAdvance,true));
        Must(Desktop.AdvanceDownload(9,1040,180000,ref high,ref lastAdvance));
        foreach(int detail in new[]{0,40,1000,1020,1040,1101})
            Must(!Desktop.AdvanceDownload(9,detail,290000,ref high,ref lastAdvance));
        Must(high==40 && lastAdvance==180000 && !Desktop.ManualDue(299999,lastAdvance,true));
        Must(Desktop.ManualDue(300000,lastAdvance,true));
        Must(Desktop.AdvanceDownload(9,1100,470000,ref high,ref lastAdvance));
        Must(Desktop.StoreExpired(true,TimeSpan.FromMinutes(8)));
        Console.WriteLine("OK: progress extends idle timeout only, repeated values and stalls stop at deadline");
        using(var clipped=new Bitmap(360,750))
        using(var blank=new Bitmap(360,800))
        using(var prompt=new Bitmap(440,221)) {
            Must(Desktop.IdentifyStore(clipped,false).Result=="unexpected_size");
            Must(Desktop.IdentifyStore(blank,false).Result=="flat_samples");
            Must(Desktop.IdentifyStore(prompt,true).Kind==0);
            using(var g=Graphics.FromImage(blank)) {
                g.Clear(Color.FromArgb(0,119,255));
                g.FillRectangle(Brushes.White,20,650,320,48);
            }
            Must(Desktop.IdentifyStore(blank,false).Kind==0);
        }
        using(var host=new Desktop.StoreHost()) {
            host.Show();
            foreach(int height in new[]{800,750,700,600,480}) {
                host.ClientSize=new Size(360,height);
                Application.DoEvents();
                Must(host.Surface.Size==new Size(360,800) && host.Opacity==0);
            }
            host.ClientSize=new Size(360,749);
            host.FitSurface();
            Must(host.Surface.Size==new Size(360,689) && host.ClientSize==host.Surface.Size);
        }
        Console.WriteLine("OK: manual deadlines, unknown/flat/false welcome refused, short store host");
        // Optional local reference. Read just the 360x800 store client, never save it.
        string open=Environment.GetEnvironmentVariable("SR_STORE_OPEN_FIXTURE");
        if(!String.IsNullOrEmpty(open)) using(var src=new Bitmap(open))
        using(var client=src.Clone(src.Size==new Size(360,800)?new Rectangle(0,0,360,800):
                new Rectangle(573,17,360,800),System.Drawing.Imaging.PixelFormat.Format32bppArgb)) {
            Must(Desktop.IdentifyStore(client,false).Result=="already_open");
            client.SetPixel(150,205,Color.Magenta);
            Must(Desktop.IdentifyStore(client,false).Kind==0);
            Console.WriteLine("OK: Open with unrelated download actions, modified Open");
        }
        string folder=Environment.GetEnvironmentVariable("SR_STORE_FIXTURES");
        if(String.IsNullOrEmpty(folder)) return;
        using(var card=new Bitmap(Path.Combine(folder,"card.png")))
        using(var prompt=new Bitmap(Path.Combine(folder,"prompt.png")))
        using(var download=new Bitmap(Path.Combine(folder,"download.png")))
        using(var owner=System.Diagnostics.Process.GetCurrentProcess())
        using(var batch=new Desktop(true))
        using(var host=new Desktop.StoreHost())
        using(var child=new Panel {Size=new Size(360,800),BackgroundImageLayout=ImageLayout.None}) {
            Must(Desktop.IdentifyStore(card,false).Kind==2);
            using(var duplicate=new Bitmap(card)) {
                using(var g=Graphics.FromImage(duplicate))
                using(var strip=card.Clone(new Rectangle(0,180,360,48),card.PixelFormat))
                    g.DrawImageUnscaled(strip,0,420);
                Must(Desktop.IdentifyStore(duplicate,false).Result=="ambiguous_card");
            }
            Must(Desktop.IdentifyStore(download,false).Kind==0);
            Must(Desktop.IdentifyStore(prompt,true).Kind==4);
            prompt.SetPixel(100,100,Color.Magenta);
            Must(Desktop.IdentifyStore(prompt,true).Kind==0);
            host.ClientSize=new Size(360,700);
            host.Surface.Controls.Add(child);
            host.Show();
            Application.DoEvents();
            var press=typeof(Desktop).GetMethod("SelectAction",BindingFlags.Instance|BindingFlags.NonPublic);
            int clicks=0,y=0;
            child.MouseDown+=delegate(object sender,MouseEventArgs e){Must(e.X==180 && e.Y==y);clicks++;};
            foreach(int dy in new[]{0,-50,28}) using(var shifted=new Bitmap(360,800)) {
                using(var g=Graphics.FromImage(shifted)) g.DrawImageUnscaled(card,0,dy);
                var match=Desktop.IdentifyStore(shifted,false);
                Must(match.Kind==2 && match.Y==dy);
                Must(!match.Same(new Desktop.StoreFrame("card",2,dy+1)));
                child.BackgroundImage=shifted;
                child.Refresh();
                var input=new object[]{owner,child.Handle,match,180,205};
                y=205+dy;
                if(dy==0) {
                    Must(!(bool)press.Invoke(batch,input));
                    batch.Opacity=0;
                    batch.StartBatch(version);
                }
                int before=clicks;
                Must((bool)press.Invoke(batch,input));
                Application.DoEvents();
                Must(clicks==before+1);
                // A changed publisher or button must invalidate the original match.
                foreach(int row in new[]{161,205}) {
                    var saved=shifted.GetPixel(150,row+dy);
                    shifted.SetPixel(150,row+dy,Color.Magenta);
                    child.Refresh();
                    Must(Desktop.IdentifyStore(shifted,false).Kind==0);
                    Must(!(bool)press.Invoke(batch,input));
                    shifted.SetPixel(150,row+dy,saved);
                }
                Application.DoEvents();
                Must(clicks==before+1);
                child.BackgroundImage=null;
            }
        }
        Console.WriteLine("OK: verified store card, shifted click, prompt and negative tests");
    }
    static void StoreChecks(string root) {
        string html="<link rel=\"canonical\" href=\"https://www.rustore.ru/catalog/app/ru.yandex.smartreserve\"/>"+
            "<span itemProp=\"softwareVersion\">2.20.0</span>\"app\":{\"appId\":2063712358,"+
            "\"appStatus\":\"PUBLISHED\",\"versionName\":\"2.20.0\",\"appType\":\"MAIN\",\"verCode\":2000077,\"privacyDataCategories\":[]}";
        var version=StoreVersion.Parse(html);
        Must(version.Code==2000077 && version.Name=="2.20.0");
        var splash=new Desktop.StoreFrame("card_mismatch");
        splash.Surface="splash";
        var late=new Desktop.StoreStability();
        var unknown=new Desktop.StoreFrame("unrecognized");
        var probe=new Desktop.StoreStability();
        Must(!unknown.Inspect(false) && unknown.Inspect(true));
        Must(!probe.Observe(unknown,true));
        unknown.Surface="changed";
        Must(!probe.Observe(unknown,true) && probe.Observe(unknown,true));
        Must(!new Desktop.StoreFrame("already_open",5).Inspect(true));
        Must(!new Desktop.StoreFrame("capture_failed").Inspect(true));
        Must(!late.Observe(splash) && late.Observe(splash) && splash.UnknownWelcome);
        Must(Desktop.AwaitWelcome(true,0) && !Desktop.AwaitWelcome(false,0));
        Must(!late.Observe(new Desktop.StoreFrame("flat_samples")));
        var known=new Desktop.StoreFrame("welcome",1);
        Must(!late.Observe(known) && late.Observe(known));
        foreach(int step in new[]{-1,2,3,4,5,6,7,8,9,10,11,12})
            Must(!Desktop.AwaitWelcome(true,step));
        var stable=new Desktop.StoreStability();
        var frame=new Desktop.StoreFrame("card",2);
        frame.Surface="loading";
        Must(!stable.Observe(frame) && !stable.Observe(frame) && !stable.Observe(frame));
        frame.Surface="loaded";
        Must(!stable.Observe(frame) && !stable.Observe(frame) && !stable.Observe(frame) && stable.Observe(frame));
        Must(!stable.Observe(new Desktop.StoreFrame("card",2,10)));
        var start=Desktop.StoreStart();
        using(var operation=new Desktop.StoreOperation(start,version.Code,version.Name))
        using(var map=System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(start.EnvironmentVariables["SR_STORE_OPERATION"]))
        using(var view=map.CreateViewAccessor(0,128))
        using(var gate=System.Threading.Semaphore.OpenExisting(start.EnvironmentVariables["SR_STORE_OPERATION"]+".write")) {
            operation.Bind(101);
            Must(view.ReadInt32(0)==101 && view.ReadInt32(12)==version.Code);
            Must(start.EnvironmentVariables["SR_STORE_PROFILE"]==Trial110.Profile);
            operation.Automatic(true);
            Must(view.ReadInt32(20)==1);
            operation.Automatic(false);
            Must(view.ReadInt32(20)==0);
            view.Write(4,102);
            Must(gate.WaitOne(0) && !operation.CancelBeforeWrite());
            view.Write(16,version.Code);
            byte[] name=System.Text.Encoding.Unicode.GetBytes(version.Name);
            view.WriteArray(64,name,0,name.Length);
            foreach(int state in new[]{0,1,3,4,5,2}) {
                view.Write(8,state);
                Must(operation.Verified(version.Code,version.Name)==(state==2));
                Must(!operation.Verified(version.Code+1,version.Name) && !operation.Verified(version.Code,"2.0"));
            }
        }
        Must(Desktop.StoreAutomation.Detail(0,0)=="no_snapshot");
        Must(Desktop.StoreAutomation.Detail(0,37)=="no_download_group");
        Must(Desktop.StoreAutomation.Detail(0,32)=="no_provider");
        Must(Desktop.StoreAutomation.Detail(-1,5)=="welcome_shape");
        Must(Desktop.StoreAutomation.Detail(-1,11)=="publish");
        Must(Desktop.StoreAutomation.Detail(5,25)=="link=matched original=yes expired=no");
        Must(Desktop.StoreAutomation.Detail(5,21)=="link=matched original=no expired=yes");
        Must(Desktop.StoreAutomation.Detail(5,28)=="link=waiting original=yes expired=yes");
        Must(Desktop.StoreAutomation.Detail(-1,26)=="link=closed original=yes expired=no");
        Must(Desktop.StoreAutomation.Detail(-1,21)=="link=matched original=no expired=yes");
        Must(Desktop.StoreAutomation.Detail(5,31)=="unknown");
        foreach(int phase in new[]{2,4,6,10,12}) {
            using(var ui=new Desktop.StoreOperation(start,0,null))
            using(var map=System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(start.EnvironmentVariables["SR_STORE_OPERATION"]))
            using(var memory=map.CreateViewAccessor(0,148)) {
                ui.Bind(101);
                ui.Arm(new IntPtr(42));
                Must(memory.ReadInt64(136)==42 && memory.ReadInt32(124)==1);
                memory.Write(144,25);
                Must(ui.UiaDetail==25 && ui.Phase==0 && ui.Node==0);
                memory.Write(120,phase); memory.Write(128,123L);
                Must(!ui.Permit(phase,124) && !ui.Permit(phase+1,123));
                Must(ui.Permit(phase,123) && !ui.Permit(phase,123));
                ui.Revoke();
                ui.Arm(new IntPtr(43));
                Must(memory.ReadInt32(124)==-1 && memory.ReadInt64(136)==42 && !ui.Permit(phase,123));
            }
        }
        using(var cancelled=new Desktop.StoreOperation(start,0,null))
        using(var writer=System.Threading.Semaphore.OpenExisting(start.EnvironmentVariables["SR_STORE_OPERATION"]+".write")) {
            Must(cancelled.CancelBeforeWrite() && cancelled.CancelBeforeWrite() && !writer.WaitOne(0));
        }
        // Model a helper reaching its write boundary between two polls of RunStore.
        using(var cancel=new System.Threading.CancellationTokenSource())
        using(var op=new Desktop.StoreOperation(start,version.Code,version.Name))
        using(var writer=System.Threading.Semaphore.OpenExisting(start.EnvironmentVariables["SR_STORE_OPERATION"]+".write"))
        using(var registration=op.WatchCancellation(cancel.Token)) {
            op.Automatic(true);
            cancel.Cancel();
            if(writer.WaitOne(0)) throw new Exception("helper can start writing after cancellation");
            Must(op.CancelBeforeWrite());
        }
        using(var cancel=new System.Threading.CancellationTokenSource())
        using(var op=new Desktop.StoreOperation(start,version.Code,version.Name))
        using(var writer=System.Threading.Semaphore.OpenExisting(start.EnvironmentVariables["SR_STORE_OPERATION"]+".write"))
        using(var registration=op.WatchCancellation(cancel.Token)) {
            Must(writer.WaitOne(0));
            cancel.Cancel();
            Must(!op.CancelBeforeWrite());
        }
        using(var op=new Desktop.StoreOperation(start,version.Code,version.Name))
        using(var writer=System.Threading.Semaphore.OpenExisting(start.EnvironmentVariables["SR_STORE_OPERATION"]+".write"))
        using(var registration=op.WatchCancellation(new System.Threading.CancellationToken(true))) {
            Must(!writer.WaitOne(0) && op.CancelBeforeWrite());
        }
        Console.WriteLine("OK: operation binding, manual handoff, cancellation before and during commit, result and version");
        AnalyticsCheck(version);
        WelcomeCheck(version);
        GuestStoreChecks(version);
        StoreScreenChecks(version);
        foreach(string bad in new[]{null,html+html,html.Replace("2000077","9999999999"),html.Replace("PUBLISHED","DRAFT"),html.Replace("2063712358","1"),
            html.Replace("2000077,","2000077,\"verCode\":1,"),html.Replace(">2.20.0<",">2.0.0<")})
            Reject(()=>StoreVersion.Parse(bad));
        var items=new System.Collections.Generic.List<Restaurant>();
        for(int i=0;i<6;i++) {
            var item=new Restaurant(Guid.NewGuid().ToString("N"),"Test "+i);
            items.Add(item);
            if(i==5) continue;
            string dir=Path.Combine(ProfileBook.Folder(root,item.Id),"Win.apk");
            string lib=Path.Combine(dir,"library");
            Directory.CreateDirectory(lib);
            string apk=Path.Combine(lib,"test.apk");
            File.WriteAllText(apk,"test");
            File.WriteAllText(Path.ChangeExtension(apk,"package"),"ru.yandex.smartreserve");
            File.WriteAllText(Path.Combine(dir,"installer-of-record.properties"),"ru.yandex.smartreserve=ru.vk.store");
            File.WriteAllText(Path.Combine(dir,"installed_apps.json"),
                "{\"schema\":2,\"apps\":[{\"package\":\"ru.yandex.smartreserve\",\"state\":\"installed\","+
                "\"versionCode\":"+(2000075+i)+",\"versionName\":\"2.20.0\",\"apkPath\":\""+
                (i==4?"wrong":apk.Replace("\\","\\\\"))+"\"}]}");
            if(i<4) Must(version.Matches(StoreVersion.Read(dir))==(i==2));
        }
        string incomplete=Path.Combine(ProfileBook.Folder(root,items[5].Id),"Win.apk");
        Directory.CreateDirectory(incomplete);
        File.WriteAllText(Path.Combine(incomplete,"installer-of-record.properties"),"ru.yandex.smartreserve=ru.vk.store");
        Must(!Desktop.Ready(incomplete));
        File.WriteAllText(Path.Combine(incomplete,"installer-of-record.properties"),"ru.yandex.smartreserve=ru.vk.store\nru.yandex.smartreserve=other");
        Must(!Desktop.Ready(incomplete));
        var failed=new System.Collections.Generic.List<string>();
        var targets=Profiles.Outdated(items,version,failed);
        Must(targets.SequenceEqual(items.Take(2)) && failed.SequenceEqual(new[]{"Test 4"}));
        string initial=Trial110.Selected;
        var trace=new System.Collections.Generic.List<string>();
        failed.Clear();
        var completed=System.Threading.Tasks.Task.FromResult(true);
        Profiles.RunQueue(items[1],items.Take(3).ToList(),failed,()=>false,item=>{
            trace.Add(item.Name);
            Trial110.Selected=item.Id;
            if(item==items[0]) throw new IOException();
            return completed;
        },item=>{
            Must(Trial110.Selected==items[1].Id);
            trace.Add("resume "+item.Name);
            return completed;
        },()=>{
            Must(Trial110.Selected==items[1].Id);
            trace.Add("active");
            return completed;
        }).GetAwaiter().GetResult();
        Must(trace.SequenceEqual(new[]{"Test 1","active","Test 0","resume Test 0","Test 2","resume Test 2"}));
        Must(failed.SequenceEqual(new[]{"Test 0"}) && Trial110.Selected==items[1].Id);
        trace.Clear(); failed.Clear();
        Profiles.RunQueue(items[0],targets,failed,()=>trace.Count==1,item=>{
            trace.Add(item.Name);
            return completed;
        },item=>{throw new Exception("cancelled profile was touched");}).GetAwaiter().GetResult();
        Must(trace.SequenceEqual(new[]{"Test 0"}) && failed.SequenceEqual(new[]{"Test 1"}));
        trace.Clear(); failed.Clear();
        using(var batch=new Desktop(true)) {
            batch.Opacity=0;
            batch.StartBatch(version);
            Profiles.RunQueue(items[1],targets,failed,()=>batch.Cancelled,item=>{
                trace.Add(item.Name);
                batch.Close();
                throw new OperationCanceledException();
            },item=>{throw new Exception("unexpected background restart");},()=>{
                Must(Trial110.Selected==items[1].Id);
                trace.Add("active");
                return completed;
            }).GetAwaiter().GetResult();
            Must(trace.SequenceEqual(new[]{"Test 1","active"}) && failed.SequenceEqual(new[]{"Test 1","Test 0"}));
        }
        Trial110.Selected=initial;
        Console.WriteLine("OK: active profile first, receiver restart after failure, continuation and cancellation");
        foreach(float scale in new[]{1f,1.25f,1.5f,2f})
        foreach(bool asking in new[]{true,false}) using(var f=new Desktop(true)) {
            typeof(Desktop).GetField("scale",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(f,scale);
            f.ClientSize=new Size((int)(560*scale),(int)(396*scale));
            f.Opacity=0;
            if(asking) {
                f.Offer(version,2);
                f.Show();
                Must(f.Controls.Count==3 && f.Controls[1].Text=="Обновить все");
                var terms=f.Controls.OfType<LinkLabel>().Single();
                Must(terms.Text=="Нажимая «Обновить все», вы принимаете правила RuStore.");
                Must(terms.LinkArea.Length=="правила RuStore".Length && terms.Top>f.Controls[1].Bottom);
                Must(f.ClientRectangle.Contains(terms.Bounds));
                Must(!(bool)typeof(Desktop).GetField("approved",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(f));
                using(var single=new Desktop(true)) {
                    single.Offer(version,1);
                    Must(single.Controls.OfType<LinkLabel>().Single().Text=="Нажимая «Обновить», вы принимаете правила RuStore.");
                }
                Must(f.CancelButton.DialogResult==DialogResult.Cancel);
            } else {
                f.StartBatch(version);
                Must(f.ClientSize==new Size((int)(460*scale),(int)(210*scale)));
                f.Step("Веранда",1,5);
                var flags=BindingFlags.Instance|BindingFlags.NonPublic;
                Must((bool)typeof(Desktop).GetField("approved",flags).GetValue(f));
                Must((string)typeof(Desktop).GetField("updateProfile",flags).GetValue(f)=="Веранда");
                Must((string)typeof(Desktop).GetField("updateStep",flags).GetValue(f)=="1/5");
                typeof(Desktop).GetMethod("Stage",flags).Invoke(f,new object[]{"Проверяем компоненты…","",60});
            }
            using(var image=new Bitmap(f.Width,f.Height)) {
                f.DrawToBitmap(image,f.ClientRectangle);
                if(!asking) {
                    int y=(int)(142*scale);
                    Must(image.GetPixel((int)(245*scale),y).B<130);
                    Must(image.GetPixel((int)(290*scale),y).B>170);
                }
                if(scale==1 && Environment.GetEnvironmentVariable("SR_PREVIEW_STORE")=="1")
                    image.Save(Path.Combine("..",asking?"store-offer.png":"store-progress.png"),System.Drawing.Imaging.ImageFormat.Png);
            }
            if(!asking) {
                var name=new string('Ш',32);
                f.Step(name,2,5);
                using(var image=new Bitmap(f.Width,f.Height)) {
                    f.DrawToBitmap(image,f.ClientRectangle);
                    if(scale==1 && Environment.GetEnvironmentVariable("SR_PREVIEW_STORE")=="1")
                        image.Save(Path.Combine("..","store-long.png"),System.Drawing.Imaging.ImageFormat.Png);
                }
                var mouse=typeof(Desktop).GetMethod("OnMouseDown",BindingFlags.Instance|BindingFlags.NonPublic);
                mouse.Invoke(f,new object[]{new MouseEventArgs(MouseButtons.Left,1,(int)(437*scale),(int)(23*scale),0)});
                Must(f.Cancelled && !f.IsDisposed);
                typeof(Desktop).GetField("committing",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(f,true);
                if(Environment.GetEnvironmentVariable("SR_PREVIEW_STORE")=="1" && (scale==1 || scale==2))
                    using(var image=new Bitmap(f.Width,f.Height)) {
                        f.DrawToBitmap(image,f.ClientRectangle);
                        image.Save(Path.Combine("..","store-cancel-"+(int)(scale*100)+".png"),System.Drawing.Imaging.ImageFormat.Png);
                    }
            }
        }
        Console.WriteLine("OK: store versions, 2 outdated, equal, newer, invalid and empty profiles, offer, cancellation and progress 100-200%");
    }
    static System.Diagnostics.ProcessStartInfo LabProcess(string arg) {
        return new System.Diagnostics.ProcessStartInfo(Application.ExecutablePath,arg) {
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.CurrentDirectory
        };
    }
    static void MemoryProtection(string root) {
        const ulong mb=1UL<<20,total=4096*mb;
        Must(Profiles.MemoryGuard.Threshold(total)==384*mb);
        Must(Profiles.MemoryGuard.Threshold(8192*mb)==8192*mb/20);
        Must(Profiles.MemoryGuard.Threshold(65536*mb)==1024*mb);
        Must(!Profiles.CanResume(0,0,2) && !Profiles.CanResume(total,total,2));
        Must(!Profiles.CanResume(total,total-700*mb,2));
        Must(Profiles.CanResume(total,total-800*mb,2) && !Profiles.CanResume(total,total-800*mb,5));
        var retry=new Profiles.ReceiverRetry();
        Must(!retry.Due(0,true,false) && retry.Waiting && !retry.Due(4999,true,false));
        Must(retry.Due(5000,true,false) && !retry.Due(6000,true,false));
        Must(retry.Due(26000,true,false) && !retry.Due(27000,true,false));
        Must(retry.Due(87000,true,false) && retry.Exhausted && !retry.Due(300000,true,false));
        retry.Reconnected();
        Must(!retry.Exhausted && !retry.Due(300000,true,false));
        Must(!retry.Due(301000,false,true) && !retry.Due(361000,false,true) && !retry.Exhausted);
        Must(!retry.Due(362000,true,false) && retry.Due(367000,true,false));
        // A Windows network hint and a brief login must not erase the backoff.
        retry.Reconnected();
        Must(!retry.Due(368000,false,true) && !retry.Due(427999,false,true));
        Must(!retry.Due(428000,true,false) && !retry.Due(447999,true,false));
        Must(retry.Due(448000,true,false));
        Must(!retry.Due(449000,false,true) && !retry.Due(509000,false,true));
        Must(!retry.Due(510000,true,false) && retry.Due(515000,true,false));
        var guard=new Profiles.MemoryGuard();
        ulong low=total-384*mb;
        Must(!guard.Observe(0,total,low) && guard.Pending);
        Must(!guard.Observe(100,total,low) && !guard.Observe(1000,total,low));
        Must(!guard.Observe(2000,total,low-1) && !guard.Pending);
        Must(!guard.Observe(3000,total,low) && !guard.Observe(4000,0,0) && !guard.Pending);
        Must(!guard.Observe(5000,total,low) && !guard.Observe(6000,total,low));
        Must(!guard.Observe(15000,total,low) && !guard.Observe(16000,total,low));
        Must(guard.Observe(17000,total,low));
        guard.Reset();
        Must(!guard.Pending && !guard.Observe(18000,total,total+1));
        var data=new ProfileBook(root,4096,4);
        var current=data.Find("main");
        var second=data.Add("B");
        var third=data.Add("C");
        data.Configure(true,true,3,37);
        var info=LabProcess("last-event");
        info.RedirectStandardInput=true;
        using(var active=new Push110(info,current,false,data))
        using(var first=new Push110(info,second,true,data))
        using(var other=new Push110(info,third,true,data)) {
            try {
                var priv=BindingFlags.Instance|BindingFlags.NonPublic;
                var shared=BindingFlags.Static|BindingFlags.NonPublic;
                var icon=typeof(Push110).GetField("icon",priv);
                var tray=(NotifyIcon)icon.GetValue(active);
                Must(tray.Visible && !((NotifyIcon)icon.GetValue(first)).Visible && !((NotifyIcon)icon.GetValue(other)).Visible);
                var menu=tray.ContextMenuStrip;
                Restaurant selected=null;
                active.OnSelect=entry=>selected=entry;
                for(int pass=0;pass<2;pass++) {
                    typeof(ContextMenuStrip).GetMethod("OnOpening",priv).Invoke(menu,new object[]{new System.ComponentModel.CancelEventArgs()});
                    var items=((ToolStripMenuItem)menu.Items[1]).DropDownItems;
                    Must(items.Count==3 && ((ToolStripMenuItem)items[0]).Checked);
                    items[2].PerformClick();
                    Must(selected==third);
                    selected=null;
                }
                int opened=0;
                first.OnOpen=delegate {opened++;};
                var slot=(System.Threading.Mutex)typeof(Push110).GetField("bannerSlot",priv).GetValue(first);
                Must(slot.WaitOne(0));
                typeof(Push110).GetField("ownsBanner",priv).SetValue(first,true);
                typeof(Push110).GetField("showing",shared).SetValue(null,first);
                typeof(NotifyIcon).GetMethod("OnBalloonTipClicked",priv).Invoke(tray,null);
                Must(opened==1 && typeof(Push110).GetField("showing",shared).GetValue(null)==null);
                Console.WriteLine("OK: one visible tray for three profiles, click routed to background restaurant");
                Must(Profiles.ReleaseMemory(data,new[]{first,active,other}));
                Must(first.Child.WaitForExit(4000) && other.Child.WaitForExit(4000));
                Must(!active.Child.HasExited && !data.Monitor);
                var saved=new ProfileBook(root);
                Must(!saved.Monitor && saved.WindowsAlerts && saved.Volume==37 && saved.LimitGB==3);
                Must(saved.Items.Count==3 && saved.Current==current.Id);
            } finally {
                active.Child.StandardInput.Close();
                first.RequestStop(); other.RequestStop();
                Must(active.Child.WaitForExit(4000) && first.WaitForStop() && other.WaitForStop());
            }
        }
        data.Configure(true,true,3,37);
        Must(new ProfileBook(root).Monitor);
        using(File.Open(Path.Combine(root,"settings.v2"),FileMode.Open,FileAccess.Read,FileShare.None))
            Must(!data.DisableForLowMemory() && !data.Monitor);
        Must(new ProfileBook(root).Monitor);
        Console.WriteLine("OK: sustained memory pressure, recovery, two receivers stopped, active process retained, persistence and locked settings");
    }
    static void ReceiverReconnect(ProfileBook book,Restaurant item,Restaurant other) {
        var flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var tick=typeof(Push110).GetMethod("Tick",flags);
        var read=typeof(Push110).GetMethod("Read",flags);
        var stopping=typeof(Push110).GetField("stopping",flags);
        var info=LabProcess("receiver-events");
        info.RedirectStandardInput=true;
        foreach(string mode in new[]{"recover","offline","NO_REGISTRATION","BLOCKED","CHANNEL_OFF"})
        using(var receiver=new Push110(info,item,true,book)) {
            try {
                Action<string> send=delegate(string key) {
                    int before=(int)read.Invoke(receiver,new object[]{"READY"});
                    receiver.Child.StandardInput.WriteLine(key);
                    receiver.Child.StandardInput.Flush();
                    Must(System.Threading.SpinWait.SpinUntil(()=>
                        (int)read.Invoke(receiver,new object[]{"READY"})>before,3000));
                    tick.Invoke(receiver,new object[]{null,EventArgs.Empty});
                };
                if(mode=="recover") {
                    for(int i=0;i<5;i++) {
                        send("CONNECTED");
                        Must(!receiver.Connected && receiver.Connection!="На связи");
                        send("LOGIN");
                        Must(receiver.Connected && receiver.Connection=="На связи");
                        send("FCM_NEW");
                        send("NEW");
                        send("FCM_CANCEL");
                        Must(item.Bookings==i+1 && other.Bookings==0);
                        send("DISCONNECTED");
                        Must(!receiver.Connected && receiver.Connection=="Нет связи");
                        if((long)stopping.GetValue(receiver)!=0)
                            throw new Exception("Recovered connections counted as consecutive failures");
                    }
                    send("LOGIN");
                    Must(receiver.Connected && !receiver.Child.HasExited);
                } else if(mode=="offline") {
                    for(int i=1;i<=4;i++) {
                        send("CONNECTED");
                        Must(!receiver.Connected);
                        send("LOGIN_ERROR");
                        send("DISCONNECTED");
                        Must(((long)stopping.GetValue(receiver)!=0)==(i==4));
                    }
                    Must(receiver.Child.WaitForExit(3000) && receiver.RetryReceiver);
                } else {
                    var faults=typeof(DesktopLog).GetField("faults",BindingFlags.Static|BindingFlags.NonPublic);
                    long before=(long)faults.GetValue(null);
                    send(mode);
                    Must(!receiver.RetryReceiver && receiver.Connection==
                        (mode=="NO_REGISTRATION"?"Откройте профиль":"Уведомления выключены"));
                    if(mode!="NO_REGISTRATION") Must(receiver.Child.WaitForExit(3000));
                    Must((long)faults.GetValue(null)==before);
                }
            } finally {
                receiver.RequestStop();
                Must(receiver.WaitForStop());
                item.Bookings=0;
            }
        }
        Console.WriteLine("OK: reconnect, consecutive failures, registration, permissions and isolated counts");
    }
    static void ReceiverAtStop(ProfileBook book,Restaurant item) {
        // Hold the log lock to stall the reader between LOGIN and FCM_NEW.
        // The producer exits normally with its last event already in the pipe.
        var gate=typeof(DesktopLog).GetField("gate",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
        var info=LabProcess("last-event");
        info.RedirectStandardInput=true;
        for(int round=1;round<=2;round++) using(var receiver=new Push110(info,item,true,book)) {
            System.Threading.Tasks.Task stopping;
            lock(gate) {
                stopping=Profiles.StopSession(receiver);
                Must(receiver.Child.WaitForExit(3000));
                System.Threading.SpinWait.SpinUntil(()=>{Application.DoEvents();return stopping.IsCompleted;},200);
            }
            Must(System.Threading.SpinWait.SpinUntil(()=>{Application.DoEvents();return stopping.IsCompleted;},4000));
            stopping.GetAwaiter().GetResult();
            if(item.Bookings!=round) throw new Exception("last notification lost at receiver stop");
            receiver.Collect();
            Must(item.Bookings==round);
        }
        item.Bookings=0;
        Console.WriteLine("OK: notification at receiver shutdown counted once across restart");
    }
    static void StoreLifetime() {
        // Real Windows job and processes. The worker writes only a fixture marker.
        foreach(bool crashWriter in new[]{false,true}) using(var progress=new Desktop(true)) {
            progress.Opacity=0;
            progress.StartBatch(new StoreVersion(2000077,"2.20.0"));
            var launch=LabProcess("store-commit");
            if(crashWriter) launch.EnvironmentVariables["SR_TEST_WRITER"]="exit";
            var run=typeof(Desktop).GetMethod("RunStore",BindingFlags.Instance|BindingFlags.NonPublic);
            var task=System.Threading.Tasks.Task.Run(delegate {
                try {
                    run.Invoke(progress,new object[]{launch,false,false});
                    throw new Exception("synthetic failed install accepted");
                } catch(TargetInvocationException error) {
                    if(!(error.InnerException is InvalidDataException)) throw;
                    return error.InnerException.Message;
                }
            });
            Must(System.Threading.SpinWait.SpinUntil(()=>File.Exists("writing") || task.IsCompleted,5000));
            progress.Close();
            Must(progress.Cancelled && !progress.IsDisposed);
            Must(task.Wait(8000));
            if(crashWriter) {
                Must(!File.Exists("flushed") && task.Result.StartsWith("Установщик завершился"));
            } else {
                if(!File.Exists("flushed")) throw new Exception("store exit interrupted an active writer");
                Must(task.Result.StartsWith("Ошибка установки"));
                File.Delete("flushed");
            }
            File.Delete("writing");
        }
        Console.WriteLine("OK: cancelled batch waits for writer after store exit");
        using(var unrelated=System.Diagnostics.Process.Start(LabProcess("store-wait"))) {
            try {
                foreach(bool crash in new[]{false,true}) {
                    var parentInfo=LabProcess("store-parent");
                    parentInfo.RedirectStandardOutput=true;
                    using(var parent=System.Diagnostics.Process.Start(parentInfo)) {
                        try {
                            var line=parent.StandardOutput.ReadLineAsync();
                            Must(line.Wait(5000));
                            var ids=line.Result.Split(' ');
                            using(var child=System.Diagnostics.Process.GetProcessById(int.Parse(ids[0])))
                            using(var worker=System.Diagnostics.Process.GetProcessById(int.Parse(ids[1]))) {
                                Must(!child.HasExited && !worker.HasExited);
                                if(crash) parent.Kill();
                                else File.WriteAllText("stop-test-job","stop");
                                Must(parent.WaitForExit(5000) && (crash || parent.ExitCode==0));
                                Must(child.WaitForExit(3000) && worker.WaitForExit(3000));
                                Must(!unrelated.HasExited);
                            }
                        } finally {
                            if(!parent.HasExited) parent.Kill();
                            if(File.Exists("stop-test-job")) File.Delete("stop-test-job");
                        }
                    }
                }
            } finally {
                if(!unrelated.HasExited) unrelated.Kill();
                Must(unrelated.WaitForExit(3000));
            }
        }
        Console.WriteLine("OK: store and worker exit on cancel and parent crash, unrelated process survives");
    }
    static void RepeatLaunch(string name) {
        using(var second=System.Diagnostics.Process.Start(Application.ExecutablePath,"activate "+name)) {
            var elapsed=System.Diagnostics.Stopwatch.StartNew();
            while(!second.HasExited && elapsed.ElapsedMilliseconds<5000) {
                Application.DoEvents();
                System.Threading.Thread.Sleep(10);
            }
            Must(second.HasExited && second.ExitCode==0);
            Application.DoEvents();
        }
    }
    [STAThread] static void Main(string[] args) {
        if(args.Length==1 && args[0]=="--preview") {
            ProfileBook.LongPaths();
            DeleteTest();
            return;
        }
        Application.ThreadException+=(sender,error)=>{Console.Error.WriteLine(error.Exception);Environment.Exit(1);};
        if(args[0]=="activate") {
            Environment.ExitCode=Desktop.InstanceWindow.ActivateExisting(args[1])?0:1;
            return;
        }
        if(args[0]=="repeat") {
            string name="SRTest"+Guid.NewGuid().ToString("N");
            using(var instanceMarker=new Desktop.InstanceWindow(name))
            using(var frame=new Form {ShowInTaskbar=false,Opacity=0})
            using(var dialog=new Form {ShowInTaskbar=false,Opacity=0}) {
                frame.Show();
                frame.WindowState=FormWindowState.Minimized;
                RepeatLaunch(name);
                Must(frame.WindowState==FormWindowState.Normal);
                frame.WindowState=FormWindowState.Maximized;
                frame.WindowState=FormWindowState.Minimized;
                RepeatLaunch(name);
                Must(frame.WindowState==FormWindowState.Maximized);
                frame.Enabled=false;
                dialog.Show(frame);
                dialog.WindowState=FormWindowState.Minimized;
                RepeatLaunch(name);
                Must(dialog.WindowState==FormWindowState.Normal);
            }
            Console.WriteLine("OK: second process restores normal, maximized and modal windows");
            return;
        }
        if(args[0]=="crash-zero" || args[0]=="crash-error") {
            Environment.ExitCode=args[0]=="crash-zero"?0:17;
            return;
        }
        if(args[0]=="interrupted") {
            DesktopLog.Start(Path.Combine(Environment.CurrentDirectory,"Sample"));
            DesktopLog.Event("synthetic crash checkpoint");
            DesktopLog.BeginSession();
            Environment.Exit(17);
        }
        if(args[0]=="reconnect") {
            // Expected LOGIN_ERROR faults must not affect the log expiry fixture.
            var profiles=new ProfileBook(Path.Combine(Environment.CurrentDirectory,"reconnect"),8192,4);
            profiles.Configure(false,true,0,100);
            ReceiverReconnect(profiles,profiles.Add("B"),profiles.Find("main"));
            return;
        }
        if(args[0]=="receiver-events") {
            string key;
            while((key=Console.ReadLine())!=null) {
                Console.Error.WriteLine("[W] SR110: "+key);
                Console.Error.WriteLine("[W] SR110: READY");
            }
            return;
        }
        if(args[0]=="last-event") {
            Console.In.ReadToEnd();
            Console.Error.WriteLine("[W] SR110: LOGIN");
            Console.Error.WriteLine("[W] SR110: FCM_NEW");
            return;
        }
        if(args[0]=="store-commit" || args[0]=="store-writer") {
            string key=Environment.GetEnvironmentVariable("SR_STORE_OPERATION");
            using(var map=System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(key))
            using(var view=map.CreateViewAccessor(0,148)) {
                if(args[0]=="store-commit") {
                    Must(System.Threading.SpinWait.SpinUntil(()=>view.ReadInt32(0)!=0,3000));
                    using(var child=System.Diagnostics.Process.Start(LabProcess("store-writer"))) {
                        Must(System.Threading.SpinWait.SpinUntil(()=>view.ReadInt32(124)==-1,5000));
                    }
                    return;
                }
                using(var parent=System.Diagnostics.Process.GetProcessById(view.ReadInt32(0)))
                using(var gate=System.Threading.Semaphore.OpenExisting(key+".write")) {
                    view.Write(4,System.Diagnostics.Process.GetCurrentProcess().Id);
                    Must(gate.WaitOne(0));
                    view.Write(8,1);
                    File.WriteAllText("writing","fixture");
                    Must(parent.WaitForExit(5000));
                    if(Environment.GetEnvironmentVariable("SR_TEST_WRITER")=="exit") return;
                    // Keep the simulated write open across at least two store polls.
                    System.Threading.Thread.Sleep(700);
                    File.WriteAllText("flushed","fixture");
                    view.Write(8,5);
                }
            }
            return;
        }
        if(args[0]=="store-wait") { System.Threading.Thread.Sleep(15000);return; }
        if(args[0]=="store-child") {
            Must(Environment.GetEnvironmentVariable("SR_LAB_CHECK")=="Проверка запуска");
            using(var worker=System.Diagnostics.Process.Start(LabProcess("store-wait"))) {
                File.WriteAllText("worker-temp",worker.Id.ToString());
                File.Move("worker-temp","worker-id");
                worker.WaitForExit(12000);
            }
            return;
        }
        if(args[0]=="store-parent") {
            var start=LabProcess("store-child");
            start.EnvironmentVariables["SR_LAB_CHECK"]="Проверка запуска";
            using(var job=StoreJob.Start(start)) {
                Must(System.Threading.SpinWait.SpinUntil(()=>File.Exists("worker-id") && new FileInfo("worker-id").Length>0,4000));
                Console.WriteLine(job.Child.Id+" "+File.ReadAllText("worker-id"));
                File.Delete("worker-id");
                Must(System.Threading.SpinWait.SpinUntil(()=>File.Exists("stop-test-job"),8000));
                typeof(Desktop).GetMethod("CloseOwn",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,
                    new object[]{job.Child,IntPtr.Zero});
                // The store may exit while a service remains in its job.
                job.Child.Kill();
                Must(job.Child.WaitForExit(3000));
                Must(job.StopBeforeManual(3000));
                job.Stop();
            }
            return;
        }
        if(args[0]=="events") {
            Console.Error.WriteLine("[W] SR110: UNTRUSTED_TEXT");
            foreach(var key in new[]{"FCM_NEW","NOTIFY","NEW","FCM_CANCEL","CANCEL","FCM_OTHER","FCM_NEW"})
                Console.Error.WriteLine("[W] SR110: "+key);
            return;
        }
        ProfileBook.LongPaths();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Application.EnableVisualStyles();
        string root=Path.Combine(Environment.CurrentDirectory,"Sample");
        typeof(Trial110).GetField("BaseHome",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,root);
        Desktop.CheckSystem();
        var book=new ProfileBook(root,8192,4);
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
        StoreLifetime();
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
        // The longest bundled class can exceed MAX_PATH only during staging.
        var stage=Path.Combine(root,"stage-"+Guid.NewGuid().ToString("N"));
        var deepFile=Path.Combine(stage,new string('x',263-stage.Length-10),"test.bin");
        Must(deepFile.Length==263);
        var io=Desktop.ComponentIO(deepFile);
        Directory.CreateDirectory(Path.GetDirectoryName(io));
        Trial110.Safe(Path.GetDirectoryName(io));
        using(var file=new FileStream(io,FileMode.CreateNew,FileAccess.Write,FileShare.None)) file.WriteByte(1);
        Must(Trial110.Hash(io)=="4BF5122F344554C53BDE2EBB8CD2B7E3D1600AD631C385A5D7CCE23C7785459A");
        File.Delete(Trial110.Safe(io));
        Must(!File.Exists(io));
        Console.WriteLine("OK: 263-character staged component write, hash and cleanup");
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
        Must(storeStart.EnvironmentVariables["WINAPK_SR_STORE"]=="1" &&
            live.EnvironmentVariables["WINAPK_SR_STORE"]==null && listener.EnvironmentVariables["WINAPK_SR_STORE"]==null);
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
        Must(a.Model=="Windows" && listener.EnvironmentVariables["SR_DESKTOP_MODEL"]==null &&
            storeStart.EnvironmentVariables["SR_DESKTOP_MODEL"]==null);
        Reject(()=>book.Add("Bad","A\tB"));
        Reject(()=>book.Add("Bad",new string('x',41)));
        Reject(()=>book.Add("Bad","Модель"));
        var b=book.Add("  На Покровке ","  Tablet Hall 2  ");
        Must(new ProfileBook(root).Find(b.Id).Model=="Tablet Hall 2");
        using(var launchForm=new Desktop(true)) {
            typeof(Desktop).GetField("app",BindingFlags.NonPublic|BindingFlags.Instance).SetValue(launchForm,"sample.apk");
            Trial110.Selected=b.Id;
            Must(launchForm.AppLaunch(b).EnvironmentVariables["SR_DESKTOP_MODEL"]=="Tablet Hall 2");
            Trial110.Selected=a.Id;
            Must(launchForm.AppLaunch(a).EnvironmentVariables["SR_DESKTOP_MODEL"]=="Windows");
        }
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
        Must(b.Model=="Tablet Hall 2");
        book.Rename(b,b.Name,"");
        Must(new ProfileBook(root).Find(b.Id).Model=="Windows");
        book.Rename(b,b.Name,"Tablet 2");
        Must(new ProfileBook(root).Find(b.Id).Model=="Tablet 2");
        Console.WriteLine("OK: profile model, reload, reset, launch isolation and validation");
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
        Must(!book.WindowsAlerts && book.Monitor && book.Volume==100 && book.LimitGB==0);
        ReceiverAtStop(book,b);
        string weak=Path.Combine(root,"weak");
        string warningRoot=Path.Combine(root,"warning");
        var crowded=new ProfileBook(warningRoot,8192,4);
        int warnings=0;
        Func<ProfileBook.AddChoice> decline=delegate { warnings++;return ProfileBook.AddChoice.Cancel; };
        for(int n=2;n<=5;n++) Must(crowded.Add("Table "+n,null,decline)!=null);
        Must(warnings==0 && crowded.Add("Table 6",null,decline)==null && warnings==1 && crowded.Items.Count==5);
        Must(crowded.Add("Table 6",null,()=>ProfileBook.AddChoice.Continue)!=null);
        Must(crowded.Add("Table 7",null,decline)==null && warnings==2);
        crowded.Configure(false,false,0,100);
        Must(crowded.Add("Table 7",null,decline)!=null && warnings==2);
        crowded.Configure(false,true,0,100);
        Reject(()=>crowded.Add("Table 7",null,decline));
        Must(warnings==2 && crowded.Add("Table 8",null,()=>ProfileBook.AddChoice.DoNotAsk)!=null);
        var reopened=new ProfileBook(warningRoot);
        Must(reopened.Monitor && reopened.Add("Table 9",null,decline)!=null && warnings==2);
        Console.WriteLine("OK: monitor warning from sixth profile, cancellation, repeat, disabled and remembered choice");
        Must(!new ProfileBook(weak,4096,8).Monitor && !new ProfileBook(weak,16384,2).Monitor);
        Must(!new ProfileBook(weak,0,8).Monitor);
        File.WriteAllText(Path.Combine(weak,"notifications.v1"),"11");
        var legacy=new ProfileBook(weak,4096,2);
        Must(legacy.Monitor && legacy.WindowsAlerts);
        legacy.Configure(false,false,4,0);
        var loaded=new ProfileBook(weak,16384,8);
        Must(!loaded.Monitor && !loaded.WindowsAlerts && loaded.Volume==0 && loaded.LimitGB==4);
        Reject(()=>loaded.Configure(true,true,5,20));
        Reject(()=>loaded.Configure(true,true,4,101));
        File.WriteAllText(Path.Combine(weak,"settings.v2"),"11:2:101");
        Reject(()=>new ProfileBook(weak));
        Must(Push110.Chime(0).Skip(44).All(x=>x==0));
        Must(Push110.Chime(50).Skip(44).Any(x=>x!=0));
        using(var budget=StoreJob.ProfileBudget(2))
        using(var worker=StoreJob.StartProfile(LabProcess("store-wait"),budget)) {
            try {
                bool inside;
                Must(IsProcessInJob(worker.Handle,budget,out inside) && inside);
                var data=new byte[144];
                Must(QueryInformationJobObject(budget,9,data,data.Length,IntPtr.Zero));
                Must((BitConverter.ToInt32(data,16)&512)!=0 && BitConverter.ToInt64(data,120)==(2L<<30));
            } finally {worker.Kill(); Must(worker.WaitForExit(3000));}
        }
        Must(StoreJob.ProfileBudget(0)==null);
        if(args[0]=="core") {
            StoreChecks(root);
            Console.WriteLine("OK: profile validation, persistence, A-B-A, active profile protection");
            return;
        }
        var info=new System.Diagnostics.ProcessStartInfo(Application.ExecutablePath,"events") {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true
        };
        string recovery=Path.Combine(root,"diagnostics","last-error.log");
        Directory.CreateDirectory(Path.GetDirectoryName(recovery));
        File.WriteAllText(recovery,"expired");
        File.SetLastWriteTimeUtc(recovery,DateTime.UtcNow.AddDays(-8));
        using(var child=System.Diagnostics.Process.Start(LabProcess("interrupted")))
            Must(child.WaitForExit(8000) && child.ExitCode==17);
        DesktopLog.Start(root);
        DateTime when;
        var marker=Path.Combine(root,"diagnostics","session.bin");
        Must(!File.ReadAllText(marker).Contains("synthetic crash checkpoint"));
        var interrupted=DesktopLog.TakeInterrupted(out when);
        Must(interrupted!=null && interrupted.Contains("synthetic crash checkpoint") && when>DateTime.Now.AddMinutes(-2));
        Must(DesktopLog.TakeInterrupted(out when)==null);
        DesktopLog.BeginSession();
        DesktopLog.EndSession();
        Must(!File.Exists(marker));
        File.WriteAllText(marker,"untrusted file");
        Must(DesktopLog.TakeInterrupted(out when)==null && !File.Exists(marker));
        var expired=BitConverter.GetBytes(DateTime.UtcNow.AddDays(-8).Ticks)
            .Concat(System.Text.Encoding.UTF8.GetBytes("SR Desktop | expired")).ToArray();
        File.WriteAllBytes(marker,System.Security.Cryptography.ProtectedData.Protect(expired,
            System.Text.Encoding.UTF8.GetBytes("SR Desktop crash v1"),System.Security.Cryptography.DataProtectionScope.CurrentUser));
        Must(DesktopLog.TakeInterrupted(out when)==null && !File.Exists(marker));
        Console.WriteLine("OK: protected one-time recovery, invalid and expired checkpoints");
        Must(System.Threading.SpinWait.SpinUntil(()=>!File.Exists(recovery),5000));
        using(var session=new Push110(info,b,true,book)) {
            Must(session.Child.WaitForExit(5000));
            var priv=BindingFlags.Instance|BindingFlags.NonPublic;
            Must(((System.Threading.Thread)typeof(Push110).GetField("reader",priv).GetValue(session)).Join(3000));
            typeof(Push110).GetMethod("Tick",priv).Invoke(session,new object[]{null,EventArgs.Empty});
            session.Collect();
            Must(b.Bookings==2 && a.Bookings==0);
            Must((int)typeof(Push110).GetMethod("Read",priv).Invoke(session,new object[]{"REQUEST"})==0);
            book.Configure(true,false,3,37);
            var prefs=new ProfileBook(root);
            Must(prefs.LimitGB==3 && prefs.Volume==37 && !prefs.Monitor && prefs.WindowsAlerts && b.Bookings==0);
            session.Collect(); Must(b.Bookings==0);
            book.Configure(false,true,0,100);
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
        foreach(var mode in new[]{"crash-zero","crash-error"}) using(var child=System.Diagnostics.Process.Start(LabProcess(mode))) {
            Must(child.WaitForExit(5000) && child.ExitCode==(mode=="crash-zero"?0:17));
            Must(!Profiles.UnexpectedExit(child,true) && Profiles.UnexpectedExit(child,false));
        }
        Console.WriteLine("OK: silent exit, failed exit, planned stop");
        MemoryProtection(Path.Combine(root,"pressure"));
        StoreChecks(root);
        Console.WriteLine("OK: metrics, 21000 events, error context, expiry, recovery, privacy, export collision");
        Console.WriteLine("OK: new bookings, no Android double count, silent mode, reset and preferences");
        Deliver(info,book,a);
        Must(a.Bookings==0);
        Deliver(info,book,b);
        Must(b.Bookings==2 && a.Bookings==0);
        using(File.Open(Path.Combine(root,"restaurants.v1"),FileMode.Open,FileAccess.Read,FileShare.None)) {
            try { book.Rename(b,"Changed","Wrong"); throw new Exception("expected save failure"); }
            catch(IOException) {}
            try { book.Select(b.Id,false); throw new Exception("expected save failure"); }
            catch(IOException) {}
        }
        Must(book.Current==a.Id && b.Bookings==2);
        Must(new ProfileBook(root).Find(b.Id).Model=="Tablet 2" && b.Model=="Tablet 2");
        book.Select(b.Id,false);
        Must(a.Bookings==0 && b.Bookings==0);
        Deliver(info,book,a);
        Must(a.Bookings==2 && b.Bookings==0);
        book.Select(a.Id,false);
        Must(a.Bookings==0 && b.Bookings==0);
        Console.WriteLine("OK: only background events count, opening clears them, A-B-A");
        var load=new ProfilePanel.PcLoad();
        Must(load.Cpu(true,300,400,100)==null);
        Must(load.Cpu(true,375,480,120)==25);
        Must(load.Cpu(true,475,580,120)==0 && load.Cpu(true,475,630,170)==100);
        Must(load.Cpu(false,0,0,0)==null && load.Cpu(true,100,100,0)==null);
        Must(load.Cpu(true,0,0,0)==null);
        Must(ProfilePanel.PcLoad.Memory(11UL<<29,8UL<<30)=="ОЗУ 5,5 из 8 ГБ");
        Must(ProfilePanel.PcLoad.Memory(0,0)=="ОЗУ —" && ProfilePanel.PcLoad.Memory(12,10)=="ОЗУ —");
        ulong physical,occupied;
        Must(DesktopLog.PhysicalMemory(out physical,out occupied) && occupied<=physical && physical>0);
        foreach(float scale in new[]{1f,1.25f,1.5f,2f}) {
            b.Bookings=12;
            c.Bookings=5;
            using(var ui=new ProfilePanel(book,x=>x==c?"Нужна установка":"На связи",scale))
            using(var frame=new DesktopFrame(ui,a.Name,Rectangle.Empty,false)) {
                ui.Command=delegate {};
                frame.Opacity=0;
                frame.Show();
                frame.ClientSize=new Size(1300,780);
                Must(ui.Right==frame.ClientSize.Width && frame.Surface.Right==ui.Left && ui.Top==0 && ui.Height==frame.ClientSize.Height);
                Must(frame.Text.Contains(a.Name) && frame.MaximizeBox && frame.MinimizeBox);
                var toggle=ui.Controls.OfType<Button>().Single(x=>x.AccessibleName=="Скрыть профили");
                var gear=ui.Controls.OfType<Button>().Single(x=>x.AccessibleName=="Настройки");
                Must(gear.Visible && gear.Right<toggle.Left);
                var bug=ui.Controls.OfType<Button>().Single(x=>x.AccessibleName=="Обратная связь");
                var update=ui.Controls.OfType<Button>().Single(x=>x.AccessibleName=="Обновить СмартРезерв");
                var addButton=ui.Controls.OfType<Button>().Single(x=>x.Text=="Добавить профиль");
                Must(!update.Visible);
                ui.SetUpdateAvailable(true);
                Must(update.Visible && update.Right<gear.Left && ui.Controls.OfType<Label>().First().Right+34*scale<update.Left);
                Must(bug.Visible && bug.Right==toggle.Right && ui.Height-bug.Bottom<=17*scale);
                Must(!bug.Bounds.IntersectsWith(addButton.Bounds));
                string action=null;
                ui.Command=delegate(string command,Restaurant target) {action=command;};
                update.PerformClick(); Must(action=="update");
                bug.PerformClick(); Must(action=="feedback");
                frame.MinimumSize=Size.Empty; frame.ClientSize=new Size(1200,(int)(236*scale));
                CheckFooter(ui);
                frame.ClientSize=new Size(1300,780);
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
                            using(var shot=new Bitmap(dlg.Width,dlg.Height))
                            using(var g=Graphics.FromImage(shot)) {
                                DrawRegions(g,dlg,snap,0,0);
                                shot.Save("feedback.png",System.Drawing.Imaging.ImageFormat.Png);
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
                foreach(bool savedSetting in new[]{true,false}) using(var noticeTimer=new Timer {Interval=60}) {
                    noticeTimer.Tick+=delegate {
                        noticeTimer.Stop();
                        var dlg=Application.OpenForms.Cast<Form>().Single(x=>x.Controls.OfType<Label>().Any(y=>y.Text=="Мало оперативной памяти"));
                        foreach(Control part in dlg.Controls) {
                            Must(dlg.DisplayRectangle.Contains(part.Bounds));
                            Must(!dlg.Controls.Cast<Control>().Any(x=>x!=part && x.Bounds.IntersectsWith(part.Bounds)));
                            if(part is Label) Must(TextRenderer.MeasureText(part.Text,part.Font,new Size(part.Width,10000),TextFormatFlags.WordBreak).Height<=part.Height);
                        }
                        Must(dlg.Controls.OfType<Label>().Any(x=>x.Text.Contains("Не удалось сохранить"))!=savedSetting);
                        if(scale==1 && savedSetting) using(var snap=new Bitmap(dlg.Width,dlg.Height)) {
                            dlg.DrawToBitmap(snap,new Rectangle(Point.Empty,dlg.Size));
                            snap.Save("pressure.png",System.Drawing.Imaging.ImageFormat.Png);
                        }
                        dlg.Controls.OfType<Button>().Single().PerformClick();
                    };
                    noticeTimer.Start();
                    ui.MemoryNotice(savedSetting,savedSetting);
                }
                foreach(ProfileBook.AddChoice choice in Enum.GetValues(typeof(ProfileBook.AddChoice))) using(var warnTimer=new Timer {Interval=45}) {
                    warnTimer.Tick+=delegate {
                        warnTimer.Stop();
                        var warning=Application.OpenForms.Cast<Form>().Single(x=>x.Text=="Добавление профиля");
                        foreach(Control part in warning.Controls) {
                            Must(warning.DisplayRectangle.Contains(part.Bounds));
                            Must(!warning.Controls.Cast<Control>().Any(x=>x!=part && x.Bounds.IntersectsWith(part.Bounds)));
                            if(part is Label) Must(TextRenderer.MeasureText(part.Text,part.Font,new Size(part.Width,10000),TextFormatFlags.WordBreak).Height<=part.Height);
                        }
                        var check=warning.Controls.OfType<CheckBox>().Single();
                        Must(!check.Checked && check.Text=="Больше не спрашивать");
                        check.Checked=choice!=ProfileBook.AddChoice.Continue;
                        if(scale==1 && choice==ProfileBook.AddChoice.Continue) using(var snap=new Bitmap(warning.Width,warning.Height)) {
                            warning.DrawToBitmap(snap,new Rectangle(Point.Empty,warning.Size));
                            snap.Save("warning.png",System.Drawing.Imaging.ImageFormat.Png);
                        }
                        warning.Controls.OfType<Button>().Single(x=>x.Text==(choice==ProfileBook.AddChoice.Cancel?"Отмена":"Продолжить")).PerformClick();
                    };
                    warnTimer.Start();
                    Must(ui.ConfirmProfileLoad()==choice);
                }
                using(var dialog=new ProfilePanel.FeedbackWindow(scale,new Rectangle(0,0,1600,1000),"synthetic report",new DateTime(2026,12,19),scale==2)) {
                    dialog.Opacity=0;
                    dialog.Show();
                    Must(dialog.Icon==Desktop.Branding.App && !dialog.Controls.OfType<Label>().Any(x=>x.Text.Contains("Яндекс")));
                    Must(dialog.CancelButton!=null && dialog.AcceptButton==null && ((Button)dialog.CancelButton).Focused);
                    Must(!dialog.Controls.OfType<TextBox>().Any() && dialog.Controls.OfType<Button>().Any(x=>x.Text=="Отправить отчёт"));
                    foreach(Control control in dialog.Controls) {
                        Must(dialog.ClientRectangle.Contains(control.Bounds));
                        Must(!dialog.Controls.Cast<Control>().Any(other=>other!=control && other.Bounds.IntersectsWith(control.Bounds)));
                        if(control is Label) Must(TextRenderer.MeasureText(control.Text,control.Font,new Size(control.Width,10000),TextFormatFlags.WordBreak).Height<=control.Height);
                    }
                    if(scale==1) using(var snap=new Bitmap(dialog.Width,dialog.Height)) {
                        dialog.DrawToBitmap(snap,new Rectangle(Point.Empty,dialog.Size));
                        using(var shot=new Bitmap(dialog.Width,dialog.Height))
                        using(var g=Graphics.FromImage(shot)) {
                            DrawRegions(g,dialog,snap,0,0);
                            shot.Save("crash.png",System.Drawing.Imaging.ImageFormat.Png);
                        }
                    }
                    using(var viewTimer=new Timer {Interval=60}) {
                        viewTimer.Tick+=delegate {
                            viewTimer.Stop();
                            var view=Application.OpenForms.Cast<Form>().Single(x=>x.Text=="Журнал для отправки");
                            var content=view.Controls.OfType<TextBox>().Single();
                            Must(content.ReadOnly && content.Text=="synthetic report");
                            view.Close();
                        };
                        viewTimer.Start();
                        dialog.Controls.OfType<Panel>().Single().Controls.OfType<Button>().Single().PerformClick();
                        Must(!viewTimer.Enabled);
                    }
                    ((Button)dialog.CancelButton).PerformClick();
                    Must(!dialog.Visible);
                }
                foreach(var restaurant in new Restaurant[]{null,b,a}) using(var editTimer=new Timer {Interval=60}) {
                    editTimer.Tick+=delegate {
                        editTimer.Stop();
                        var dialog=Application.OpenForms.Cast<Form>().Single(x=>x.Text==(restaurant==null?"Добавить профиль":"Переименовать профиль"));
                        var boxes=dialog.Controls.OfType<TextBox>().ToArray();
                        Must(boxes.Length==2 && boxes[1].Text==(restaurant==null?"Windows":restaurant.Model));
                        Must(boxes[1].AccessibleName=="Модель устройства");
                        Must(!dialog.Controls.OfType<Label>().Any(x=>x.Text.Contains("40 символов")));
                        var save=(Button)dialog.AcceptButton;
                        boxes[1].Text="Модель";
                        Must(!save.Enabled);
                        boxes[1].Text="Tablet Hall 3";
                        Must(save.Enabled);
                        boxes[0].Text="Тестовый профиль";
                        foreach(Control element in dialog.Controls) {
                            Must(dialog.DisplayRectangle.Contains(element.Bounds));
                            Must(!dialog.Controls.Cast<Control>().Any(other=>other!=element && other.Bounds.IntersectsWith(element.Bounds)));
                            if(element is Label) Must(TextRenderer.MeasureText(element.Text,element.Font,new Size(element.Width,10000),TextFormatFlags.WordBreak).Height<=element.Height);
                        }
                        if(scale==1 && restaurant==b) using(var snap=new Bitmap(dialog.Width,dialog.Height)) {
                            dialog.DrawToBitmap(snap,new Rectangle(Point.Empty,dialog.Size));
                            snap.Save("model.png",System.Drawing.Imaging.ImageFormat.Png);
                        }
                        dialog.DialogResult=restaurant==a?DialogResult.Cancel:DialogResult.OK;
                    };
                    editTimer.Start();
                    string model;
                    var answer=ui.AskName(restaurant,out model);
                    Must(restaurant==a ? answer==null && model==null : answer=="Тестовый профиль" && model=="Tablet Hall 3");
                }
                using(var close=new Timer {Interval=60}) {
                    close.Tick+=delegate {
                        var dlg=Application.OpenForms.Cast<Form>().Single(x=>x.Text=="Настройки");
                        close.Stop();
                        var options=dlg.Controls.OfType<CheckBox>().ToArray();
                        Must(options.Length==2 && !options[0].Checked && options[1].Checked);
                        foreach(var option in options) using(var pixels=new Bitmap(option.Width,option.Height))
                        using(var graphics=Graphics.FromImage(pixels)) {
                            graphics.Clear(Color.Magenta);
                            option.GetType().GetMethod("OnPaint",BindingFlags.Instance|BindingFlags.NonPublic)
                                .Invoke(option,new object[]{new PaintEventArgs(graphics,option.ClientRectangle)});
                            if(pixels.GetPixel(1,1).ToArgb()!=option.BackColor.ToArgb())
                                throw new Exception("Switch retained previous pixels");
                        }
                        var memory=dlg.Controls.OfType<ComboBox>().Single();
                        Must(memory.Items.Count==ProfileBook.Limits.Length);
                        using(var rows=new Bitmap(memory.Width,memory.ItemHeight*memory.Items.Count))
                        using(var canvas=Graphics.FromImage(rows)) {
                            var draw=typeof(ComboBox).GetMethod("OnDrawItem",BindingFlags.Instance|BindingFlags.NonPublic);
                            for(int i=0;i<memory.Items.Count;i++) {
                                var rect=new Rectangle(0,i*memory.ItemHeight,rows.Width,memory.ItemHeight);
                                var state=i==3?DrawItemState.Selected:DrawItemState.None;
                                draw.Invoke(memory,new object[]{new DrawItemEventArgs(canvas,memory.Font,rect,i,state)});
                            }
                            for(int i=0;i<memory.Items.Count;i++) {
                                int ink=0;
                                for(int y=i*memory.ItemHeight;y<(i+1)*memory.ItemHeight;y++)
                                    for(int x=0;x<rows.Width;x++) if(rows.GetPixel(x,y).GetBrightness()>0.5f) ink++;
                                if(ink<10) throw new Exception("Blank memory limit row "+i);
                            }
                            if(scale==1) rows.Save("limits.png",System.Drawing.Imaging.ImageFormat.Png);
                        }
                        var slider=dlg.Controls.OfType<TrackBar>().Single();
                        Must(slider.Value==100 && memory.SelectedIndex==0);
                        SendMessage(slider.Handle,0x201,(IntPtr)1,(IntPtr)(slider.Width/2));
                        Console.WriteLine("Volume slider at "+scale+"x midpoint: "+slider.Value);
                        Must(slider.Value==50);
                        SendMessage(slider.Handle,0x200,(IntPtr)1,IntPtr.Zero);
                        SendMessage(slider.Handle,0x202,IntPtr.Zero,IntPtr.Zero);
                        Must(slider.Value==0);
                        Must(dlg.Controls.OfType<Label>().Any(x=>x.Text=="Без звука"));
                        slider.Value=37;
                        memory.SelectedIndex=3;
                        Must(!dlg.Controls.OfType<Label>().Any(x=>x.Text.Contains("менее 4")));
                        memory.SelectedIndex=2;
                        Must(dlg.Controls.OfType<Label>().Any(x=>x.Text.Contains("менее 4")));
                        var fields=dlg.Controls.Cast<Control>().ToArray();
                        foreach(Control control in fields)
                            Must(dlg.DisplayRectangle.Contains(control.Bounds) && !fields.Any(x=>x!=control && x.Bounds.IntersectsWith(control.Bounds)));
                        Must(!Push110.IsAppWindow(dlg.Handle,System.Diagnostics.Process.GetCurrentProcess().Id));
                        foreach(var label in dlg.Controls.OfType<Label>())
                            Must(TextRenderer.MeasureText(label.Text,label.Font,new Size(label.Width,10000),TextFormatFlags.WordBreak).Height<=label.Height);
                        if(scale==1) using(var snap=new Bitmap(dlg.Width,dlg.Height)) {
                            dlg.DrawToBitmap(snap,new Rectangle(Point.Empty,dlg.Size));
                            snap.Save("settings.png",System.Drawing.Imaging.ImageFormat.Png);
                        }
                        var shell=typeof(ProfilePanel).Assembly.GetName().Version;
                        string version=shell.ToString(shell.Revision==0?3:4);
                        Must(dlg.Controls.OfType<Label>().Any(x=>x.Text=="SR Desktop "+version));
                        using(var inspect=new Timer {Interval=60}) {
                            int docStage=0;
                            inspect.Tick+=delegate {
                                var current=Application.OpenForms.Cast<Form>().Last();
                                if(docStage++==0) {
                                    Must(current.Text=="О программе");
                                    var values=current.Controls.OfType<Panel>().Single().Controls.OfType<Label>();
                                    Must(values.Any(x=>x.Text==version) && values.Any(x=>x.Text=="2.21.0"));
                                    foreach(var label in current.Controls.OfType<Label>())
                                        Must(TextRenderer.MeasureText(label.Text,label.Font,new Size(label.Width,10000),TextFormatFlags.WordBreak).Height<=label.Height);
                                    if(scale==1) using(var snap=new Bitmap(current.Width,current.Height)) {
                                        current.DrawToBitmap(snap,new Rectangle(Point.Empty,current.Size));
                                        snap.Save("about.png",System.Drawing.Imaging.ImageFormat.Png);
                                    }
                                    current.Controls.OfType<Button>().Single(x=>x.Text=="Лицензии и авторы").PerformClick();
                                    current.Close();
                                } else {
                                    inspect.Stop();
                                    Must(current.Text=="Лицензии и авторы");
                                    var body=current.Controls.OfType<RichTextBox>().Single();
                                    Must(body.ReadOnly && body.Text.Contains("GNU AFFERO GENERAL PUBLIC LICENSE"));
                                    var docList=current.Controls.OfType<ComboBox>().Single();
                                    docList.SelectedIndex=1;
                                    Must(body.Text.Contains("Kaleb Simpson"));
                                    var query=current.Controls.OfType<TextBox>().Single();
                                    query.Text="Kaleb Simpson";
                                    var findNext=current.Controls.OfType<Button>().Single(x=>x.Text=="Найти далее");
                                    findNext.PerformClick();
                                    Must(body.SelectedText==query.Text);
                                    docList.SelectedIndex=3;
                                    Must(!query.Visible && body.Text.Contains("LICENSES.chromium.html"));
                                    docList.SelectedIndex=1;
                                    Must(query.Visible);
                                    query.Clear();
                                    if(scale==1) using(var snap=new Bitmap(current.Width,current.Height)) {
                                        current.DrawToBitmap(snap,new Rectangle(Point.Empty,current.Size));
                                        snap.Save("licenses.png",System.Drawing.Imaging.ImageFormat.Png);
                                    }
                                    current.Close();
                                }
                            };
                            string previousPackage=Desktop.PackagePath;
                            Desktop.PackagePath=Path.GetFullPath("licenses.zip");
                            inspect.Start();
                            dlg.Controls.OfType<Button>().Single(x=>x.Text.StartsWith("О программе")).PerformClick();
                            Desktop.PackagePath=previousPackage;
                            Must(docStage==2 && slider.Value==37 && memory.SelectedIndex==2);
                        }
                        options[0].Checked=true;
                        ui.MonitorDisabled();
                        Must(!options[1].Checked && !options[1].Enabled);
                        dlg.DialogResult=DialogResult.OK;
                    };
                    close.Start();
                    bool alerts,background;
                    int limit,volume,previewLevel=-1;
                    Must(ui.AskSettings(out alerts,out background,out limit,out volume,v=>previewLevel=v,"2.21.0") && alerts && !background);
                    Must(limit==3 && volume==37 && previewLevel==37);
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
                ui.RefreshRows();
                CheckFooter(ui);
                if(scale==1) Preview(ui,list,args[0]);
                var previous=frame.Bounds;
                int wide=frame.Surface.Width;
                book.Select(a.Id,true);
                ui.Rebuild();
                Must(ui.Width==(int)Math.Round(40*scale) && !list.Visible && ui.Left==frame.Surface.Right);
                Must(!bug.Visible && !update.Visible && toggle.Visible && ui.ClientRectangle.Contains(toggle.Bounds));
                Must(!ui.Controls.OfType<Label>().Any(x=>x.Visible));
                Must(frame.Bounds==previous && frame.Surface.Width>wide);
                book.Select(a.Id,false);
                ui.Rebuild();
                Must(frame.Bounds==previous && frame.Surface.Width==wide);
                Must(list.Visible && list.Controls.Count==3);
                CheckFooter(ui);
                Must(update.Visible);
                ui.SetUpdateAvailable(false);
                ui.Rebuild();
                Must(!update.Visible);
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
        using(var ui=new ProfilePanel(many,x=>"На связи",scale))
        using(var frame=new DesktopFrame(ui,"Тест",Rectangle.Empty,false)) {
            ui.Command=delegate {};
            frame.MinimumSize=Size.Empty;
            frame.Opacity=0; frame.Show();
            frame.ClientSize=new Size(1300,800);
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
            CheckFooter(ui);
            if(scale==1) {
                Must(System.Threading.SpinWait.SpinUntil(delegate {
                    ui.RefreshRows();
                    return ui.Controls.OfType<Label>().Any(label=>label.Text.StartsWith("ЦП ") && label.Text.EndsWith("%"));
                },3000));
                Preview(ui,list,"scroll.png");
            }
            frame.ClientSize=new Size(1300,500);
            Wheel(list,-120*12);
            Must(last.Bottom==list.Height);
            CheckFooter(ui);
            if(scale==1) Preview(ui,list,"footer.png");
            frame.ClientSize=new Size(1300,(int)(236*scale));
            Wheel(list,-120*12);
            Must(last.Bottom==list.Height);
            CheckFooter(ui);
            frame.ClientSize=new Size(1300,800);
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
    with zipfile.ZipFile(tmp/"licenses.zip","x",zipfile.ZIP_DEFLATED) as docs:
        docs.write(LAB.parents[1]/"COPYING","Win.apk/LICENSE.txt")
        docs.write(LAB.parents[1]/"THIRD_PARTY_NOTICES.txt","Win.apk/THIRD_PARTY_NOTICES.txt")
        docs.writestr("Win.apk/jre/NOTICE","Temurin")
        docs.writestr("Win.apk/bin/licenses/LICENSES.chromium.html","Chromium")
    (tmp/"offset").write_bytes(bytes(8)+(tmp/"licenses.zip").stat().st_size.to_bytes(8,"little"))
    subprocess.run([csc, "/nologo","/platform:x64","/codepage:65001","/main:Checks",
                    "/define:SR_PROFILES;SR_DESKTOP;SR_PUSH;SR_STORE_UIA;SR_NATIVE_HOST",
                    *["/r:"+str(csc.parent/"WPF"/(n+".dll")) for n in ("UIAutomationClient","UIAutomationTypes","WindowsBase")], "/r:System.Management.dll",
                    "/r:System.Net.Http.dll","/r:System.Runtime.Serialization.dll","/r:System.Security.dll","/r:System.IO.Compression.dll","/resource:"+str(src)+",files","/out:"+str(exe),
                    "/resource:"+str(LAB/"SmartReserve.png")+",logo",
                    "/resource:"+str(tmp/"offset")+",offset",
                    src, LAB/"StoreAutomation.cs", *[LAB/(n+".cs") for n in ("Desktop","StoreJob","Feedback","DesktopLog","DesktopUpdate","StoreUpdate","UpdatePackage","UpdateDownload","Profiles","ProfileBook","ProfilePanel","WinApk110","Push110")]],
                   cwd=tmp,check=True,timeout=60)
    if not sys.argv[1:] or sys.argv[1:]==["--native-delete"]:
        from build_desktop import bootstrap, windows_icon
        host=tmp/"Native.exe"
        bootstrap(tmp,windows_icon(tmp),exe,host)
        result=subprocess.run([host,"--preview"],cwd=tmp,timeout=30)
        if (tmp/"delete-error").exists():
            raise RuntimeError((tmp/"delete-error").read_text("utf8"))
        result.check_returncode()
        if not (tmp/"delete-ok").is_file():
            raise RuntimeError("Native deletion test did not run")
        print("OK: native profile deletion")
        if sys.argv[1:]:
            sys.exit(0)
    subprocess.run([exe, "repeat"],cwd=tmp,check=True,timeout=20)
    subprocess.run([exe, "reconnect"],cwd=tmp,check=True,timeout=30)
    if sys.argv[1:]==["--core"]:
        subprocess.run([exe, "core"],cwd=tmp,check=True,timeout=30)
        sys.exit(0)
    subprocess.run([exe, tmp/"preview.png"],cwd=tmp,check=True,timeout=60)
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
    for name in ("about","licenses","switch","long","feedback","model","crash","limits","warning","footer","pressure"):
        target=BASE/("profiles-"+name+".png")
        if target.resolve()!=target:
            raise ValueError("Unexpected splash preview path")
        (tmp/(name+".png")).replace(target)
