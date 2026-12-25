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
        if (args is ["--sensors", var pipe]) return ExtraSensorsHelper.Run(pipe);

        // Kurulum ve güncelleme olaylarını Velopack karşılar; her şeyden önce çalışmalı.
        VelopackApp.Build().Run();

        if (args is ["--selftest", var file]) return SelfTest(file);
        var smoke = args is ["--smoke", var png] ? png : null;

        using var single = new Mutex(true, "KankoPCHardware.SingleInstance", out var first);
        if (!first)
        {
            MessageBox.Show("Kanko PC Hardware zaten açık.", "Kanko PC Hardware");
            return 0;
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(smoke));
        return 0;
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

            using var hub = new SensorHub();
            hub.Read();
            Thread.Sleep(1200);
            var sample = hub.Read();
            var inventory = Inventory.Collect();
            File.WriteAllText(file, JsonSerializer.Serialize(new { sample, inventory, errors = Log.Recent }, new JsonSerializerOptions(Json) { WriteIndented = true }));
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
