"""Exercise the feedback transport with an in-process Forms stub and synthetic data."""
import json
import os
import subprocess
import tempfile
from pathlib import Path
from build_winapk_110 import BASE, LAB

source = r'''
using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

static class DesktopLog {
    public static string Report(){throw new Exception("must never access a real report");}
    public static void Event(string line){if(line.Contains("synthetic"))throw new Exception("content in log");}
}
sealed class Fake : HttpMessageHandler {
    internal string mode;
    internal int count;
    const string sample="synthetic журнал ";
    static string log=new StringBuilder().Insert(0,sample,5000).ToString();
    static void Must(bool ok) { if(!ok) throw new Exception("unexpected request"); }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token) {
        count++;
        Must(req.RequestUri.AbsolutePath.StartsWith("/v1/surveys/6b2398d795add5f69ca857ba/"));
        Must(req.RequestUri.Host=="api.forms.yandex.net" && req.RequestUri.Scheme=="https");
        string result;
        var code=HttpStatusCode.OK;
        if(req.Method==HttpMethod.Get) {
            Must(count==1);
            result=File.ReadAllText("schema.json");
            if(mode=="optional") result=result.Replace("required","optional");
        } else if(req.RequestUri.AbsolutePath.EndsWith("/files")) {
            Must(count==2 && mode!="optional");
            var parts=(MultipartFormDataContent)req.Content;
            int total=0;
            foreach(var part in parts) {
                total++;
                Must(part.Headers.ContentDisposition.Name.Trim('"')=="file");
                Must(part.Headers.ContentDisposition.FileName.Trim('"')==(mode=="crash"?"Crash-03012027.zip":"SmartReserve.zip"));
                var compressed=await part.ReadAsByteArrayAsync();
                Must(compressed.Length<log.Length);
                using(var zip=new ZipArchive(new MemoryStream(compressed))) {
                    Must(zip.Entries.Count==1 && zip.Entries[0].FullName=="SmartReserve.log");
                    using(var r=new StreamReader(zip.Entries[0].Open())) Must(r.ReadToEnd()==log);
                }
            }
            Must(total==1);
            code=HttpStatusCode.Created;
            result="{\"path\":\"/sample/SmartReserve.zip\",\"check_status\":\"ready\"}";
            if(mode=="ok") result="{\"path\":\"/srdesktop/sample/SmartReserve.zip\",\"size\":218,\"name\":\"SmartReserve.zip\"}";
            if(mode=="storage") {code=HttpStatusCode.BadRequest;result="[{\"error_code\":\"value_error.storage_error\"}]";}
            if(mode=="blocked") result=result.Replace("ready","infected");
        } else {
            Must(req.RequestUri.AbsolutePath.EndsWith("/form") && count==(mode=="optional"?2:3));
            File.WriteAllText(mode+".json",await req.Content.ReadAsStringAsync());
            result=mode=="missing"?"{}":"{\"answer_id\":345}";
        }
        return new HttpResponseMessage(code){Content=new StringContent(result)};
    }
    static void Main() {
        var crash=new Fake{mode="crash"};
        Must(Feedback.Send(null,null,log,CancellationToken.None,crash,new DateTime(2027,1,3))
            .GetAwaiter().GetResult()==345 && crash.count==3);
        foreach(string mode in new[]{"ok","optional","storage","blocked","missing","required"}) {
            var handler=new Fake{mode=mode};
            try {
                long id=Feedback.Send("Баг","synthetic \n\"проверка\"",mode=="required" || mode=="optional"?null:log,
                    CancellationToken.None,handler).GetAwaiter().GetResult();
                Must(id==345 && (mode=="ok" || mode=="optional"));
            } catch(Feedback.Problem e) {
                Must(mode!="ok" && mode!="optional");
                if(mode=="storage") Must(e.Message.Contains("хранилище"));
                Must(handler.count==(mode=="required"?1:mode=="missing"?3:2));
            }
        }
    }
}
'''
with tempfile.TemporaryDirectory(prefix="Архив тест ",dir=BASE) as folder:
    tmp=Path(folder)
    schema={"pages":[{"items":[{"label":label,"type":kind,"id":"answer_"+key,"validations":[{"type":"required"}]}
                              for key,kind,label in [("type","string","Тип обращения"),
                                                     ("text","string","Подробно опишите суть обращения"),
                                                     ("file","file","Файл")]]}]}
    (tmp/"schema.json").write_text(json.dumps(schema),"utf8")
    service=(LAB/"Feedback.cs").read_text("utf-8-sig").split("internal sealed partial class ProfilePanel")[0]
    (tmp/"Service.cs").write_text(service,"utf-8-sig")
    (tmp/"Fake.cs").write_text(source,"utf-8-sig")
    csc=Path(os.environ["SystemRoot"])/"Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    subprocess.run([csc,"/nologo","/out:Fake.exe","/r:System.Net.Http.dll","/r:System.Runtime.Serialization.dll",
                    "/r:System.IO.Compression.dll","Service.cs","Fake.cs"],cwd=tmp,check=True,timeout=30)
    subprocess.run([tmp/"Fake.exe"],cwd=tmp,check=True,timeout=15)
    assert json.loads((tmp/"crash.json").read_text("utf-8-sig"))=={
        "answer_type":"Баг","answer_text":"Crash-03012027","answer_file":[{"path":"/sample/SmartReserve.zip"}]}
    for mode in ("ok","optional"):
        expected={"answer_type":"Баг","answer_text":'synthetic \n"проверка"'}
        if mode=="ok":
            expected["answer_file"]=[{"path":"/srdesktop/sample/SmartReserve.zip"}]
        assert json.loads((tmp/(mode+".json")).read_text("utf-8-sig"))==expected
    print("OK: ZIP content, UTF-8 JSON, attachment, optional and required file, storage rejection, scan failure, receipt")
