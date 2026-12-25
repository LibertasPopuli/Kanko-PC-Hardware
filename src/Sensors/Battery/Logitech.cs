using System.Text;
using System.Text.RegularExpressions;

namespace Kanko.Sensors.Battery;

/// <summary>
/// Logitech'in HID++ dili. Alıcıya bağlı her cihaz adını ve pilini kendisi söyler, bu yüzden model listesi gerekmez.
/// Protokol: Solaar, HaloBattery.
/// </summary>
sealed class Logitech(ILink main, ILink? errors)
{
    static readonly Dictionary<string, BatterySample> Seen = [];
    static readonly (int Mv, int Percent)[] Curve = [(4186, 100), (4067, 90), (3989, 80), (3922, 70), (3859, 60), (3811, 50), (3778, 40), (3751, 30), (3717, 20), (3671, 10), (3646, 5), (3579, 2), (3500, 0)];
    int _software;
    bool _answered;

    public static IEnumerable<BatterySample> Read(List<Endpoint> all)
    {
        // 0x0800-0x09FF web kameraları; onlara dokunulmaz.
        var mine = all.Where(e => e.Vid == 0x046D && !e.Bluetooth && e.Pid is < 0x0800 or > 0x09FF && e.Page is 0xFF00 or 0xFF43);
        var found = new List<BatterySample>();
        foreach (var g in mine.GroupBy(e => e.Parent))
        {
            var main = g.FirstOrDefault(e => (e.Usage & 0xFF) == 2 && e.Output == 20);
            if (main is null) continue;
            Log.Try("Logitech pili", false, () => { found.AddRange(ReadGroup(main, g.FirstOrDefault(e => (e.Usage & 0xFF) == 1 && e.Output == 7))); return true; });
        }
        return found;
    }

    static List<BatterySample> ReadGroup(Endpoint main, Endpoint? errors)
    {
        var a = main.Open();
        if (a is null) return [];
        using var _ = (IDisposable)a;
        var b = errors?.Open();
        using var __ = (IDisposable?)b;
        var talk = new Logitech(a, b);
        var list = new List<BatterySample>();
        var receiver = main.Pid is >= 0xC500 and <= 0xC5FF;
        foreach (var slot in receiver ? Enumerable.Range(1, 6) : [0xFF])
        {
            var key = main.Parent + slot;
            if (talk.ReadSlot((byte)slot) is { } s) list.Add(Seen[key] = s);
            else if (Seen.TryGetValue(key, out var last)) list.Add(last with { Online = false, Charging = false });
        }
        return list;
    }

    public BatterySample? ReadSlot(byte slot)
    {
        _answered = false;
        // Pil özelliği yoksa cihaz kablolu ya da o yuva boş demektir.
        foreach (var feature in new[] { 0x1004, 0x1000, 0x1001, 0x1F20 })
        {
            var index = Feature(slot, feature);
            if (!_answered) return null;
            if (index == 0 || Request(slot, index, (byte)(feature == 0x1004 ? 1 : 0)) is not { } p || Parse(feature, p) is not { } level) continue;
            var (name, kind) = Identity(slot);
            return new(name, kind, level.Percent, level.Charging, true, level.Approximate);
        }
        return null;
    }

    public static Level? Parse(int feature, byte[] p)
    {
        var charging = p[2] is >= 1 and <= 4;
        if (feature is 0x1004 or 0x1000)
        {
            if (p[0] is > 0 and <= 100) return new(p[0], charging);
            if (feature == 0x1000) return p[2] == 3 ? new(100, true) : null;
            return p[1] switch { 8 => new(90, charging, true), 4 => new(50, charging, true), 2 => new(20, charging, true), 1 => new(5, charging, true), _ => null };
        }
        var mv = p[0] << 8 | p[1];
        if (mv is < 2500 or > 5000 || feature == 0x1F20 && (p[2] & 1) == 0) return null;
        // Bu cihazlar yüzde değil voltaj bildirir. Şarjdayken voltaj yüksek çıktığı için yüzde yaklaşıktır.
        return new(FromVoltage(mv), (p[2] & (feature == 0x1001 ? 0x80 : 2)) != 0, true);
    }

    static int FromVoltage(int mv)
    {
        if (mv >= Curve[0].Mv) return 100;
        for (var i = 1; i < Curve.Length; i++)
            if (mv >= Curve[i].Mv)
                return Curve[i].Percent + (mv - Curve[i].Mv) * (Curve[i - 1].Percent - Curve[i].Percent) / (Curve[i - 1].Mv - Curve[i].Mv);
        return 0;
    }

    (string Name, string Kind) Identity(byte slot)
    {
        var index = Feature(slot, 0x0005);
        if (index == 0 || Request(slot, index, 0) is not { } p) return ("Logitech cihazı", "other");
        var raw = new List<byte>();
        int length = p[0];
        while (raw.Count < length && Request(slot, index, 1, (byte)raw.Count) is { } part) raw.AddRange(part.Take(Math.Min(16, length - raw.Count)));
        var name = Encoding.UTF8.GetString([.. raw]).Trim('\0', ' ');
        var kind = Request(slot, index, 2) is { } t ? t[0] switch { 0 or 2 => "keyboard", 3 or 4 or 5 => "mouse", 8 => "headset", _ => "other" } : "other";
        if (Regex.IsMatch(name, "headset|G[4579]33|G535|G[69]35", RegexOptions.IgnoreCase)) kind = "headset";
        return (name.Length == 0 ? "Logitech cihazı" : name.StartsWith("Logitech", StringComparison.OrdinalIgnoreCase) ? name : "Logitech " + name, kind);
    }

    byte Feature(byte slot, int id) => Request(slot, 0, 0, (byte)(id >> 8), (byte)id) is { } p ? p[0] : (byte)0;

    byte[]? Request(byte slot, byte feature, byte function, params byte[] parameters)
    {
        // Numara her istekte değişir; G HUB'ın aynı anda aldığı yanıtlar böylece karışmaz.
        _software = (_software + 1) % 6;
        var code = (byte)(function << 4 | 0x0A + _software);
        var request = new byte[20];
        request[0] = 0x11; request[1] = slot; request[2] = feature; request[3] = code;
        parameters.CopyTo(request, 4);
        main.Send(request);
        var end = Environment.TickCount64 + 600;
        while (Environment.TickCount64 < end)
            foreach (var link in errors is null ? [main] : new[] { main, errors })
            {
                if (link.Receive(errors is null ? 100 : 25) is not { Length: >= 6 } r || r[1] != slot) continue;
                if (r[2] is 0x8F or 0xFF && r[3] == feature && r[4] == code) return null; // yuva boş, cihaz uykuda ya da özellik yok
                if (r[2] == feature && r[3] == code && r.Length >= 7) { _answered = true; return r[4..]; }
            }
        return null;
    }
}
