using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class Feedback {
    const string SurveyId="6b2398d795add5f69ca857ba";
    const string Base="https://api.forms.yandex.net/v1/surveys/"+SurveyId+"/";
    [DataContract] sealed class Survey {
        [DataMember] public Page[] pages {get;set;}
    }
    [DataContract] sealed class Page {
        [DataMember] public Field[] items {get;set;}
    }
    [DataContract] sealed class Field {
        [DataMember] public string id {get;set;}
        [DataMember] public string label {get;set;}
        [DataMember] public string type {get;set;}
        [DataMember] public Rule[] validations {get;set;}
    }
    [DataContract] sealed class Rule {
        [DataMember] public string type {get;set;}
    }
    [DataContract] sealed class Upload {
        [DataMember] public string path {get;set;}
        [DataMember] public string check_status {get;set;}
    }
    [DataContract] sealed class FileRef {
        [DataMember] public string path {get;set;}
    }
    [DataContract] sealed class Receipt {
        [DataMember] public long answer_id {get;set;}
    }
    internal sealed class Problem : Exception {
        internal Problem(string message):base(message) {}
    }
    internal static byte[] Zip(string report) {
        using(var memory=new MemoryStream()) {
            using(var archive=new ZipArchive(memory,ZipArchiveMode.Create,true))
            using(var log=new StreamWriter(archive.CreateEntry("SmartReserve.log",CompressionLevel.Optimal).Open(),Encoding.UTF8))
                log.Write(report);
            return memory.ToArray();
        }
    }
    static StringContent Answer(Dictionary<string,object> fields) {
        var settings=new DataContractJsonSerializerSettings {
            UseSimpleDictionaryFormat=true, KnownTypes=new[]{typeof(FileRef[])},
            EmitTypeInformation=EmitTypeInformation.Never
        };
        using(var buffer=new MemoryStream()) {
            new DataContractJsonSerializer(fields.GetType(),settings).WriteObject(buffer,fields);
            return new StringContent(Encoding.UTF8.GetString(buffer.ToArray()),Encoding.UTF8,"application/json");
        }
    }
    static async Task<T> Request<T>(HttpClient client,string route,HttpContent content,int expected,CancellationToken token) {
        using(var req=new HttpRequestMessage(content==null?HttpMethod.Get:HttpMethod.Post,Base+route){Content=content})
        using(var response=await client.SendAsync(req,token).ConfigureAwait(false)) {
            int status=(int)response.StatusCode;
            DesktopLog.Event("feedback "+route+" HTTP="+status);
            if(status!=expected) {
                if(route=="files" && status==400) {
                    var error=await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if(error.Contains("value_error.storage_error"))
                        throw new Problem("Для формы не подключено хранилище ZIP. Сообщите менеджеру. Журнал можно сохранить через Ctrl+S.");
                }
                if(route=="files") throw new Problem("Яндекс не принял ZIP (HTTP "+status+"). Проверьте хранилище формы или сохраните журнал через Ctrl+S.");
                if(status==403) throw new Problem("Доступ к форме ограничен. Сообщите менеджеру.");
                if(status==400 || status==422) throw new Problem("Яндекс не принял поля обращения. Проверьте описание и настройки формы.");
                throw new Problem("Ошибка Яндекс Форм (HTTP "+status+"). Отправка не подтверждена.");
            }
            var bytes=await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            using(var stream=new MemoryStream(bytes)) {
                var data=new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
                if(data==null) throw new SerializationException();
                return (T)data;
            }
        }
    }
    static Field Find(Field[] fields,string name,string type) {
        var options=fields.Where(x=>x!=null && x.label==name && x.type==type && x.id!=null &&
            x.id.StartsWith("answer_",StringComparison.Ordinal) && x.id.Length<=128).ToArray();
        if(options.Length!=1) throw new Problem("Изменились поля Яндекс Формы. Сообщите менеджеру.");
        return options[0];
    }
    internal static string CrashName(DateTime local) {
        return "Crash-"+local.ToString("ddMMyyyy",System.Globalization.CultureInfo.InvariantCulture);
    }
    internal static async Task<long> Send(string kind,string detail,string report,CancellationToken token,HttpMessageHandler handler=null,DateTime? crash=null) {
        string archive="SmartReserve.zip";
        if(crash.HasValue) {
            if(String.IsNullOrEmpty(report)) throw new Problem("Нет журнала для отправки.");
            kind="Баг";
            detail=CrashName(crash.Value);
            archive=detail+".zip";
        }
        using(var client=new HttpClient(handler??new HttpClientHandler {AllowAutoRedirect=false,UseCookies=false})) {
            client.MaxResponseContentBufferSize=256*1024;
            client.Timeout=TimeSpan.FromSeconds(20);
            var survey=await Request<Survey>(client,"form",null,200,token).ConfigureAwait(false);
            if(survey.pages==null || survey.pages.Length!=1 || survey.pages[0].items==null)
                throw new Problem("Не удалось проверить структуру формы. Сообщите менеджеру.");
            var fields=survey.pages[0].items;
            var category=Find(fields,"Тип обращения","string");
            var description=Find(fields,"Подробно опишите суть обращения","string");
            var file=Find(fields,"Файл","file");
            var answer=new Dictionary<string,object>{{category.id,kind},{description.id,detail}};
            if(report==null && file.validations!=null && file.validations.Any(x=>x.type=="required"))
                throw new Problem("Владелец формы требует файл. Приложите журнал, если согласны передать диагностику.");
            if(report!=null) {
                var zip=new ByteArrayContent(Zip(report));
                zip.Headers.ContentType=new MediaTypeHeaderValue("application/zip");
                var body=new MultipartFormDataContent();
                body.Add(zip,"file",archive);
                var uploaded=await Request<Upload>(client,"files",body,201,token).ConfigureAwait(false);
                if(String.IsNullOrWhiteSpace(uploaded.path) || uploaded.path.Length>2048 ||
                    uploaded.path.Any(Char.IsControl) || uploaded.path.Contains("://") ||
                    (uploaded.check_status!=null && uploaded.check_status!="ready" && uploaded.check_status!="check"))
                    throw new Problem("Яндекс не подтвердил загрузку архива. Обращение не отправлено.");
                answer.Add(file.id,new[]{new FileRef {path=uploaded.path}});
            }
            token.ThrowIfCancellationRequested();
            var result=await Request<Receipt>(client,"form",Answer(answer),200,token).ConfigureAwait(false);
            if(result.answer_id<=0) throw new Problem("Яндекс не вернул номер обращения. Проверьте получение перед повторной отправкой.");
            return result.answer_id;
        }
    }
}

internal sealed partial class ProfilePanel {
    internal static void OfferCrash(string report,DateTime when,bool previous=false) {
        var area=Screen.FromPoint(Cursor.Position).WorkingArea;
        using(var graphics=Graphics.FromHwnd(IntPtr.Zero))
        using(var dlg=new FeedbackWindow(graphics.DpiX/96f,area,report,when,previous))
            dlg.ShowDialog();
    }
    internal void FeedbackDialog() {
        var area=Screen.FromControl(this).WorkingArea;
        using(var dlg=new FeedbackWindow(scale,area)) dlg.ShowDialog(FindForm());
    }

    internal sealed class FeedbackWindow : Form {
        readonly DateTime? crash;
        readonly float zoom;
        readonly Color surface=Color.FromArgb(54,52,49), edge=Color.FromArgb(85,82,76);
        readonly RadioButton bug,idea;
        readonly TextBox input;
        readonly Label prompt,count,note;
        readonly Button cancel,send,preview;
        readonly Panel border;
        CancellationTokenSource pending;
        string snapshot;
        Point dragOrigin;
        const string Advice="Не указывайте пароли, телефоны и данные гостей.";
        int Px(int n) { return (int)Math.Round(n*zoom); }
        Font FontAt(int n,bool strong=false) {
            return new Font(strong?"Segoe UI Semibold":"Segoe UI",n*zoom,GraphicsUnit.Pixel);
        }
        T Place<T>(T c,int x,int y,int w,int h,int radius=0) where T:Control {
            c.SetBounds(Px(x),Px(y),Px(w),Px(h));
            if(radius>0) RoundPixels(c,Px(radius*2));
            Controls.Add(c);
            return c;
        }
        Label Caption(string text,int size,bool strong,Color color) {
            return new Label {Text=text,Font=FontAt(size,strong),ForeColor=color,TextAlign=ContentAlignment.MiddleLeft};
        }
        Button ActionButton(string text,Color bg,Color fg,int size) {
            var b=new PanelButton {Text=text,BackColor=bg,ForeColor=fg,Cursor=Cursors.Hand,
                FlatStyle=FlatStyle.Flat,Font=FontAt(size,true)};
            b.FlatAppearance.BorderSize=0;
            b.FlatAppearance.MouseOverBackColor=bg==Gold?Color.FromArgb(255,229,100):Color.FromArgb(78,74,67);
            return b;
        }
        RadioButton Choice(string text,int x,bool isBug) {
            var button=new RadioButton {Text=text,Appearance=Appearance.Button,FlatStyle=FlatStyle.Flat,
                TextAlign=ContentAlignment.MiddleCenter,Cursor=Cursors.Hand,Font=FontAt(15,true),BackColor=surface,
                Padding=new Padding(Px(24),0,0,0)};
            button.FlatAppearance.BorderSize=0;
            button.FlatAppearance.CheckedBackColor=Color.FromArgb(75,65,38);
            button.FlatAppearance.MouseOverBackColor=Color.FromArgb(72,68,60);
            button.CheckedChanged+=delegate { button.ForeColor=button.Checked?Gold:Light; };
            button.Paint+=delegate(object sender,PaintEventArgs e) {
                var g=e.Graphics;
                g.SmoothingMode=SmoothingMode.AntiAlias;
                g.TranslateTransform(button.Width/2f-TextRenderer.MeasureText(text,button.Font).Width/2f-Px(7),button.Height/2f);
                g.ScaleTransform(zoom,zoom);
                using(var p=new Pen(button.Checked?Gold:Muted,1.65f){StartCap=LineCap.Round,EndCap=LineCap.Round}) {
                    if(isBug) {
                        DrawBug(g,p);
                    } else {
                        g.DrawArc(p,-6,-9,12,12,125,290);
                        g.DrawLine(p,-3.5f,2,-3,4);
                        g.DrawLine(p,3.5f,2,3,4);
                        g.DrawLine(p,-3,4,3,4);
                        g.DrawLine(p,-2,7,2,7);
                    }
                }
            };
            return Place(button,x,85,224,46,12);
        }
        internal FeedbackWindow(float scale,Rectangle area,string report=null,DateTime? when=null,bool previous=false) {
            crash=when;
            snapshot=report;
            int height=crash.HasValue?310:540;
            zoom=Math.Min(scale,Math.Min((area.Width-16)/512f,(area.Height-16)/(float)height));
            AutoScaleMode=AutoScaleMode.None;
            FormBorderStyle=FormBorderStyle.None;
            StartPosition=FormStartPosition.Manual;
            ShowInTaskbar=crash.HasValue;
            if(crash.HasValue) Icon=Desktop.Branding.App;
            DoubleBuffered=true;
            Text=crash.HasValue?"Отчёт о сбое":"Обратная связь"; BackColor=Ink; ForeColor=Light;
            ClientSize=new Size(Px(512),Px(height));
            Location=new Point(area.Left+(area.Width-Width)/2,area.Top+(area.Height-Height)/2);
            RoundPixels(this,Px(38));
            var title=Place(Caption(Text,23,true,Light),76,18,330,42);
            title.Cursor=Cursors.SizeAll;
            title.MouseDown+=delegate(object s,MouseEventArgs e) {
                if(e.Button==MouseButtons.Left) dragOrigin=new Point(Cursor.Position.X-Left,Cursor.Position.Y-Top);
            };
            title.MouseMove+=delegate(object s,MouseEventArgs e) {
                if(e.Button==MouseButtons.Left && title.Capture)
                    Location=new Point(Cursor.Position.X-dragOrigin.X,Cursor.Position.Y-dragOrigin.Y);
            };
            var close=Place(ActionButton("×",surface,Muted,22),450,21,34,34,17);
            close.AccessibleName="Закрыть";
            close.Click+=delegate { Close(); };
            if(crash.HasValue) {
                Place(Caption(previous?"В прошлый раз SR Desktop закрылся неожиданно.":"Приложение неожиданно закрылось.",17,true,Light),28,72,456,30);
                note=Place(Caption("Отправить отчёт разработчику?",17,false,Light),28,102,456,28);
            } else {
                bug=Choice("Баг",28,true);
                idea=Choice("Предложение",260,false);
                bug.Checked=true;
                Place(Caption("Описание",16,true,Light),28,149,275,26);
                count=Place(Caption("0 / 4000",13,false,Muted),318,149,166,26);
                count.TextAlign=ContentAlignment.MiddleRight;
                border=Place(new Panel {BackColor=edge},28,182,456,134,13);
                var box=new Panel {BackColor=Color.FromArgb(32,31,29),Bounds=new Rectangle(Px(1),Px(1),border.Width-2*Px(1),border.Height-2*Px(1))};
                RoundPixels(box,Px(24)); border.Controls.Add(box);
                input=new TextBox {Multiline=true,AcceptsReturn=true,WordWrap=true,MaxLength=4000,
                    AccessibleName="Описание обращения",BorderStyle=BorderStyle.None,Font=FontAt(15),
                    BackColor=box.BackColor,ForeColor=Light,Bounds=new Rectangle(Px(14),Px(12),Px(425),Px(108))};
                prompt=Caption("",15,false,Color.FromArgb(166,161,152));
                prompt.BackColor=input.BackColor; prompt.Cursor=Cursors.IBeam;
                prompt.Size=new Size(Px(414),Px(52));
                prompt.TextAlign=ContentAlignment.TopLeft;
                prompt.Click+=delegate {input.Focus();};
                box.Controls.Add(input);
                box.Controls.Add(prompt); prompt.Location=new Point(Px(16),Px(12)); prompt.BringToFront();
                input.Enter+=delegate {border.BackColor=Gold;};
                input.Leave+=delegate {border.BackColor=edge;};
                input.TextChanged+=delegate {
                    if(note!=null && pending==null) {note.Text=Advice; note.ForeColor=Muted;}
                    prompt.Visible=input.TextLength==0;
                    count.Text=input.TextLength+" / "+input.MaxLength;
                    count.ForeColor=input.TextLength==input.MaxLength?Gold:Muted;
                };
                idea.CheckedChanged+=delegate {UpdatePrompt();};
                UpdatePrompt();
            }
            int top=crash.HasValue?144:332;
            var card=Place(new Panel {BackColor=surface},28,top,456,74,13);
            var archive=Caption(crash.HasValue?Feedback.CrashName(crash.Value)+".zip":"Журнал диагностики",15,true,Light);
            archive.SetBounds(Px(66),Px(12),Px(223),Px(24));
            var info=Caption(crash.HasValue?"Журнал и характеристики ПК":"Параметры ПК, события и ошибки",13,false,Muted);
            info.SetBounds(Px(66),Px(36),Px(253),Px(24));
            var zip=Caption("ZIP",13,true,Gold);
            zip.TextAlign=ContentAlignment.MiddleCenter; zip.BackColor=Color.FromArgb(79,68,39);
            zip.SetBounds(Px(14),Px(16),Px(42),Px(42)); RoundPixels(zip,Px(20));
            preview=ActionButton("Посмотреть",Color.FromArgb(71,68,62),Light,13);
            preview.SetBounds(Px(331),Px(19),Px(111),Px(36)); RoundPixels(preview,Px(18));
            preview.Click+=ShowPreview;
            card.Controls.AddRange(new Control[]{archive,info,zip,preview});
            if(!crash.HasValue) note=Place(Caption(Advice,13,false,Muted),28,top+78,456,50);
            cancel=Place(ActionButton(crash.HasValue?"Не отправлять":"Отмена",surface,Light,15),28,height-75,142,48,13);
            send=Place(ActionButton(crash.HasValue?"Отправить отчёт":"Отправить с журналом",Gold,Ink,16),182,height-75,302,48,13);
            send.Click+=Submit;
            cancel.Click+=delegate { Close(); };
            CancelButton=cancel;
            if(crash.HasValue) ActiveControl=cancel;
            else Shown+=delegate {input.Focus();};
        }
        void UpdatePrompt() {
            prompt.Text=bug.Checked?"Что произошло? Опишите, что вы делали и какого результата ожидали.":"Что вы хотите изменить и как это поможет в работе?";
        }
        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);
            var g=e.Graphics;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            if(crash.HasValue) {
                g.DrawIcon(Icon,new Rectangle(Px(28),Px(21),Px(36),Px(36)));
                return;
            }
            g.ScaleTransform(zoom,zoom);
            using(var fill=new SolidBrush(Gold)) g.FillEllipse(fill,28,21,36,36);
            using(var p=new Pen(Ink,1.8f){LineJoin=LineJoin.Round}) {
                g.DrawArc(p,36,30,20,17,132,323);
                g.DrawLines(p,new[]{new Point(39,45),new Point(38,49),new Point(45,47)});
                using(var dark=new SolidBrush(Ink)) for(int x=41;x<=49;x+=4) g.FillEllipse(dark,x,38,2,2);
            }
        }
        void ShowPreview(object sender,EventArgs e) {
            if(!crash.HasValue) snapshot=DesktopLog.Report();
            using(var view=new Form {Text="Журнал для отправки",StartPosition=FormStartPosition.CenterParent,
                ClientSize=new Size(Px(510),Px(390)),ShowInTaskbar=false}) {
                view.Controls.Add(new TextBox {Text=snapshot,ReadOnly=true,Multiline=true,WordWrap=false,
                    ScrollBars=ScrollBars.Both,Dock=DockStyle.Fill,Font=FontAt(13),BackColor=Ink,ForeColor=Light});
                view.ShowDialog(this);
            }
        }
        protected override void OnFormClosing(FormClosingEventArgs e) {
            if(pending!=null && e.CloseReason==CloseReason.UserClosing) { e.Cancel=true; pending.Cancel(); }
            base.OnFormClosing(e);
        }
        async void Submit(object sender,EventArgs args) {
            if(pending!=null) return;
            string detail=crash.HasValue?Feedback.CrashName(crash.Value):input.Text.Trim();
            note.ForeColor=Gold;
            if(detail.Length==0) {input.Focus(); note.Text="Заполните описание обращения."; return;}
            string kind=(crash.HasValue || bug.Checked)?"Баг":"Предложение",report=snapshot??DesktopLog.Report();
            pending=new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var token=pending.Token;
            send.Enabled=preview.Enabled=false;
            if(!crash.HasValue) bug.Enabled=idea.Enabled=input.Enabled=false;
            cancel.Text="Прервать"; send.Text="Отправляем…";
            note.Text="";
            long id=0;
            try {
                id=await Task.Run(()=>Feedback.Send(kind,detail,report,token,crash:crash));
            } catch(Feedback.Problem ex) { note.Text=crash.HasValue?"Не удалось подтвердить отправку отчёта.":ex.Message; }
              catch(OperationCanceledException) { note.Text=crash.HasValue?"Отправка прервана.":"Отправка прервана. Перед повтором уточните, дошло ли обращение."; }
              catch(Exception ex) {
                DesktopLog.Event("feedback failed hr="+ex.HResult);
                note.Text=crash.HasValue?"Не удалось подтвердить отправку отчёта.":"Не удалось подтвердить отправку. Проверьте интернет и уточните, дошло ли обращение.";
            } finally {
                pending.Dispose(); pending=null;
                if(!IsDisposed) {
                    send.Enabled=preview.Enabled=true;
                    if(!crash.HasValue) bug.Enabled=idea.Enabled=input.Enabled=true;
                    cancel.Text=crash.HasValue?"Закрыть":"Отмена";
                    send.Text=crash.HasValue?"Отправить ещё раз":"Отправить с журналом";
                }
            }
            if(id>0) {
                MessageBox.Show(this,"Спасибо! Обращение № "+id+" отправлено.",Text,MessageBoxButtons.OK,MessageBoxIcon.Information);
                DialogResult=DialogResult.OK;
            }
        }
    }
}
