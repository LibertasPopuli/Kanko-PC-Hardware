using System.Runtime.InteropServices;
using HidSharp;
using HidSharp.Reports;
using Microsoft.Win32.SafeHandles;

namespace Kanko.Sensors;

record BatterySample(string Name, string Kind, int? Percent, bool Charging, bool Online);

/// <summary>
/// Kablosuz cihazların pilini USB alıcısına sorar; cihazda hiçbir ayarı değiştirmez, sürücü istemez.
/// Protokol kaynakları: openrazer (Razer), frpmneto/battery-widget ve HaloBattery (HyperX).
/// </summary>
static class Batteries
{
    static readonly (int Pid, string Name)[] Razer =
    [
        (0x00B6, "Razer DeathAdder V3 Pro"), (0x00B7, "Razer DeathAdder V3 Pro"), (0x00C2, "Razer DeathAdder V3 Pro"), (0x00C3, "Razer DeathAdder V3 Pro"),
        (0x007A, "Razer Viper Ultimate"), (0x007B, "Razer Viper Ultimate"),
    ];
    static readonly int[] HyperX = [0x05B7, 0x0C9D, 0x0FCC];
    static readonly Dictionary<string, int> LastKnown = [];

    public static List<BatterySample> Read()
    {
        var found = new List<BatterySample>();
        var all = DeviceList.Local.GetHidDevices().ToList();
        foreach (var d in all.Where(d => d.VendorID == 0x1532))
        {
            var name = Razer.FirstOrDefault(r => r.Pid == d.ProductID).Name;
            if (name is null || Log.Try("Razer raporu", 0, d.GetMaxFeatureReportLength) != 91) continue;
            found.Add(Make(name, "mouse", Log.Try("Razer pili", null, () => ReadRazer(d.DevicePath))));
        }
        foreach (var d in all.Where(d => d.VendorID == 0x03F0 && HyperX.Contains(d.ProductID)))
        {
            if (!Log.Try("HyperX arayüzü", false, () => HasUsagePage(d, 0xFF13))) continue;
            found.Add(Make("HyperX Cloud III Wireless", "headset", Log.Try("HyperX pili", null, () => ReadHyperX(d))));
        }
        // Aynı cihaz kabloyla ve alıcıyla iki kez görünebilir; yanıt vereni tut.
        return [.. found.GroupBy(b => b.Name).Select(g => g.OrderByDescending(b => b.Online).ThenByDescending(b => b.Charging).First())];
    }

    static BatterySample Make(string name, string kind, (int Percent, bool Charging)? r)
    {
        if (r is { } v) { LastKnown[name] = v.Percent; return new(name, kind, v.Percent, v.Charging, true); }
        return new(name, kind, LastKnown.TryGetValue(name, out var last) ? last : null, false, false);
    }

    static bool HasUsagePage(HidDevice d, uint page) =>
        d.GetReportDescriptor().DeviceItems.Any(i => i.Usages.GetAllValues().Any(u => u >> 16 == page));

    // ---- Razer: 90 baytlık özellik raporu ----

    public static byte[] RazerRequest(byte command)
    {
        var b = new byte[91]; // [0] rapor numarası, ardından 90 baytlık paket
        b[2] = 0x1F; b[6] = 2; b[7] = 0x07; b[8] = command;
        for (var i = 3; i < 89; i++) b[89] ^= b[i];
        return b;
    }

    static (int, bool)? ReadRazer(string path)
    {
        // Windows fareyi kendine ayırır; erişim hakkı istemeden açmak özellik raporları için yeterlidir.
        using var h = CreateFileW(path, 0, 3, 0, 3, 0, 0);
        if (h.IsInvalid) return null;
        if (Ask(h, 0x80) is not { } level) return null;
        return ((int)Math.Round(level * 100 / 255.0), Ask(h, 0x84) is > 0);
    }

    static byte? Ask(SafeFileHandle h, byte command)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var request = RazerRequest(command);
            if (!HidD_SetFeature(h, request, request.Length)) return null;
            for (var i = 0; i < 5; i++)
            {
                Thread.Sleep(35);
                var r = new byte[91];
                if (!HidD_GetFeature(h, r, r.Length)) return null;
                // Synapse aynı kanalı kullanır; başka komutun yanıtını kendi yanıtımız sanma.
                if (r[7] != 0x07 || r[8] != command) break;
                if (r[1] == 0x02) return r[10];
                if (r[1] is 0x03 or 0x05) return null;
                if (r[1] == 0x04) break; // fare uykuda
            }
        }
        return null;
    }

    // ---- HyperX: 0x66 numaralı rapor ----

    static (int, bool)? ReadHyperX(HidDevice d)
    {
        if (!d.TryOpen(out var s)) return null;
        using (s)
        {
            s.ReadTimeout = 300;
            var length = d.GetMaxOutputReportLength();
            if (length < 2) return null;
            if (AskHyperX(s, 0x89, length) is not { } r || ParseHyperX(r) is not { } percent) return null;
            return (percent, AskHyperX(s, 0x8A, length) is { Length: > 2 } c && c[2] is 1 or 2);
        }
    }

    public static int? ParseHyperX(byte[] r) => r.Length < 5 || r[2] == 0 && r[3] == 0 || r[4] > 100 ? null : r[4];

    static byte[]? AskHyperX(HidStream s, byte command, int length)
    {
        var request = new byte[length];
        request[0] = 0x66;
        request[1] = command;
        s.Write(request);
        for (var i = 0; i < 6; i++)
        {
            try { if (s.Read() is { Length: > 2 } r && r[0] == 0x66 && r[1] == command) return r; }
            catch (TimeoutException) { }
        }
        return null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_SetFeature(SafeFileHandle device, byte[] buffer, int length);
    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetFeature(SafeFileHandle device, byte[] buffer, int length);
}
