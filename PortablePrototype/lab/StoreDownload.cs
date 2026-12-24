using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;

// Only for an approved store session. Official ru.vk.store 1.117.1.0, verified before pinning.
internal static class StoreDownload {
    const string Url="https://static.rustore.ru/release/RuStore.apk";
    const int Size=58693938;
    const string Digest="B1C10BF54A6E6E88FA9F5BDA96641866D08C0C222C8A262A192C069B43A54533";
    const string Changed="Не удалось подтвердить версию RuStore. Получите новую сборку SR Desktop.";
    const string Offline="Не удалось загрузить RuStore. Проверьте интернет и повторите попытку.";

    static FileStream Verified(string path) {
        var file=File.OpenRead(Trial110.Safe(path));
        try {
            using(var sha=SHA256.Create())
                if(file.Length!=Size || BitConverter.ToString(sha.ComputeHash(file)).Replace("-","")!=Digest)
                    throw new InvalidDataException(Changed);
            return file;
        } catch {file.Dispose();throw;}
    }

    static void Fetch(string tmp,CancellationToken cancel,Action<int> progress) {
        using(var client=new HttpClient(new HttpClientHandler {
            AllowAutoRedirect=false,UseCookies=false,
            SslProtocols=System.Security.Authentication.SslProtocols.Tls12
        }))
        using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel)) {
            client.Timeout=TimeSpan.FromSeconds(30);
            timeout.CancelAfter(180000);
            try {
                using(var response=client.GetAsync(Url,HttpCompletionOption.ResponseHeadersRead,timeout.Token).GetAwaiter().GetResult()) {
                    var length=response.Content.Headers.ContentLength;
                    if(response.StatusCode!=HttpStatusCode.OK ||
                       (length.HasValue && length.Value!=Size))
                        throw new InvalidDataException(Changed);
                    using(var input=response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                    using(timeout.Token.Register(input.Dispose))
                    using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                        var buffer=new byte[81920];
                        int done=0,n;
                        while((n=input.Read(buffer,0,Math.Min(buffer.Length,Size-done+1)))>0) {
                            timeout.Token.ThrowIfCancellationRequested();
                            done+=n;
                            if(done>Size) throw new InvalidDataException(Changed);
                            output.Write(buffer,0,n);
                            progress((int)(99L*done/Size));
                        }
                        if(done!=Size) throw new InvalidDataException(Offline);
                    }
                }
            } catch(Exception e) {
                cancel.ThrowIfCancellationRequested();
                if(timeout.IsCancellationRequested || e is OperationCanceledException ||
                   e is HttpRequestException || e is WebException || e is IOException)
                    throw new InvalidDataException(Offline,e);
                throw;
            }
        }
    }

    internal static FileStream Open(CancellationToken cancel,Action<int> progress) {
        cancel.ThrowIfCancellationRequested();
        var root=Trial110.Safe(Trial110.Root);
        string path=Path.Combine(root,"RuStore.apk");
        if(File.Exists(path)) {
            try {return Verified(path);}
            catch(InvalidDataException) {DesktopLog.Event("store cache invalid");}
        }
        var tmp=Path.Combine(root,Guid.NewGuid().ToString("N")+".tmp");
        try {
            Fetch(tmp,cancel,progress);
            using(Verified(tmp)) {}
            cancel.ThrowIfCancellationRequested();
            if(File.Exists(path)) File.Replace(Trial110.Safe(tmp),Trial110.Safe(path),null);
            else File.Move(Trial110.Safe(tmp),path);
            progress(100);
            // Keep a read lock throughout the store job, including a manual retry.
            return Verified(path);
        } finally {
            if(File.Exists(tmp)) File.Delete(Trial110.Safe(tmp));
        }
    }
}
