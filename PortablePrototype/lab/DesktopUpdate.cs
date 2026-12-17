using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class DesktopUpdate {
    static CancellationTokenSource active;
    static bool ready, closing, cancelled;
    static string helper;
    internal static void AddMenu(ContextMenuStrip menu) {
        var item=menu.Items.Add("Проверить обновления SR Desktop…",null,delegate {
            if(active!=null) {cancelled=true; active.Cancel();}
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
                        if(!await UpdateDownload.Fetch(client,"latest/download/update.signed",data,1024,false,token)) return null;
                        return UpdatePackage.Parse(data.ToArray());
                    });
                    if(closing || token.IsCancellationRequested) return;
                    if(package==null || package.Version<=UpdatePackage.Current) {
                        if(manual) MessageBox.Show(package==null?"Обновление на GitHub не опубликовано.":"Установлена актуальная версия.","SR Desktop");
                        return;
                    }
                    timeout.CancelAfter(Timeout.Infinite);
                    string prompt="Доступна SR Desktop "+package.Tag+" ("+((package.Size+1048575)/1048576)+" МиБ).\nСкачать и установить при выходе? Профили сохранятся.\nЗагрузку можно отменить в меню значка в трее.";
                    if(MessageBox.Show(prompt,"SR Desktop",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes || closing || token.IsCancellationRequested) return;
                    UpdateDownload.Percent=0;
                    timeout.CancelAfter(TimeSpan.FromMinutes(15));
                    string exe=typeof(DesktopUpdate).Assembly.Location;
                    helper=await Task.Run(()=>UpdateDownload.Stage(client,exe,data.ToArray(),token));
                    if(closing || token.IsCancellationRequested) return;
                    ready=true;
                    MessageBox.Show("Обновление проверено. Закройте SR Desktop, когда закончите работу. Новая версия откроется при следующем запуске.","SR Desktop");
                }
            } catch(Exception ex) {
                DesktopLog.Fault("update",ex);
                if(!closing && (manual || UpdateDownload.Percent>=0) && !cancelled)
                    MessageBox.Show(UpdateDownload.Percent<0?"Не удалось проверить обновления. Повторите позже.":
                        "Обновление не подготовлено. Проверьте подключение, свободное место и права на папку программы. Имя файла должно быть SmartReserve.exe.","SR Desktop");
            } finally {active=null; cancelled=false;}
        }
    }
    internal static void Finish(bool success) {
        closing=true;
        if(active!=null) active.Cancel();
        if(!success || !ready) return;
        try {
            using(var stream=typeof(DesktopUpdate).Assembly.GetManifestResourceStream("update-helper"))
            using(var sha=System.Security.Cryptography.SHA256.Create())
            using(var locked=File.OpenRead(UpdatePackage.Safe(helper))) {
                var digest=BitConverter.ToString(sha.ComputeHash(stream));
                if(BitConverter.ToString(sha.ComputeHash(locked))!=digest) throw new InvalidDataException();
                using(var self=Process.GetCurrentProcess())
                using(Process.Start(new ProcessStartInfo(helper,self.Id.ToString()) {
                    UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(helper)
                })) {}
            }
        } catch(Exception ex) {
            DesktopLog.Fault("update",ex);
            MessageBox.Show("Не удалось запустить обновление. Повторите проверку при следующем запуске.","SR Desktop");
        }
    }
}
