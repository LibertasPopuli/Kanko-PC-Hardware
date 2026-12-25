using System.Text.Json;
using Kanko.Sensors;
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
        static void Check(bool ok, string what) { if (!ok) throw new Exception("Sınama başarısız: " + what); }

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
        var s = new Sample(0, 0, new(40, 5000, []), new(16L << 30, 32L << 30, 0, 0), [], [], [new("C:", "", 95, 100)], [], new([900, 0], [40, 40]), null);
        var cat = Widgets.WidgetData.Catalog(s, KeyValues.From(s), [new("Razer Fare", "mouse", 15, false, true)], i => "Disk", i => "Arka");
        var cells = Widgets.WidgetData.Cells(cat, ["fps", "cpuLoad", "cpuTemp", "mem", "memGb", "vol:C:", "fan:0", "bat:Razer Fare", "yok"]);
        Check(string.Join("|", cells.Select(c => c.Label + "=" + string.Join(",", c.Values.Select(v => v.Value + v.Level)))) ==
            "FPS=–0|İşlemci=%400|Bellek=%500,16,0 GB0|C: disk=%951|Arka=900 RPM0|Fare=%151", "gösterge içeriği");

        var q = Batteries.RazerRequest(0x80);
        Check(q.Length == 91 && q[89] == (0x02 ^ 0x07 ^ 0x80), "Razer sağlama toplamı");
        Check(Batteries.ParseHyperX([0x66, 0x89, 0x0F, 0xA0, 73]) == 73 && Batteries.ParseHyperX([0x66, 0x89, 0, 0, 0]) is null, "HyperX yanıtı");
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
