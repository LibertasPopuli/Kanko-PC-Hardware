using System.Globalization;
using Kanko.Sensors;

namespace Kanko.Widgets;

/// <summary>Bir göstergeye eklenebilen tek bir değer. Name, seçim listesinde parçanın başlığı altında görünür. Sensors: ek sensörler açıkken okunur. Level: 0 normal, 1 dikkat, 2 yüksek.</summary>
record WidgetItem(string Key, string Group, string Label, string Short, string Name, string? Value, int Level = 0, bool Sensors = false);
record Cell(string Label, string Short, List<WidgetItem> Values);

static class WidgetData
{
    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    public const string Fps = "fps", Clip = "clip", Convert = "convert";

    static string? F(double? v, string unit, string before = "", int digits = 0) => v is { } x && double.IsFinite(x) ? before + x.ToString("N" + digits, Tr) + unit : null;
    static int Heat(double? v, double warm, double hot) => v >= hot ? 2 : v >= warm ? 1 : 0;

    public static string Bytes(double v)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var i = 0;
        while (v >= 1000 && i < 4) { v /= 1024; i++; }
        return v.ToString(i > 0 && v < 100 ? "N1" : "N0", Tr) + " " + units[i];
    }

    /// <summary>Şu anda seçilebilen bütün değerler, gösterilecekleri sırayla.</summary>
    public static List<WidgetItem> Catalog(Sample s, KeyValues k, List<BatterySample> batteries, Func<int, string> fanName)
    {
        var gpu = s.Gpus.MaxBy(g => g.Sensors.Count)?.Sensors;
        double? vram = KeyValues.Pick(gpu, "SmallData", "gpu memory used", "dedicated memory used"), gpuFan = KeyValues.Pick(gpu, "Fan", "fan");
        var list = new List<WidgetItem>
        {
            new(Clip, "tool", "Pano", "Pano", "Pano", null), // değer değil araçtır, pencereler kendisi çizer
            new(Convert, "tool", "Dönüştür", "Dönüştür", "Dönüştür", null),
            new(Fps, "fps", "FPS", "FPS", "FPS", F(k.Fps, "")),
            new("cpuTemp", "cpu", "İşlemci", "CPU", "Sıcaklık", F(k.CpuTemp, "°"), Heat(k.CpuTemp, 80, 92), true),
            new("cpuLoad", "cpu", "İşlemci", "CPU", "Kullanım", F(k.CpuLoad, "", "%")),
            new("cpuPower", "cpu", "İşlemci", "CPU", "Güç", F(k.CpuPower, " W"), 0, true),
            new("cpuClock", "cpu", "İşlemci", "CPU", "Hız", F(s.Cpu.Clock / 1000, " GHz", "", 2)),
            new("gpuTemp", "gpu", "Ekran kartı", "GPU", "Sıcaklık", F(k.GpuTemp, "°"), Heat(k.GpuTemp, 70, 84)),
            new("gpuLoad", "gpu", "Ekran kartı", "GPU", "Kullanım", F(k.GpuLoad, "", "%")),
            new("gpuPower", "gpu", "Ekran kartı", "GPU", "Güç", F(k.GpuPower, " W")),
            new("vram", "gpu", "Ekran kartı", "GPU", "Bellek", F(vram / 1024, " GB", "", 1)),
            new("gpuFan", "gpu", "Ekran kartı", "GPU", "Fan", F(gpuFan, " RPM")),
            new("mem", "mem", "Bellek", "RAM", "Yüzde", F(k.MemPercent, "", "%"), Heat(k.MemPercent, 80, 92)),
            new("memGb", "mem", "Bellek", "RAM", "Miktar", F(k.MemUsedGb, " GB", "", 1)),
            new("boardTemp", "board", "Anakart", "Anakart", "Sıcaklık", F(k.BoardTemp, "°"), Heat(k.BoardTemp, 55, 70), true),
            new("netDown", "net", "İnternet", "Ağ", "İndirme", "↓ " + Bytes(s.Net.Sum(n => n.Down)) + "/sn"),
            new("netUp", "net", "İnternet", "Ağ", "Yükleme", "↑ " + Bytes(s.Net.Sum(n => n.Up)) + "/sn"),
        };
        foreach (var v in s.Volumes.Where(v => v.Total > 0))
        {
            var full = 100.0 * v.Used / v.Total;
            list.Add(new("vol:" + v.Letter, "vol:" + v.Letter, $"{v.Letter} disk", v.Letter, "Doluluk", F(full, "", "%"), Heat(full, 90, 97)));
            list.Add(new("free:" + v.Letter, "vol:" + v.Letter, $"{v.Letter} disk", v.Letter, "Boş alan", Bytes(v.Total - v.Used) + " boş", Heat(full, 90, 97)));
        }
        foreach (var d in s.Disks.Where(d => d.Temp is not null))
        {
            var letters = d.Letters.Length > 0 ? string.Join(" ", d.Letters) : $"Harfsiz disk {d.Index}"; // markası Donanım sayfasında yazıyor
            list.Add(new("diskTemp:" + d.Index, "disk:" + d.Index, $"{letters} sıcaklık", letters, letters, F(d.Temp, "°"), Heat(d.Temp, 60, 72)));
        }
        for (var i = 0; i < (s.Fans?.Rpm.Length ?? 0); i++)
            list.Add(new("fan:" + i, "fan:" + i, fanName(i), fanName(i), fanName(i), s.Fans!.Rpm[i] > 0 ? F(s.Fans.Rpm[i], " RPM") : "Duruyor"));
        foreach (var b in batteries.Where(b => b.Percent is not null || !b.Online)) // pilini hiç bildirmeyen cihaz seçeneklerde yer kaplamasın
        {
            var name = b.Name.Split(' ', 2) is [_, var model] ? model : b.Name; // marka adı olmadan kısa kalsın
            list.Add(new("bat:" + b.Name, "bat:" + b.Name, name, KindName(b.Kind), name,
                b.Percent is { } p ? F(p, b.Charging ? " şarjda" : b.Online ? "" : " uykuda", "%") : null, b is { Percent: <= 20, Charging: false } ? 1 : 0));
        }
        return list;
    }

    static string KindName(string kind) => kind switch { "mouse" => "Fare", "keyboard" => "Klavye", "headset" => "Kulaklık", "gamepad" => "Kol", "speaker" => "Hoparlör", "phone" => "Telefon", _ => "Pil" };

    /// <summary>Seçilen değerleri donanıma göre gruplar. Okunamayan değer yer kaplamaz; FPS oyun yokken "–" görünür.</summary>
    public static List<Cell> Cells(List<WidgetItem> catalog, IReadOnlyCollection<string> keys) =>
        [.. catalog.Where(i => keys.Contains(i.Key) && (i.Value is not null || i.Key == Fps))
            .Select(i => i.Value is null ? i with { Value = "–" } : i)
            .GroupBy(i => i.Group).Select(g => new Cell(g.First().Label, g.First().Short, [.. g]))];
}
