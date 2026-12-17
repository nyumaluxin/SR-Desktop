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
tests = r'''
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Reflection;
[assembly: AssemblyProduct("SR Desktop")]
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
    static void Must(bool ok) {if(!ok) throw new Exception("assertion");}
    static void Reject(Action action) {
        try {action();} catch(InvalidDataException) {return;}
        throw new Exception("unsafe acceptance");
    }
    static void Main(string[] args) {
        if(args.Length==1 && args[0]=="--github") {
            using(var live=UpdateDownload.Client())
            using(var timer=new CancellationTokenSource(TimeSpan.FromSeconds(15)))
            using(var buffer=new MemoryStream()) {
                bool found=UpdateDownload.Fetch(live,"latest/download/update.signed",buffer,1024,false,timer.Token).GetAwaiter().GetResult();
                Console.WriteLine(found?"GitHub: manifest received":"GitHub: no manifest (404)");
            }
            return;
        }
        string exe=Path.GetFullPath("SmartReserve.exe");
        byte[] proof=File.ReadAllBytes("new/update.signed");
        byte[] payload=File.ReadAllBytes("new/SmartReserve.exe");
        var fake=new Fake {Body=proof};
        using(var client=new HttpClient(fake)) {
            CancellationToken t=CancellationToken.None;
            Func<bool> fetch=()=>UpdateDownload.Fetch(client,"latest/download/update.signed",new MemoryStream(),1024,false,t).GetAwaiter().GetResult();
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
            var bad=(byte[])proof.Clone();
            bad[bad.Length-1]=(byte)(bad[bad.Length-1]==65?66:65);
            Reject(()=>UpdatePackage.Parse(bad));
            Reject(()=>stage(File.ReadAllBytes("update.signed")));
            Reject(()=>stage(File.ReadAllBytes("old/update.signed")));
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
            string helper=stage(proof);
            string dir=Path.GetDirectoryName(helper);
            File.AppendAllText(Path.Combine(dir,"download.tmp"),"changed");
            Reject(()=>UpdatePackage.Install(dir,exe));
            stage(proof);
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
    major,minor,patch,_=map(int,version.split("."))
    assert (major,minor,patch)>(0,0,0)
    for directory,value in [(".",version),("old","0.0.0.0"),("new",f"{major}.{minor}.{patch+1}.0")]:
        target=root/directory
        target.mkdir(exist_ok=True)
        fixture=target/"fixture.cs"
        fixture.write_text('using System.Reflection; [assembly: AssemblyProduct("SR Desktop")]'
                           f'[assembly: AssemblyVersion("{value}")] class App {{static void Main() {{}}}}')
        compile_exe(str(target/"SmartReserve.exe"),fixture)
        sign("-Exe",target/"SmartReserve.exe")
    # Use a private mutex so a running restaurant session cannot affect this fixture.
    (root/"UpdatePackage.cs").write_text(source.replace("SmartReserveDesktop110",uuid.uuid4().hex),encoding="utf8")
    options=["/define:UPDATE_HELPER","/resource:update-public.xml,update-key","UpdatePackage.cs"]
    compile_exe("helper.exe",*options)
    (root/"Checks.cs").write_text(tests,encoding="utf8")
    compile_exe("checks.exe",*options,"/main:Checks","/r:System.Net.Http.dll","/resource:helper.exe,update-helper",
                lab/"UpdateDownload.cs","Checks.cs")
    if sys.argv[1:]==["--github"]:
        run(root/"checks.exe","--github")
    previous=(root/"SmartReserve.exe").read_bytes()
    for second in (False,True):
        run(root/"checks.exe")
        assert (root/"SmartReserve.previous.exe").exists()==second
        assert (root/"SmartReserve.exe").read_bytes()==previous
        parent=subprocess.Popen([str(root/"SmartReserve.exe")],cwd=root)
        parent.wait(timeout=5)
        run(root/".sr-update/apply.exe",str(parent.pid))
        assert (root/"SmartReserve.exe").read_bytes()==(root/"new/SmartReserve.exe").read_bytes()
        assert (root/"SmartReserve.previous.exe").read_bytes()==previous
        shutil.copyfile(root/"SmartReserve.previous.exe",root/"SmartReserve.exe")
    print("OK: actual helper, atomic replacement, existing backup and manual rollback")
