using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using HidSharp;
using Microsoft.Win32.SafeHandles;

namespace Kanko.Sensors.Battery;

/// <summary>Okunan pil. Approximate: cihaz yüzde değil kaba bir seviye bildiriyor.</summary>
readonly record struct Level(int Percent, bool Charging, bool Approximate = false);

/// <summary>Bir cihazla konuşma kanalı. Testlerde sahte cihazla değiştirilebilsin diye arayüz.</summary>
interface ILink
{
    /// <summary>Raporu gönderir. Rapor numarası kullanmayan cihazlarda baştaki 0 kendiliğinden eklenir.</summary>
    void Send(byte[] report);
    /// <summary>Süre dolarsa null. Rapor numarası kullanmayan cihazlarda baştaki 0 atılmış gelir.</summary>
    byte[]? Receive(int milliseconds);
    byte[]? GetFeature(byte id, int length);
    bool SetFeature(byte[] report);
}

static class Links
{
    public static byte[]? Ask(this ILink link, byte[] request, Func<byte[], bool> match, int milliseconds = 700)
    {
        link.Send(request);
        var end = Environment.TickCount64 + milliseconds;
        // Fare hareketi gibi ilgisiz raporlar araya girebilir; yanıt gelene ya da süre dolana kadar okunur.
        for (var i = 0; i < 400 && Environment.TickCount64 < end; i++)
            if (link.Receive((int)Math.Clamp(end - Environment.TickCount64, 1, 200)) is { } r && match(r)) return r;
        return null;
    }
}

/// <summary>Windows'un gördüğü tek bir HID arayüzü.</summary>
sealed record Endpoint(HidDevice Device, int Page, int Usage, int Input, int Output, int Feature)
{
    static readonly Dictionary<string, Endpoint?> Cache = [];

    public int Vid => Device.VendorID;
    public int Pid => Device.ProductID;
    public string Path => Device.DevicePath;
    public int Interface => Regex.Match(Path, "&mi_([0-9a-f]{2})", RegexOptions.IgnoreCase) is { Success: true } m ? Convert.ToInt32(m.Groups[1].Value, 16) : -1;
    /// <summary>Bluetooth'tan bağlı HID cihazlarının yolunda hizmet numarası bulunur.</summary>
    public bool Bluetooth => Path.Contains("{00001812", StringComparison.OrdinalIgnoreCase) || Path.Contains("{00001124", StringComparison.OrdinalIgnoreCase);
    /// <summary>Aynı fiziksel arayüzün bölümlerinde aynıdır.</summary>
    public string Parent
    {
        get
        {
            var p = Path.ToLowerInvariant().Split('#');
            if (p.Length < 3) return Path;
            var cut = p[2].LastIndexOf('&');
            return Regex.Replace(p[1], "&col[0-9a-f]+", "") + "#" + (cut > 0 ? p[2][..cut] : p[2]);
        }
    }

    public static List<Endpoint> All()
    {
        var devices = DeviceList.Local.GetHidDevices().ToList();
        foreach (var gone in Cache.Keys.Except(devices.Select(d => d.DevicePath)).ToList()) Cache.Remove(gone);
        var list = new List<Endpoint>();
        foreach (var d in devices)
        {
            if (!Cache.TryGetValue(d.DevicePath, out var e)) Cache[d.DevicePath] = e = Describe(d);
            if (e is not null) list.Add(e);
        }
        return list;
    }

    static Endpoint? Describe(HidDevice d)
    {
        using var h = CreateFileW(d.DevicePath, 0, 3, 0, 3, 0, 0);
        if (h.IsInvalid || !HidD_GetPreparsedData(h, out var data)) return null;
        try
        {
            var caps = new ushort[32];
            return HidP_GetCaps(data, caps) == 0x00110000 ? new(d, caps[1], caps[0], caps[2], caps[3], caps[4]) : null;
        }
        finally { HidD_FreePreparsedData(data); }
    }

    public ILink? Open() => Device.TryOpen(out var s) ? new HidLink(s, this) : null;

    sealed class HidLink(HidStream stream, Endpoint e) : ILink, IDisposable
    {
        readonly bool _numbered = Log.Try("HID rapor numarası", true, () => e.Device.GetReportDescriptor().ReportsUseID);

        public void Send(byte[] report)
        {
            var b = new byte[Math.Max(e.Output, 1)];
            report.AsSpan(0, Math.Min(report.Length, b.Length - (_numbered ? 0 : 1))).CopyTo(b.AsSpan(_numbered ? 0 : 1));
            stream.Write(b);
        }

        public byte[]? Receive(int milliseconds)
        {
            stream.ReadTimeout = Math.Max(1, milliseconds);
            try { return stream.Read() is { Length: > 1 } r ? _numbered ? r : r[1..] : null; }
            catch (TimeoutException) { return null; }
        }

        public byte[]? GetFeature(byte id, int length)
        {
            var b = new byte[Math.Max(length, e.Feature)];
            b[0] = id;
            stream.GetFeature(b);
            return b;
        }

        public bool SetFeature(byte[] report)
        {
            if (e.Feature < report.Length) return false;
            Array.Resize(ref report, e.Feature);
            stream.SetFeature(report);
            return true;
        }

        public void Dispose() => stream.Dispose();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle device, out nint data);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(nint data);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(nint data, [Out] ushort[] caps);
}
