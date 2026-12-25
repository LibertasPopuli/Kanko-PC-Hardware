using System.Runtime.InteropServices;

namespace Kanko.Sensors.Battery;

/// <summary>Xbox ve PlayStation kolları.</summary>
static class Controllers
{
    public static IEnumerable<BatterySample> Read(List<Endpoint> all, bool xboxOverBluetooth)
    {
        foreach (var g in all.Where(e => e.Vid == 0x054C && e is { Page: 1, Usage: 5 } && e.Pid is 0x05C4 or 0x09CC or 0x0CE6 or 0x0DF2).GroupBy(e => e.Pid))
        {
            var sense = g.Key is 0x0CE6 or 0x0DF2;
            var level = g.Select(e => Log.Try<Level?>("PlayStation kolu", null, () =>
            {
                var link = e.Open();
                if (link is null) return null;
                using var _ = (IDisposable)link;
                return ReadSony(link, sense, e.Bluetooth);
            })).FirstOrDefault(l => l is not null);
            yield return new(sense ? "DualSense" : "DualShock 4", "gamepad", level?.Percent, level?.Charging ?? false, true, level is not null);
        }
        if (xboxOverBluetooth) yield break; // Bluetooth'ta yüzdeyi Windows bildiriyor
        for (var i = 0; i < 4; i++)
        {
            var index = i;
            var step = Log.Try("Xbox kolu", -1, () => XInputGetBatteryInformation(index, 0, out var b) != 0 || b.Type is 0 or 1 or 0xFF ? -1 : b.Level);
            if (step is < 0 or > 3) continue;
            yield return new(i == 0 ? "Xbox kolu" : $"Xbox kolu {i + 1}", "gamepad", new[] { 5, 25, 60, 100 }[step], false, true, true);
        }
    }

    /// <summary>
    /// Kol zaten sürekli rapor gönderir, yalnızca dinlenir. Bluetooth'ta ayrıntılı rapor istemek kolun kipini
    /// değiştirip bazı oyunlarda tuşları bozduğu için istenmez; o durumda pil bilinmiyor kalır.
    /// </summary>
    public static Level? ReadSony(ILink link, bool sense, bool bluetooth)
    {
        int id = !bluetooth ? 1 : sense ? 0x31 : 0x11, at = sense ? bluetooth ? 54 : 53 : bluetooth ? 32 : 30;
        for (var i = 0; i < 20; i++)
        {
            if (link.Receive(100) is not { } r || r[0] != id || r.Length <= at) continue;
            int level = r[at] & 15, state = r[at] >> 4;
            if (sense) return state == 2 ? new(100, true) : state <= 1 && level <= 10 ? new(level * 10, state == 1) : null;
            return level <= 11 ? new(Math.Min(level * 10, 100), (state & 1) != 0) : null;
        }
        return null;
    }

    struct Info { public byte Type, Level; }
    [DllImport("xinput1_4.dll")] static extern int XInputGetBatteryInformation(int user, byte kind, out Info info);
}
