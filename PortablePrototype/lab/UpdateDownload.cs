using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

internal static class UpdateDownload {
    const string Releases="https://github.com/nyumaluxin/SR-Desktop/releases/";
    internal static volatile int Percent;
    internal static HttpClient Client() {
        // Legacy csc executables can default to SSL3/TLS1.0 even on Windows 11.
        var client=new HttpClient(new HttpClientHandler {
            AllowAutoRedirect=false, UseCookies=false,
            SslProtocols=System.Security.Authentication.SslProtocols.Tls12
        });
        client.Timeout=Timeout.InfiniteTimeSpan;
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SR-Desktop/"+UpdatePackage.Current.ToString(3));
        return client;
    }
    internal static bool Allowed(Uri uri) {
        return uri.IsAbsoluteUri && uri.Scheme=="https" && uri.IsDefaultPort && uri.UserInfo=="" &&
            ((uri.Host=="github.com" && uri.AbsolutePath.StartsWith("/nyumaluxin/SR-Desktop/releases/",StringComparison.Ordinal)) ||
             uri.Host=="release-assets.githubusercontent.com" || uri.Host=="objects.githubusercontent.com");
    }
    internal static async Task<bool> Fetch(HttpClient client,string relative,Stream output,long limit,bool exact,CancellationToken cancel) {
        Uri url=new Uri(Releases+relative);
        for(int i=0;i<5;i++) {
            if(!Allowed(url)) throw new InvalidDataException();
            using(var response=await client.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,cancel).ConfigureAwait(false)) {
                int status=(int)response.StatusCode;
                if(status==301 || status==302 || status==303 || status==307 || status==308) {
                    if(response.Headers.Location==null) throw new InvalidDataException();
                    url=new Uri(url,response.Headers.Location);
                    continue;
                }
                if(!exact && status==404) return false;
                if(status!=200 || response.Content.Headers.ContentLength>limit) throw new InvalidDataException();
                using(var input=await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using(cancel.Register(input.Dispose)) {
                    var buf=new byte[65536];
                    long count=0;
                    while(true) {
                        int n=await input.ReadAsync(buf,0,buf.Length,cancel).ConfigureAwait(false);
                        if(n==0) break;
                        count+=n;
                        if(count>limit) throw new InvalidDataException();
                        output.Write(buf,0,n);
                        if(exact) Percent=(int)(100*count/limit);
                    }
                    if(exact && count!=limit) throw new InvalidDataException();
                    return true;
                }
            }
        }
        throw new InvalidDataException();
    }
    static FileStream Create(string path) {
        return new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
    }
    internal static async Task<string> Stage(HttpClient client,string exe,byte[] manifest,CancellationToken cancel) {
        var package=UpdatePackage.Parse(manifest);
        if(package.Version<=UpdatePackage.Current) throw new InvalidDataException();
        string dir=UpdatePackage.Stage(exe);
        string file=Path.Combine(dir,"download.tmp"), proof=Path.Combine(dir,"update.signed");
        string tool=Path.Combine(dir,"apply.exe");
        foreach(string path in new[]{file,proof,tool}) UpdatePackage.Clear(path);
        if(new DriveInfo(Path.GetPathRoot(dir)).AvailableFreeSpace<package.Size+16777216) throw new IOException();
        try {
            using(var stream=Create(file))
                await Fetch(client,"download/"+package.Tag+"/"+UpdatePackage.FileName,stream,package.Size,true,cancel).ConfigureAwait(false);
            UpdatePackage.Verify(file,package.Size,package.Digest);
            cancel.ThrowIfCancellationRequested();
            using(var output=Create(proof)) output.Write(manifest,0,manifest.Length);
            using(var input=typeof(UpdateDownload).Assembly.GetManifestResourceStream("update-helper"))
            using(var output=Create(tool)) input.CopyTo(output);
            return tool;
        } catch {
            UpdatePackage.Clear(file);
            throw;
        }
    }
}
