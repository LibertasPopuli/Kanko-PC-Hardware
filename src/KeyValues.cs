using Kanko.Sensors;

namespace Kanko;

/// <summary>Tepsi, mini pencere ve oyun raporunun kullandığı başlıca değerler.</summary>
record KeyValues(double CpuLoad, double? CpuTemp, double? GpuLoad, double? GpuTemp, double? GpuPower, double MemPercent, double MemUsedGb,
    double? CpuPower = null, double? BoardTemp = null, double? Fps = null)
{
    public static KeyValues From(Sample s)
    {
        var gpu = s.Gpus.MaxBy(g => g.Sensors.Count)?.Sensors; // birden fazla kart varsa genelde harici olan
        var cpu = s.Extra?.FirstOrDefault(h => h.Kind == "cpu")?.Sensors;
        return new(s.Cpu.Load,
            Pick(cpu, "Temperature", "tctl/tdie", "tdie", "cpu package", "core max", "core average") is > 0 and var t ? t : null,
            Pick(gpu, "Load", "gpu core", "d3d 3d"), Pick(gpu, "Temperature", "gpu core", "core", "gpu"),
            Pick(gpu, "Power", "gpu package", "package", "gpu", "core"),
            s.Mem.Total > 0 ? 100.0 * s.Mem.Used / s.Mem.Total : 0, s.Mem.Used / (double)(1L << 30),
            Pick(cpu, "Power", "package") is > 0 and var p ? p : null, Board(s));
    }

    static double? Board(Sample s)
    {
        var parts = s.Extra?.Where(h => h.Kind == "board").ToList() ?? [];
        foreach (var h in parts) if (Pick(h.Sensors, "Temperature", "motherboard", "system") is > 5 and < 120 and var v) return v;
        // Adları tanımlanmamış ASUS kartlarında Nuvoton NCT679x'in üçüncü girişi anakart sensörüdür.
        return Pick(parts.FirstOrDefault(h => h.Name.Contains("NCT679"))?.Sensors, "Temperature", "temperature #3") is > 5 and < 120 and var n ? n : null;
    }

    public static double? Pick(List<GpuSensor>? sensors, string type, params string[] names)
    {
        foreach (var n in names)
            if (sensors?.FirstOrDefault(s => s.Type == type && s.Name.Contains(n, StringComparison.OrdinalIgnoreCase)) is { } hit) return hit.Value;
        return null;
    }
}
