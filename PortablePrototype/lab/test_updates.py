"""Offline by default. --github also checks the public release endpoint."""
import os
import sys
from pathlib import Path
import shutil
import subprocess
import tempfile
import uuid

lab = Path(__file__).resolve().parent
csc = Path(os.environ["SystemRoot"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
api = "--internal" in sys.argv
tests = r'''
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Reflection;
using System.Drawing;
[assembly: AssemblyProduct("SR Desktop")]
static class Desktop { internal static string PackagePath=Path.GetFullPath("SmartReserve.exe"); }
static class DesktopLog { internal static void Fault(string code,Exception ex) {Console.WriteLine(ex.GetType().Name);} }
class Fake : HttpMessageHandler {
    public byte[] Body;
    public int Status=200;
    public string Redirect;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage msg,CancellationToken cancel) {
        if(!UpdateDownload.Allowed(msg.RequestUri)) throw new Exception("unexpected request");
        var response=new HttpResponseMessage((HttpStatusCode)Status);
        if(Redirect!=null) {
            response.Headers.Location=new Uri(Redirect);
            Redirect=null;
            Status=200;
        }
        response.Content=new ByteArrayContent(Body);
        return Task.FromResult(response);
    }
}
class Checks {
    static void Draw(UpdateCard card,Bitmap image,Point position) {
        using(var surface=new Bitmap(card.Width,card.Height))
        using(var g=Graphics.FromImage(image)) {
            card.DrawToBitmap(surface,card.ClientRectangle);
            g.TranslateTransform(position.X,position.Y);
            if(card.Region!=null) g.SetClip(card.Region,System.Drawing.Drawing2D.CombineMode.Intersect);
            g.DrawImageUnscaled(surface,0,0);
            foreach(Control button in card.Controls) {
                if(button.Region==null) continue;
                var state=g.Save();
                g.TranslateTransform(button.Left,button.Top);
                g.SetClip(button.Region,System.Drawing.Drawing2D.CombineMode.Exclude);
                using(var brush=new SolidBrush(card.BackColor)) g.FillRectangle(brush,button.ClientRectangle);
                g.Restore(state);
            }
        }
    }
    static void UI() {
        var package=new UpdatePackage {Version=new Version("0.4.4.0"),Size=212181105};
        using(var frame=new Form {ShowInTaskbar=false,Opacity=0,ClientSize=new Size(1100,650)}) {
            frame.Show();
            foreach(bool yes in new[]{false,true}) {
                frame.BeginInvoke(new MethodInvoker(delegate {
                    var dialog=Application.OpenForms[Application.OpenForms.Count-1];
                    var offer=(UpdateCard)dialog.Controls[0];
                    (yes?offer.Action:offer.Later).PerformClick();
                }));
                Must(UpdateCard.Ask(frame,package)==yes);
            }
            foreach(int dpi in new[]{100,125,150,200}) {
                using(var prompt=new UpdateCard(package,true,dpi/100f))
                using(var card=new UpdateCard(package,false,dpi/100f))
                using(var image=new Bitmap(prompt.Width,prompt.Height+2*card.Height+36)) {
                    card.Place(frame);
                    var old=card.Location;
                    frame.Width+=20;
                    Must(card.Left==old.X+20 && card.Bottom<frame.ClientSize.Height);
                    UpdateDownload.Percent=63;
                    Thread.Sleep(180);
                    Application.DoEvents();
                    Draw(prompt,image,Point.Empty);
                    var point=new Point((prompt.Width-card.Width)/2,prompt.Height+12);
                    Draw(card,image,point);
                    Must(image.GetPixel(point.X+card.Width/3,point.Y+56*dpi/100).R==255);
                    card.Complete();
                    Must(card.Action.Text=="Понятно");
                    point.Y+=card.Height+12;
                    Draw(card,image,point);
                    image.Save("ui-"+dpi+".png");
                }
            }
        }
        Console.WriteLine("OK: offer, postpone, accept, progress, resize and completion at 100-200%");
    }
    static void Must(bool ok) {if(!ok) throw new Exception("assertion");}
    static void Reject(Action action) {
        try {action();} catch(InvalidDataException) {return;}
        throw new Exception("unsafe acceptance");
    }
    [STAThread] static void Main(string[] args) {
        if(args.Length==1 && args[0]=="--ui") { UI(); return; }
        if(args.Length==1 && args[0]=="--cleanup") { UpdatePackage.Cleanup(); return; }
        if(args.Length==1 && args[0]=="--github") {
            using(var live=UpdateDownload.Client())
            using(var timer=new CancellationTokenSource(TimeSpan.FromSeconds(15)))
            using(var buffer=new MemoryStream()) {
                bool found=UpdateDownload.Fetch(live,"latest/download/"+UpdatePackage.Manifest,buffer,1024,false,timer.Token).GetAwaiter().GetResult();
                Console.WriteLine(found?"GitHub: manifest received":"GitHub: no manifest (404)");
            }
            return;
        }
        string exe=Path.GetFullPath("SmartReserve.exe");
        byte[] proof=File.ReadAllBytes("new/"+UpdatePackage.Manifest);
        byte[] payload=File.ReadAllBytes("new/SmartReserve.exe");
        var fake=new Fake {Body=proof};
        using(var client=new HttpClient(fake)) {
            CancellationToken t=CancellationToken.None;
            Func<bool> fetch=()=>UpdateDownload.Fetch(client,"latest/download/"+UpdatePackage.Manifest,new MemoryStream(),1024,false,t).GetAwaiter().GetResult();
            Func<byte[],string> stage=data=>UpdateDownload.Stage(client,exe,data,t).GetAwaiter().GetResult();
            fake.Status=404;
            Must(!fetch());
            fake.Status=302; fake.Redirect="https://example.org/evil";
            Reject(()=>fetch());
            fake.Status=302; fake.Redirect="https://release-assets.githubusercontent.com/fixture";
            Must(fetch());
            fake.Body=new byte[1025];
            Reject(()=>fetch());
            Must(!UpdateDownload.Allowed(new Uri("http://github.com/nyumaluxin/SR-Desktop/releases/latest")));
            Must(!UpdateDownload.Allowed(new Uri("https://github.com/other/repo/releases/latest")));
            Reject(()=>UpdatePackage.Parse(File.ReadAllBytes("other/"+(UpdatePackage.Manifest=="update.signed"?"update-shared.signed":"update.signed"))));
            var bad=(byte[])proof.Clone();
            bad[bad.Length-1]=(byte)(bad[bad.Length-1]==65?66:65);
            Reject(()=>UpdatePackage.Parse(bad));
            Reject(()=>stage(File.ReadAllBytes(UpdatePackage.Manifest)));
            Reject(()=>stage(File.ReadAllBytes("old/"+UpdatePackage.Manifest)));
            fake.Body=new byte[payload.Length-1];
            Reject(()=>stage(proof));
            fake.Body=new byte[payload.Length+1];
            Reject(()=>stage(proof));
            fake.Body=new byte[payload.Length];
            Reject(()=>stage(proof));
            fake.Body=payload;
            var cancel=new CancellationToken(true);
            try {
                UpdateDownload.Stage(client,exe,proof,cancel).GetAwaiter().GetResult();
                throw new Exception("ignored cancellation");
            } catch(OperationCanceledException) {}
            Must(!Directory.Exists(UpdatePackage.StagePath));
            string helper=stage(proof);
            string dir=Path.GetDirectoryName(helper);
            Must(dir==UpdatePackage.StagePath && !Directory.Exists(".sr-update"));
            File.AppendAllText(Path.Combine(dir,"download.tmp"),"changed");
            Reject(()=>UpdatePackage.Install(dir,exe));
            stage(proof);
            // The EXE may have been replaced after staging by a different build of the same version.
            string foreign=Path.GetFullPath("foreign/SmartReserve.exe");
            Reject(()=>UpdatePackage.Install(dir,foreign));
            Must(File.Exists(Path.Combine(dir,"download.tmp")) && !File.Exists("foreign/SmartReserve.previous.exe"));
            File.Copy(foreign,"foreign/SmartReserve.previous.exe");
            File.Copy(exe,foreign,true);
            Reject(()=>UpdatePackage.Install(dir,foreign));
            File.Replace("foreign/SmartReserve.previous.exe",foreign,null);
            Console.WriteLine("OK: redirects, 404, limits, signature, versions, truncation, hash, cancel, recheck");
        }
    }
}
'''
with tempfile.TemporaryDirectory(prefix="SR проверка ") as folder:
    root = Path(folder)
    def run(*args, **kwargs):
        subprocess.run(args, cwd=root, check=True, timeout=40, **kwargs)

    def compile_exe(name, *args):
        run(csc, "/nologo", "/platform:x64", "/codepage:65001", "/out:"+name, *args)

    shutil.copyfile(lab/"sign_update.ps1",root/"sign_update.ps1")
    def sign(*args):
        run("powershell.exe","-NoProfile","-File",root/"sign_update.ps1",*args,
            env=dict(os.environ,LOCALAPPDATA=str(root)))
    sign("-Initialize")
    source=(lab/"UpdatePackage.cs").read_text("utf8")
    import re
    version=re.search(r'AssemblyVersion\("([0-9.]+)"',source)[1]
    major,minor,patch,revision=map(int,version.split("."))
    assert (major,minor,patch)>(0,0,0)
    # Signed manifests represent three-part releases only. Keep the test
    # helper and its synthetic current EXE on the same release revision.
    if revision:
        release=f"{major}.{minor}.{patch}.0"
        source=source.replace(f'AssemblyVersion("{version}")',f'AssemblyVersion("{release}")')
        version=release
    for directory,value in [(".",version),("old","0.0.0.0"),("foreign",version),("other",f"{major}.{minor}.{patch+1}.0"),("new",f"{major}.{minor}.{patch+1}.0")]:
        target=root/directory
        target.mkdir(exist_ok=True)
        fixture=target/"fixture.cs"
        channel = "SharedApi1" if api != (directory in ("other","foreign")) else "Store"
        fixture.write_text('using System.Reflection; [assembly: AssemblyProduct("SR Desktop")]'
                           f'[assembly: AssemblyDescription("{channel}")]'
                           f'[assembly: AssemblyVersion("{value}")] class App {{static void Main() {{}}}}')
        compile_exe(str(target/"SmartReserve.exe"),fixture)
        sign("-Exe",target/"SmartReserve.exe")
    # Use a private mutex so a running restaurant session cannot affect this fixture.
    local=root/"Локальные данные"
    stage=local/"SmartReserveLab"/("DesktopApi" if api else "Desktop")/".sr-update"
    stage.parent.mkdir(parents=True)
    special="Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)"
    assert source.count(special)==1
    source=source.replace(special,'@"'+str(local)+'"')
    (root/"UpdatePackage.cs").write_text(source.replace("SmartReserveDesktop110",uuid.uuid4().hex).replace("SmartReserveDesktopApi-DesktopApi",uuid.uuid4().hex),encoding="utf8")
    options=["/define:UPDATE_HELPER","/resource:update-public.xml,update-key","UpdatePackage.cs"]
    if api:
        options.append("/define:SR_API")
    compile_exe("helper.exe",*options)
    (root/"Checks.cs").write_text(tests,encoding="utf8")
    compile_exe("checks.exe",*options,"/main:Checks","/r:System.Net.Http.dll","/resource:helper.exe,update-helper",
                lab/"UpdateDownload.cs",lab/"DesktopUpdate.cs","Checks.cs")
    run(root/"checks.exe","--ui")
    if "--preview" in sys.argv:
        for preview in root.glob("ui-*.png"):
            with (Path.cwd()/preview.name).open("xb") as out:
                out.write(preview.read_bytes())
    if sys.argv[1:]==["--github"]:
        run(root/"checks.exe","--github")
    previous=(root/"SmartReserve.exe").read_bytes()
    for second in (False,True):
        run(root/"checks.exe")
        assert (root/"SmartReserve.previous.exe").exists()==second
        assert (root/"SmartReserve.exe").read_bytes()==previous
        parent=subprocess.Popen([str(root/"SmartReserve.exe")],cwd=root)
        parent.wait(timeout=5)
        subprocess.run([stage/"apply.exe",str(parent.pid),root/"SmartReserve.exe"],
                       cwd=local,check=True,timeout=15)
        assert [p.name for p in stage.iterdir()]==["apply.exe"]
        run(root/"checks.exe","--cleanup")
        assert not stage.exists() and not (root/".sr-update").exists()
        assert (root/"SmartReserve.exe").read_bytes()==(root/"new/SmartReserve.exe").read_bytes()
        assert (root/"SmartReserve.previous.exe").read_bytes()==previous
        shutil.copyfile(root/"SmartReserve.previous.exe",root/"SmartReserve.exe")
    stage.mkdir()
    (stage/"keep.txt").write_text("keep")
    (stage/"download.tmp").write_text("partial")
    run(root/"checks.exe","--cleanup")
    assert [p.name for p in stage.iterdir()]==["keep.txt"]
    print("OK: actual helper, atomic replacement, existing backup, rollback and selective cleanup")
