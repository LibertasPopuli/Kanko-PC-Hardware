using System.Management;
using System.Text;

namespace Kanko.Sensors;

record Field(string Label, string Value);
record Device(string Kind, string Name, List<Field> Fields, int? Index = null);

/// <summary>Donanım listesini Windows'un WMI kayıtlarından toplar. Seri numaraları bilerek alınmaz.</summary>
static class Inventory
{
    public static List<Device> Collect()
    {
        var all = new List<Device>();
        void Add(string kind, Func<IEnumerable<Device>> read) => all.AddRange(Log.Try($"WMI {kind}", [], () => read().ToList()));

        Add("cpu", () => Query("SELECT * FROM Win32_Processor").Select(o => Make("cpu", S(o, "Name"),
            ("Çekirdek", S(o, "NumberOfCores")), ("İş parçacığı", S(o, "NumberOfLogicalProcessors")),
            ("Temel hız", $"{N(o, "MaxClockSpeed") / 1000.0:0.0#} GHz"), ("Soket", S(o, "SocketDesignation")),
            ("L2 önbellek", Size(N(o, "L2CacheSize") * 1024)), ("L3 önbellek", Size(N(o, "L3CacheSize") * 1024)))));

        Add("board", () =>
        {
            var bios = Query("SELECT * FROM Win32_BIOS").FirstOrDefault();
            return Query("SELECT * FROM Win32_BaseBoard").Select(o => Make("board", S(o, "Product"),
                ("Üretici", S(o, "Manufacturer")), ("BIOS sürümü", bios is null ? "" : S(bios, "SMBIOSBIOSVersion")),
                ("BIOS tarihi", bios is null ? "" : Date(S(bios, "ReleaseDate")))));
        });

        Add("gpu", () => Query("SELECT * FROM Win32_VideoController").Select(o => Make("gpu", S(o, "Name"),
            ("Üretici", S(o, "AdapterCompatibility")), ("Sürücü", S(o, "DriverVersion")), ("Sürücü tarihi", Date(S(o, "DriverDate"))))));

        Add("ram", () => Query("SELECT * FROM Win32_PhysicalMemory").Select(o => Make("ram", $"{S(o, "Manufacturer")} {S(o, "PartNumber")}".Trim(),
            ("Boyut", Size(N(o, "Capacity"))), ("Tür", MemoryType(N(o, "SMBIOSMemoryType"))),
            ("Çalışma hızı", Unit(N(o, "ConfiguredClockSpeed"), "MT/s")), ("Yuva", S(o, "DeviceLocator")),
            ("Voltaj", N(o, "ConfiguredVoltage") is var v and > 0 ? $"{v / 1000.0:0.00} V" : ""))));

        Add("disk", () => Query("SELECT * FROM MSFT_PhysicalDisk", @"root\Microsoft\Windows\Storage").Select(o =>
            Make("disk", S(o, "FriendlyName"),
                ("Boyut", Size(N(o, "Size"))), ("Tür", N(o, "MediaType") switch { 3 => "HDD", 4 => "SSD", _ => "" }),
                ("Bağlantı", N(o, "BusType") switch { 17 => "NVMe", 11 => "SATA", 7 => "USB", 8 => "RAID", _ => "" }),
                ("Windows sağlık durumu", N(o, "HealthStatus") switch { 0 => "Sağlıklı", 1 => "Uyarı", 2 => "Sağlıksız", _ => "Bilinmiyor" }),
                ("Yazılım sürümü", S(o, "FirmwareVersion"))) with { Index = int.TryParse(S(o, "DeviceId"), out var i) ? i : null })
            .OrderBy(d => d.Index));

        Add("monitor", () => Query("SELECT * FROM WmiMonitorID", @"root\wmi").Select(o => Make("monitor", Chars(o["UserFriendlyName"]) is { Length: > 0 } n ? n : "Monitör",
            ("Üretici kodu", Chars(o["ManufacturerName"])), ("Üretim yılı", S(o, "YearOfManufacture")))));

        Add("net", () => Query("SELECT * FROM Win32_NetworkAdapter WHERE PhysicalAdapter = TRUE").Where(o => S(o, "PNPDeviceID") is var p && (p.StartsWith("PCI") || p.StartsWith("USB")))
            .Select(o => Make("net", S(o, "Name"), ("Üretici", S(o, "Manufacturer")), ("Bağlantı adı", S(o, "NetConnectionID")))));

        Add("audio", () => Query("SELECT * FROM Win32_SoundDevice").Select(o => Make("audio", S(o, "Name"), ("Üretici", S(o, "Manufacturer")))));

        Add("os", () => Query("SELECT * FROM Win32_OperatingSystem").Select(o => Make("os", S(o, "Caption"),
            ("Derleme", S(o, "BuildNumber")), ("Mimari", S(o, "OSArchitecture")), ("Kurulum tarihi", Date(S(o, "InstallDate"))))));
        return all;
    }

    static IEnumerable<ManagementObject> Query(string wql, string scope = @"root\cimv2")
    {
        using var s = new ManagementObjectSearcher(scope, wql);
        return [.. s.Get().Cast<ManagementObject>()];
    }

    static Device Make(string kind, string name, params (string Label, string Value)[] fields) =>
        new(kind, name.Length > 0 ? name : "Bilinmeyen aygıt", [.. fields.Where(f => f.Value.Length > 0).Select(f => new Field(f.Label, f.Value))]);

    static string S(ManagementObject o, string key) => string.Join(' ', (o[key]?.ToString() ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
    static long N(ManagementObject o, string key) => long.TryParse(o[key]?.ToString(), out var v) ? v : 0;
    static string Unit(long v, string unit) => v > 0 ? $"{v} {unit}" : "";

    static string Size(long bytes) => bytes switch
    {
        <= 0 => "",
        >= 1L << 40 => $"{bytes / (double)(1L << 40):0.##} TB",
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.#} GB",
        _ => $"{bytes / (double)(1L << 20):0.#} MB"
    };

    static string Date(string dmtf) => dmtf.Length >= 8 ? $"{dmtf[6..8]}.{dmtf[4..6]}.{dmtf[..4]}" : "";

    static string MemoryType(long t) => t switch { 24 => "DDR3", 26 => "DDR4", 34 => "DDR5", 30 => "LPDDR4", 35 => "LPDDR5", _ => "" };

    static string Chars(object? raw)
    {
        if (raw is not ushort[] a) return "";
        var sb = new StringBuilder();
        foreach (var c in a) if (c != 0) sb.Append((char)c);
        return sb.ToString().Trim();
    }
}
