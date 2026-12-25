using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace Kanko.Sensors;

record CoreLoad(string Id, double Load, double Clock);
record CpuSample(double Load, double Clock, List<CoreLoad> Cores);
record MemSample(ulong Used, ulong Total, ulong CommitUsed, ulong CommitTotal);
record DiskSample(int Index, double Read, double Write, double Active, int? Temp, string[] Letters);
record VolumeSample(string Letter, string Label, long Used, long Total);
record NetSample(string Id, string Name, string Device, double Down, double Up, long LinkSpeed);
record Sample(long Time, long UptimeMs, CpuSample Cpu, MemSample Mem, List<GpuSample> Gpus, List<DiskSample> Disks,
    List<VolumeSample> Volumes, List<NetSample> Net, FanSample? Fans, List<HwSample>? Extra);

/// <summary>
/// Bütün okuyucuları bir araya getirir. Buradakilerin hiçbiri çekirdek sürücüsü yüklemez,
/// yönetici izni istemez veya donanım ayarı değiştirmez.
/// </summary>
sealed class SensorHub : IDisposable
{
    readonly PdhQuery? _pdh;
    readonly nint _load, _perf, _freq, _read, _write, _idle;
    readonly GpuReader _gpu = new();
    readonly ArcticFans _fans = new();
    readonly Dictionary<string, (long Rx, long Tx, long At)> _net = [];

    readonly Func<List<HwSample>?>? _extra;

    public SensorHub(Func<List<HwSample>?>? extra = null)
    {
        _extra = extra;
        try
        {
            _pdh = new PdhQuery();
            _load = _pdh.Add(@"\Processor Information(*)\% Processor Utility");
            _perf = _pdh.Add(@"\Processor Information(*)\% Processor Performance");
            _freq = _pdh.Add(@"\Processor Information(*)\Processor Frequency");
            _read = _pdh.Add(@"\PhysicalDisk(*)\Disk Read Bytes/sec");
            _write = _pdh.Add(@"\PhysicalDisk(*)\Disk Write Bytes/sec");
            _idle = _pdh.Add(@"\PhysicalDisk(*)\% Idle Time");
        }
        catch (Exception e) { Log.Error("PDH", e); }
    }

    public Sample Read()
    {
        _pdh?.Collect();
        return new Sample(
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Environment.TickCount64,
            Log.Try("CPU", new CpuSample(0, 0, []), ReadCpu),
            Log.Try("Bellek", new MemSample(0, 0, 0, 0), ReadMemory),
            _gpu.Read(),
            Log.Try("Disk", [], ReadDisks),
            Log.Try("Birimler", [], ReadVolumes),
            Log.Try("Ağ", [], ReadNetwork),
            _fans.Current, _extra?.Invoke());
    }

    CpuSample ReadCpu()
    {
        if (_pdh is null) return new(0, 0, []);
        var load = _pdh.Values(_load);
        var perf = _pdh.Values(_perf);
        var freq = _pdh.Values(_freq);
        double Clock(string id) => freq.GetValueOrDefault(id) * perf.GetValueOrDefault(id) / 100;

        // Örnek adları "grup,çekirdek" biçimindedir; "_Total" satırları toplamdır.
        var cores = load.Where(x => !x.Key.Contains("_Total"))
            .Select(x => (Parts: x.Key.Split(','), x.Key, x.Value))
            .OrderBy(x => int.Parse(x.Parts[0])).ThenBy(x => int.Parse(x.Parts[1]))
            .Select(x => new CoreLoad(x.Key, Math.Clamp(x.Value, 0, 100), Clock(x.Key))).ToList();
        return new(Math.Clamp(load.GetValueOrDefault("_Total"), 0, 100), cores.Count > 0 ? cores.Max(c => c.Clock) : 0, cores);
    }

    static MemSample ReadMemory()
    {
        var m = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref m)) throw new System.ComponentModel.Win32Exception();
        return new(m.TotalPhys - m.AvailPhys, m.TotalPhys, m.TotalPage - m.AvailPage, m.TotalPage);
    }

    List<DiskSample> ReadDisks()
    {
        if (_pdh is null) return [];
        var read = _pdh.Values(_read);
        var write = _pdh.Values(_write);
        var idle = _pdh.Values(_idle);
        var list = new List<DiskSample>();
        foreach (var id in read.Keys)
            if (int.TryParse(id.Split(' ')[0], out var index)) // "0 C: D:"
                list.Add(new(index, read[id], write.GetValueOrDefault(id),
                    Math.Clamp(100 - idle.GetValueOrDefault(id, 100), 0, 100), DiskTemperature.Read(index), id.Split(' ')[1..]));
        return [.. list.OrderBy(d => d.Index)];
    }

    static List<VolumeSample> ReadVolumes() =>
        [.. DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
            .Select(d => new VolumeSample(d.Name.TrimEnd('\\'), d.VolumeLabel, d.TotalSize - d.TotalFreeSpace, d.TotalSize))];

    List<NetSample> ReadNetwork()
    {
        var now = Environment.TickCount64;
        var list = new List<NetSample>();
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            // Yalnızca gerçekten bir ağa çıkan bağdaştırıcıları göster.
            if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            if (n.GetIPProperties().GatewayAddresses.Count == 0) continue;
            var s = n.GetIPStatistics();
            double down = 0, up = 0;
            if (_net.TryGetValue(n.Id, out var p) && now > p.At)
            {
                down = Math.Max(0, (s.BytesReceived - p.Rx) * 1000.0 / (now - p.At));
                up = Math.Max(0, (s.BytesSent - p.Tx) * 1000.0 / (now - p.At));
            }
            _net[n.Id] = (s.BytesReceived, s.BytesSent, now);
            list.Add(new(n.Id, n.Name, n.Description, down, up, n.Speed));
        }
        return list;
    }

    public void Dispose()
    {
        _fans.Dispose();
        _gpu.Dispose();
        _pdh?.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
