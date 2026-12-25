using System.Runtime.InteropServices;

namespace Kanko.Documents;

/// <summary>Bilgisayarda kurulu Microsoft Word'e iş yaptırır. Belge salt okunur açılır, makrolar çalışmaz.</summary>
static class WordApp
{
    public const int Pdf = 17, Docx = 16;
    static readonly SemaphoreSlim One = new(1, 1);
    static readonly Lazy<Type?> App = new(() => Log.Try<Type?>("Word", null, () => Type.GetTypeFromProgID("Word.Application")));
    public static bool Available => App.Value is not null;

    /// <summary>Başarısızsa ConvertException atar.</summary>
    public static async Task Save(string from, string to, int format)
    {
        if (!await One.WaitAsync(TimeSpan.FromSeconds(5))) throw new ConvertException("Word önceki işi hâlâ bitirmedi.");
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { Run(from, to, format); done.SetResult(); }
            catch (Exception e) { Log.Error("Word", e); done.SetException(new ConvertException("Word bu dosyayı açamadı.")); }
            finally { One.Release(); }
        }) { IsBackground = true, Name = "Word" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await done.Task.WaitAsync(TimeSpan.FromMinutes(3)); }
        catch (TimeoutException) { throw new ConvertException("Word yanıt vermedi. Ekranda bir Word sorusu açık kalmış olabilir."); }
    }

    static void Run(string from, string to, int format)
    {
        dynamic app = Activator.CreateInstance(App.Value!)!;
        try
        {
            app.Visible = false;
            app.DisplayAlerts = 0;
            app.AutomationSecurity = 3; // makrolar kapalı
            // Yanlış bir parola verilir ki parolalı belgede gizli bir soru penceresi beklemesin, hata dönsün.
            dynamic doc = app.Documents.Open(FileName: from, ConfirmConversions: false, ReadOnly: true, AddToRecentFiles: false, PasswordDocument: "?", Visible: false, NoEncodingDialog: true);
            try
            {
                if (format == Pdf) doc.ExportAsFixedFormat(OutputFileName: to, ExportFormat: Pdf, OpenAfterExport: false);
                else doc.SaveAs2(FileName: to, FileFormat: format, AddToRecentFiles: false);
            }
            finally { doc.Close(SaveChanges: 0); Marshal.FinalReleaseComObject(doc); }
        }
        finally
        {
            // Kullanıcı bu sırada bir belge açtıysa Word aynı pencereyi kullanmış olabilir; onu kapatma.
            try { if (app.Documents.Count == 0) app.Quit(SaveChanges: 0); else app.Visible = true; }
            catch (COMException) { }
            Marshal.FinalReleaseComObject(app);
        }
    }
}
