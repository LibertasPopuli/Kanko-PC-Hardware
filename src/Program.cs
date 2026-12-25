using System.Text.Json;
using Kanko.Sensors;
using Kanko.Sensors.Battery;
using Velopack;

namespace Kanko;

static class Program
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    [STAThread]
    static int Main(string[] args)
    {
        // Yönetici izniyle açılan yardımcı süreç; arayüz ve güncelleme sistemiyle işi yoktur.
        if (args is ["--sensors", var pipe, var features]) return ExtraSensorsHelper.Run(pipe, features);
        if (args is ["--fps-test", var fpsFile]) return FpsTest(fpsFile);

        // Kurulum ve güncelleme olaylarını Velopack karşılar; her şeyden önce çalışmalı.
        VelopackApp.Build().OnBeforeUninstallFastCallback(_ => Settings.Autostart = false).Run();

        if (args is ["--selftest", var file]) return SelfTest(file);
        var smoke = args is ["--smoke", var png] ? png : null;

        using var single = new Mutex(true, "KankoPCHardware.SingleInstance", out var first);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, "KankoPCHardware.Show");
        if (!first)
        {
            AllowSetForegroundWindow(-1);
            show.Set(); // zaten açık olan pencereyi öne getir
            return 0;
        }
        ApplicationConfiguration.Initialize();
        // Tepsi kapalıyken gizli başlamak uygulamayı ulaşılmaz yapar.
        var hidden = smoke is not null || args.Contains("--tray") && Settings.Load().Tray;
        Application.Run(new MainForm(hidden, smoke, show));
        return 0;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int process);

    /// <summary>Otomatik test: birkaç saniye kare sayar, süreç numarasına göre sonuçları yazar.</summary>
    static int FpsTest(string file)
    {
        try
        {
            using var counter = new FpsCounter();
            Thread.Sleep(6000);
            File.WriteAllLines(file, counter.Read().Select(x => $"{x.Key} {x.Value:0}"));
            return 0;
        }
        catch (Exception e) { File.WriteAllText(file + ".error.txt", e.ToString()); return 1; }
    }

    static void TestLogic()
    {

        // 10 dakikalık oyun: 60-80 °C, sabit 180 W
        GameReport? done = null;
        var t = new GameTracker(null, r => done = r ?? done);
        HashSet<string> on = new(StringComparer.OrdinalIgnoreCase) { "CS2", "explorer" }, off = ["explorer"];
        long now = 1_000_000;
        t.Scan(off, [], now);
        Check(t.Active is null, "oyun yokken oturum açılmamalı");
        t.Scan(on, [], now);
        Check(t.Active == "Counter-Strike 2", "oyun adı");
        for (var i = 0; i <= 600; i++) t.Add(new(40, null, 95, i < 300 ? 60 : 80, 180, 50, 16), now + i * 1000);
        t.Scan(off, [], now + 605_000);
        Check(done is null, "tek kayıp taramada bitmemeli");
        t.Scan(off, [], now + 610_000);
        Check(done is { Seconds: 600, GpuTemp.Max: 80, GpuPower.Average: 180, CpuTemp: null } && Math.Abs(done.GpuWh!.Value - 30) < 0.1, "rapor değerleri");
        t.Scan(["ozel"], ["ozel"], now);
        Check(t.Active == "ozel", "eklenen oyun");
        t.Scan(off, [], now + 5000); t.Scan(off, [], now + 10_000);
        Check(t.Reports.Count == 1, "kısa oturum kaydedilmemeli");

        Check(Math.Abs(FpsCounter.Rate([.. Enumerable.Range(0, 145).Select(i => i * 1000 / 144.0)]) - 144) < 0.01, "FPS hesabı");
        var s = new Sample(0, 0, new(40, 5000, []), new(16L << 30, 32L << 30, 0, 0), [], [new(0, 0, 0, 0, 41, ["C:", "D:"])], [new("C:", "", 95, 100)], [], new([900, 0], [40, 40]), null);
        var cat = Widgets.WidgetData.Catalog(s, KeyValues.From(s), [new("Razer Fare", "mouse", 15, false, true)], i => "Arka");
        var cells = Widgets.WidgetData.Cells(cat, ["fps", "cpuLoad", "cpuTemp", "mem", "memGb", "vol:C:", "diskTemp:0", "fan:0", "bat:Razer Fare", "yok"]);
        Check(string.Join("|", cells.Select(c => c.Label + "=" + string.Join(",", c.Values.Select(v => v.Value + v.Level)))) ==
            "FPS=–0|İşlemci=%400|Bellek=%500,16,0 GB0|C: disk=%951|C: D: sıcaklık=41°0|Arka=900 RPM0|Fare=%151", "gösterge içeriği");

        TestBatteries();
        TestClips();
        TestDocuments();
        var q = Razer.Request(0x80);
        Check(q.Length == 91 && q[89] == (0x02 ^ 0x07 ^ 0x80), "Razer sağlama toplamı");
    }

    static void TestClips()
    {
        var folder = Path.Combine(Path.GetTempPath(), "kanko-pano-" + Guid.NewGuid().ToString("N"));
        try
        {
            string pinned, picture;
            using (var c = new Clip.ClipStore(folder, () => { }))
            {
                c.AddText("Müvekkil MÜŞTEKİ Ilgın'da"); c.AddText("https://uyap.gov.tr/a"); c.AddText("  "); c.AddText("Müvekkil MÜŞTEKİ Ilgın'da");
                Check(c.Items.Count == 2 && c.Items[0].Kind == "text" && c.Items[1] is { Kind: "link", Label: "uyap.gov.tr/a" }, "pano yinelenen kayıt");
                Check(c.Find("musteki ilgin").Count == 1 && c.Find("UYAP").Count == 1 && c.Find("yok").Count == 0, "pano araması");
                using var bmp = new Bitmap(800, 400);
                c.AddPicture(Clip.ClipStore.Encode(bmp));
                picture = Directory.GetFiles(folder, "*.img").Single();
                pinned = c.Items[1].Id;
                c.Pin(pinned, true);
            }
            var raw = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(folder, "items.dat")));
            Check(!raw.Contains("vekkil") && !raw.Contains("uyap"), "pano şifreli olmalı");
            using (var c = new Clip.ClipStore(folder, () => { }))
            {
                Check(c.Items.Count == 3 && c.Pinned.Single().Text.StartsWith("Müvekkil") && c.Items[0] is { Width: 800, Label: "Resim 800×400" } && c.Thumbnail(c.Items[0])?.Width == 360, "pano yeniden açılış");
                Thread.Sleep(20);
                c.Expire(0);
                Check(c.Items.Count == 1 && c.Items[0].Id == pinned, "pano süresi");
            }
            Check(!File.Exists(picture), "silinen resim diskte kalmamalı");
            using (var c = new Clip.ClipStore(folder, () => { }))
            {
                for (var i = 0; i < 320; i++) c.AddText("kayıt " + i);
                Check(c.Recent.Count() == 300 && c.Pinned.Count() == 1 && c.Items[0].Text == "kayıt 319", "pano sınırı");
            }
        }
        finally { Log.Try("Sınama klasörü", 0, () => { Directory.Delete(folder, true); return 0; }); }

        Check(Settings.Parse("{}").SeenVersion == "1.4.0" && Settings.Parse("{\"clipPageAdded\":false}").SeenVersion == "1.5.0" && Settings.Parse("{\"clipPageAdded\":true,\"convertPageAdded\":true}").SeenVersion == "1.6.0"
            && Settings.Parse(System.Text.Json.JsonSerializer.Serialize(new Settings { SeenVersion = "1.7.0" }, Json)) is { SeenVersion: "1.7.0", FirstRun: false }, "önceki sürümün anlaşılması");
        var s = new Settings { IslandBig = ["mem", "fps"], Island = true, Pages = [] }.Upgrade();
        Check(s.Pages is [{ Name: "Genel", Items: ["mem", "fps"] }, { Name: "Dönüştür", Items: ["convert"] }] && s.WantsFps, "eski ada ayarı ilk sayfaya taşınmalı");
        s.RemovePage(s.Pages[1].Id);
        Check(s.Upgrade().Pages.Count == 1, "silinen Dönüştür sayfası geri gelmemeli");
        s.AddPage("Pano", "clip"); s.MovePage(s.Pages[1].Id, -1); s.RenamePage("genel", "  Oyun  ");
        Check(string.Join(",", s.Pages.Select(p => p.Name)) == "Pano,Oyun", "ada sayfaları");
        s.RemovePage(s.Pages[0].Id); s.RemovePage("genel");
        Check(s.Pages.Count == 1, "son sayfa silinmemeli");
    }

    static void Check(bool ok, string what) { if (!ok) throw new Exception("Sınama başarısız: " + what); }

    /// <summary>Elimizde olmayan cihazların yerine, belgelenmiş yanıtlarını veren sahte cihazlar koyar.</summary>
    sealed class FakeLink(Func<byte[], byte[]?> answer) : ILink
    {
        readonly Queue<byte[]> _replies = new([[1, 2, 3, 4, 5, 6, 7, 8]]); // araya giren ilgisiz rapor
        public void Send(byte[] report) { if (answer(report) is { } r) { Array.Resize(ref r, Math.Max(r.Length, 20)); _replies.Enqueue(r); } }
        public byte[]? Receive(int milliseconds) { if (_replies.TryDequeue(out var r)) return r; Thread.Sleep(5); return null; }
        public byte[]? GetFeature(byte id, int length) => answer([id]);
        public bool SetFeature(byte[] report) { Send(report); return true; }
    }

    /// <summary>Otomatik testlerde kullanılan küçük dilekçe.</summary>
    public static Documents.Doc SampleDoc()
    {
        using var bmp = new Bitmap(200, 100);
        using (var g = Graphics.FromImage(bmp)) g.Clear(Color.SteelBlue);
        using var png = new MemoryStream();
        bmp.Save(png, System.Drawing.Imaging.ImageFormat.Png);
        var table = new Documents.Table { Columns = [1, 2] };
        table.Rows.Add(new() { Cells = [new() { Down = 2, Paras = [new() { Runs = [new("Birleşik")] }] }, new() { Paras = [new() { Runs = [new("Üst")] }] }] });
        table.Rows.Add(new() { Cells = [new() { Paras = [new() { Runs = [new("Alt")] }] }] });
        table.FillMerged();
        return new()
        {
            PageNumbers = true, Header = [new() { Runs = [new("Örnek Büro")] }],
            Body = [new Documents.Para { Align = Documents.Align.Center, Runs = [new("ÖRNEK MAHKEMESİ'NE") { Bold = true, Size = 14 }] }, new Documents.Para { Runs = [new("DAVACI\t: ğüşıöç İĞÜŞÖÇ") { Underline = true }] },
                new Documents.Para { Align = Documents.Align.Justify, First = 35, Runs = [new(string.Concat(Enumerable.Repeat("Sözleşme uyarınca bedel ödenmemiştir. ", 12)).Trim())] }, table,
                new Documents.Para { Runs = [new("") { Image = new(png.ToArray(), 150, 75) }] }, new Documents.PageBreak(), new Documents.Para { Runs = [new("İkinci sayfa")] }],
        };
    }

    static void TestDocuments()
    {
        string Text(Documents.Doc d) => string.Join("|", d.Text().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        var original = Text(SampleDoc());
        Check(original.Contains("ÖRNEK MAHKEMESİ'NE") && original.Contains("Birleşik") && original.Contains("İkinci sayfa"), "örnek belge");
        var udf = Documents.Udf.Read(Documents.Udf.Write(SampleDoc()));
        Check(Text(udf) == original && udf.PageNumbers && udf.Body.OfType<Documents.PageBreak>().Count() == 1, "UDF gidiş dönüş: " + Text(udf));
        Check(((Documents.Para)udf.Body[0]) is { Align: Documents.Align.Center } p && p.Runs[0] is { Bold: true, Size: 14 } && udf.Body.OfType<Documents.Para>().Any(x => x.Runs.Any(r => r.Image is not null)), "UDF biçimi");
        var docx = Documents.Docx.Read(Documents.Docx.Write(SampleDoc()));
        Check(Text(docx) == original && docx.PageNumbers && docx.Header.Count == 1 && docx.Body.OfType<Documents.Table>().Single().Rows[1].Cells[0].Continued, "Word gidiş dönüş: " + Text(docx));

        using var noise = new Bitmap(1600, 1200);
        var random = new Random(1);
        for (var y = 0; y < 1200; y += 4) for (var x = 0; x < 1600; x += 4) noise.SetPixel(x, y, Color.FromArgb(random.Next(256), random.Next(256), random.Next(256)));
        using var s = new MemoryStream();
        noise.Save(s, System.Drawing.Imaging.ImageFormat.Png);
        var png = s.ToArray();
        foreach (var t in (string[])["jpg", "webp", "tiff"]) Check(Documents.Images.To(Documents.Images.To(png, t)[0], "png").Count == 1, "resim " + t);
        Check(Documents.Images.Shrink(png, 100_000) is { Length: > 1000 and <= 100_000 }, "resim küçültme");
        var one = Documents.Pdf.FromImage(png);
        var two = Documents.Pdf.Merge([one, one]);
        var count = 0;
        Documents.Pdf.ToImages(two, false, (_, n, data) => { count++; using var i = Image.FromStream(new MemoryStream(data)); Check(n == 2 && i.Width > i.Height && i.Width > 1000, "PDF sayfası resmi"); });
        Check(count == 2, "PDF birleştirme");
        var big = Documents.Pdf.FromImage(Documents.Images.To(png, "jpg")[0]);
        Check(Documents.Pdf.Shrink(big, big.Length / 3) is { Reached: true }, "PDF küçültme");
        try { Documents.Pdf.Read(two); Check(false, "taranmış PDF"); } catch (Documents.ConvertException) { }
        try { Documents.Udf.Read([1, 2, 3]); Check(false, "bozuk UDF"); } catch (Documents.ConvertException) { }
        Check(string.Join(",", Documents.Converter.Targets(["a.pdf", "b.PDF"]).Select(t => t.Id)) == "docx,udf,txt,jpg,png,merge,shrink" && Documents.Converter.Targets(["a.docx", "b.jpg"]).Select(t => t.Id).SequenceEqual(["pdf", "merge"]) && Documents.Converter.Targets(["a.exe"]).Count == 0, "dönüşüm seçenekleri");
    }

    static void TestBatteries()
    {
        static Level? Of(int vid, int pid, Func<byte[], byte[]?> answer) => Models.All[(vid, pid)].Single().Read(new FakeLink(answer));
        void Same(Level? got, Level? want, string what) => Check(got == want, $"{what}: {got} yerine {want} olmalı");

        // Tablo: Nova 7 yüzde ve beş adımlı, kapalıyken yok
        Same(Of(0x1038, 0x22A1, q => q[0] == 0xB0 ? [0xB0, 3, 57, 3] : null), new(57, false), "Nova 7");
        Same(Of(0x1038, 0x2202, q => [0xB0, 3, 3, 1]), new(75, true), "Nova 7 adımlı");
        Same(Of(0x1038, 0x22A1, q => [0xB0, 3, 57, 0]), null, "Nova 7 kapalı");
        Same(Of(0x1038, 0x1838, q => q[0] == 0xD2 ? [0xD2, 0x80 | 11] : null), new(50, true), "Aerox 3");
        Same(Of(0x1038, 0x12AD, q => q[1] == 0x14 ? [6, 0x14, 3] : [6, 0x18, 88]), new(88, false), "Arctis 7");
        Same(Of(0x1038, 0x230A, q => [0xB0, 0, 0, 3, 3, 90, 40]), new(40, false), "GameBuds");
        Same(Of(0x1B1C, 0x0A55, q => [0x64, 0, 0x80 | 66, 0xB1, 1]), new(66, false), "Corsair Void");
        Same(Of(0x03F0, 0x05B7, q => q[1] == 0x89 ? [0x66, 0x89, 0x0F, 0xA0, 73] : [0x66, 0x8A, 1]), new(73, true), "HyperX Cloud III");
        Same(Of(0x03F0, 0x05B7, q => [0x66, q[1], 0, 0, 0]), null, "HyperX kapalı");
        Same(Of(0x03F0, 0x098D, q => q[2] switch { 3 => [0x21, 0xBB, 3, 2], 0x0B => [0x21, 0xBB, 0x0B, 81], _ => [0x21, 0xBB, 0x0C, 0] }), new(81, false), "Cloud Alpha");
        Same(Of(0x0ECB, 0x205C, q => q[0] == 0x68 ? [0x68, 1] : [0x49, 44]), new(44, false), "JBL 610");
        Same(Of(0x0ECB, 0x2125, q => [0x86, 0, 0xDD, 1, 0, 1, 0, 0, 0, 0, 0, 0x0D, 0, 1, 0, 0x80 | 70]), new(70, true), "JBL 650");
        Same(Of(0x0ECB, 0x2125, q => null), null, "yanıtsız cihaz");
        Check(Models.All.All(g => g.Count() == 1), "tabloda yinelenen cihaz");

        // Logitech: 2. yuvada fare, 1. yuva boş
        var name = "G PRO X SUPERLIGHT"u8.ToArray();
        var logitech = new FakeLink(q =>
        {
            if (q[1] == 1) return [0x10, 1, 0x8F, q[2], q[3], 9, 0];
            byte[]? data = (q[2], q[3] >> 4, q[4] << 8 | q[5]) switch
            {
                (0, 0, 0x1004) => [6], (0, 0, 0x0005) => [3], (0, _, _) => [0],
                (6, 1, _) => [83, 8, 0], (3, 0, _) => [(byte)name.Length], (3, 1, _) => name[q[4]..Math.Min(q[4] + 16, name.Length)], (3, 2, _) => [3], _ => null,
            };
            return data is null ? null : [0x11, q[1], q[2], q[3], .. data];
        });
        Check(new Logitech(logitech, null).ReadSlot(1) is null, "boş Logitech yuvası");
        Check(new Logitech(logitech, null).ReadSlot(2) is { Name: "Logitech G PRO X SUPERLIGHT", Kind: "mouse", Percent: 83, Charging: false, Online: true }, "Logitech faresi");
        Same(Logitech.Parse(0x1001, [0x0E, 0xE3, 0]), new(50, false, true), "Logitech voltajı");

        // Corsair alıcısı: 1. yuvada fare, 2. yuvada klavye. Kulaklık yanıtında ek rapor numarası var.
        var corsair = Corsair.ReadDevice(new FakeLink(q =>
        {
            var v = (q[0], q[2]) switch { (8, 0x36) => 6, (9, 0x0F) => 640, (9, 0x10) => 2, (9, 0x12) => 0x1BD6, (10, 0x0F) => 1000, (10, 0x10) => 1, (10, 0x12) => 0x1BAB, _ => -1 };
            return v < 0 ? null : [(byte)(q[0] - 8), 2, 0, (byte)v, (byte)(v >> 8)];
        }), 0x1BDC);
        Check(string.Join("|", corsair.Select(b => $"{b.Name} {b.Kind} {b.Percent} {b.Charging}")) == "Corsair M65 RGB Ultra Wireless mouse 64 False|Corsair K100 Air Wireless keyboard 100 True", "Corsair alıcısı");
        var virtuoso = Corsair.ReadDevice(new FakeLink(q => q[1] != 9 ? null : q[3] == 0x0F ? [1, 1, 2, 0, 0x20, 3] : q[3] == 0x10 ? [1, 1, 2, 0, 2, 0] : [1, 1, 2, 5, 0, 0]), 0x0A64);
        Check(virtuoso is [{ Percent: 80, Kind: "headset", Charging: false }], "Corsair kulaklığı");

        var pad = new byte[64]; pad[0] = 1; pad[53] = 0x17;
        var sense = new FakeLink(q => pad); sense.Send([]);
        Same(Controllers.ReadSony(sense, true, false), new(70, true), "DualSense");

        // Bağlı Samsung kulaklık (pil alt kayıtta), bağlı ama pilsiz hoparlör, eşleşmiş ama bağlı olmayan JBL
        var bt = Bluetooth.Group([
            new(@"BTHENUM\DEV_A1B2C3D4E5F6\8&1&0&BLUETOOTHDEVICE_A1B2C3D4E5F6", "Galaxy Buds3 Pro", null, true, 0x240404),
            new(@"BTHENUM\{0000111E-0000-1000-8000-00805F9B34FB}_VID&00010075_PID&A013\8&1&0&A1B2C3D4E5F6_C00000000", "Galaxy Buds3 Pro Hands-Free", 70, null, null),
            new(@"BTHENUM\DEV_111111111111\8&1&0&BLUETOOTHDEVICE_111111111111", "Salon", null, true, 0x240414),
            new(@"BTHENUM\DEV_222222222222\8&1&0&BLUETOOTHDEVICE_222222222222", "JBL Tune", 40, false, 0x240404)]);
        Check(string.Join("|", bt.Select(b => $"{b.Name} {b.Kind} {b.Percent}")) == "Galaxy Buds3 Pro headset 70|Salon speaker ", "Bluetooth");
        Check(Batteries.LooksWireless("Acme 2.4G Receiver") && !Batteries.LooksWireless("USB Bluetooth Dongle") && !Batteries.LooksWireless("Gaming Keyboard"), "kablosuz adı");
        Check(Batteries.Merge([new("A", "mouse", 50, false, false), new("A", "mouse", 60, true, true)]) is [{ Percent: 60 }], "aynı cihaz");
    }

    /// <summary>Arayüz açmadan bütün okuyucuları çalıştırıp sonucu dosyaya yazar.</summary>
    static int SelfTest(string file)
    {
        try
        {
            var report = new byte[32];
            report[0] = 1; report[1] = 40; report[11] = 0xDC; report[12] = 0x05; report[29] = 0x10; report[30] = 0x0E;
            var parsed = ArcticFans.Parse(report) ?? throw new Exception("Fan raporu çözülemedi");
            if (parsed.Rpm[0] != 1500 || parsed.Rpm[9] != 3600 || parsed.Pct[0] != 40) throw new Exception("Fan raporu yanlış çözüldü");

            TestLogic();
            using var hub = new SensorHub();
            hub.Read();
            Thread.Sleep(1200);
            var sample = hub.Read();
            var inventory = Inventory.Collect();
            File.WriteAllText(file, JsonSerializer.Serialize(new { sample, inventory, batteries = Batteries.Read(), errors = Log.Recent }, new JsonSerializerOptions(Json) { WriteIndented = true }));
            if (sample.Cpu.Cores.Count == 0) throw new Exception("CPU çekirdekleri okunamadı");
            if (sample.Mem.Total == 0) throw new Exception("Bellek okunamadı");
            if (inventory.Count == 0) throw new Exception("Donanım listesi boş");
            return 0;
        }
        catch (Exception e)
        {
            File.WriteAllText(file + ".error.txt", e.ToString());
            return 1;
        }
    }
}

/// <summary>Bir okuyucu çalışmazsa uygulama durmaz; hata bir kez kaydedilir.</summary>
static class Log
{
    static readonly HashSet<string> Seen = [];
    public static List<string> Recent { get { lock (Seen) return [.. Seen]; } }

    public static void Error(string where, Exception e)
    {
        lock (Seen) if (Seen.Count < 200) Seen.Add($"{where}: {e.GetType().Name}: {e.Message}");
    }

    public static T Try<T>(string where, T fallback, Func<T> read)
    {
        try { return read(); }
        catch (Exception e) { Error(where, e); return fallback; }
    }
}
