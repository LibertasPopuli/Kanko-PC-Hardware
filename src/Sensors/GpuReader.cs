using LibreHardwareMonitor.Hardware;

namespace Kanko.Sensors;

record GpuSensor(string Id, string Type, string Name, double Value);
record GpuSample(string Id, string Name, List<GpuSensor> Sensors);

/// <summary>
/// Ekran kartını üreticinin kendi arayüzleriyle (NVAPI, NVML, ADL) okur.
/// Kütüphanenin yalnızca GPU bölümü açıktır; sürücü isteyen CPU ve anakart bölümleri kapalıdır.
/// </summary>
sealed class GpuReader : IDisposable
{
    readonly Computer? _computer;

    public GpuReader()
    {
        try
        {
            _computer = new Computer { IsGpuEnabled = true };
            _computer.Open();
        }
        catch (Exception e) { Log.Error("GPU açılışı", e); _computer = null; }
    }

    public List<GpuSample> Read() => Log.Try("GPU", new List<GpuSample>(), () =>
    {
        var list = new List<GpuSample>();
        foreach (var hw in _computer?.Hardware ?? [])
        {
            hw.Update();
            list.Add(new(hw.Identifier.ToString(), hw.Name, [.. hw.Sensors
                .Where(s => s.Value is { } v && float.IsFinite(v))
                .Select(s => new GpuSensor(s.Identifier.ToString(), s.SensorType.ToString(), s.Name, s.Value!.Value))]));
        }
        return list;
    });

    public void Dispose() => Log.Try("GPU kapanışı", 0, () => { _computer?.Close(); return 0; });
}
