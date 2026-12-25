using Kanko.Sensors;

namespace Kanko;

/// <summary>Tepsi, mini pencere ve oyun raporunun kullandığı başlıca değerler.</summary>
record KeyValues(double CpuLoad, double? CpuTemp, double? GpuLoad, double? GpuTemp, double? GpuPower, double MemPercent, double MemUsedGb)
{
    public static KeyValues From(Sample s)
    {
        var gpu = s.Gpus.MaxBy(g => g.Sensors.Count)?.Sensors; // birden fazla kart varsa genelde harici olan
        var cpu = s.Extra?.FirstOrDefault(h => h.Kind == "cpu")?.Sensors;
        return new(s.Cpu.Load,
            Pick(cpu, "Temperature", "tctl/tdie", "tdie", "cpu package", "core max", "core average") is > 0 and var t ? t : null,
            Pick(gpu, "Load", "gpu core", "d3d 3d"), Pick(gpu, "Temperature", "gpu core", "core", "gpu"),
            Pick(gpu, "Power", "gpu package", "package", "gpu", "core"),
            s.Mem.Total > 0 ? 100.0 * s.Mem.Used / s.Mem.Total : 0, s.Mem.Used / (double)(1L << 30));
    }

    static double? Pick(List<GpuSensor>? sensors, string type, params string[] names)
    {
        foreach (var n in names)
            if (sensors?.FirstOrDefault(s => s.Type == type && s.Name.Contains(n, StringComparison.OrdinalIgnoreCase)) is { } hit) return hit.Value;
        return null;
    }
}
