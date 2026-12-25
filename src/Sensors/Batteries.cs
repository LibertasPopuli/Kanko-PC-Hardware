using System.Text.RegularExpressions;
using Kanko.Sensors.Battery;

namespace Kanko.Sensors;

/// <param name="Percent">Null ise cihaz bağlı ama pilini bildirmiyor ya da henüz yanıt vermedi.</param>
/// <param name="Approximate">Cihaz yüzde yerine kaba bir seviye ya da voltaj bildiriyor.</param>
record BatterySample(string Name, string Kind, int? Percent, bool Charging, bool Online, bool Approximate = false);

/// <summary>
/// Bağlı kablosuz cihazlar ve pilleri. Cihazlara yalnızca durumları sorulur; hiçbir ayar değişmez, sürücü ya da
/// yönetici izni gerekmez. Yeni marka eklemek için Battery klasörüne bakın.
/// </summary>
static class Batteries
{
    static readonly Dictionary<string, int> LastKnown = [];

    public static List<BatterySample> Read()
    {
        var all = Log.Try("HID listesi", [], Endpoint.All);
        var bluetooth = Log.Try("Bluetooth cihazları", [], Bluetooth.Read);
        var found = new List<BatterySample>();
        found.AddRange(Log.Try("Razer", [], () => Razer.Read(all).ToList()));
        found.AddRange(Log.Try("Logitech", [], () => Logitech.Read(all).ToList()));
        found.AddRange(Log.Try("Corsair", [], () => Corsair.Read(all).ToList()));
        found.AddRange(Log.Try("Tablodaki cihazlar", [], () => ReadModels(all).ToList()));
        found.AddRange(Log.Try("Oyun kolları", [], () => Controllers.Read(all, bluetooth.Any(b => b.Name.Contains("Xbox", StringComparison.OrdinalIgnoreCase))).ToList()));
        found.AddRange(Log.Try("Diğer kablosuz cihazlar", [], () => Unknown(all, found).ToList()));
        // PlayStation kolu Bluetooth'ta "Wireless Controller" adıyla ikinci kez görünür.
        var sony = found.Any(b => b.Name is "DualSense" or "DualShock 4");
        found.AddRange(bluetooth.Where(b => !(sony && b.Name.Contains("Wireless Controller", StringComparison.OrdinalIgnoreCase) && !b.Name.Contains("Xbox", StringComparison.OrdinalIgnoreCase))));
        return Merge(found);
    }

    /// <summary>Aynı cihaz kabloyla ve alıcıyla iki kez görünebilir; yanıt vereni tut.</summary>
    public static List<BatterySample> Merge(List<BatterySample> found) =>
        [.. found.GroupBy(b => b.Name).Select(g => g.OrderByDescending(b => b.Online && b.Percent is not null).ThenByDescending(b => b.Charging).ThenByDescending(b => b.Percent is not null).First())];

    public static BatterySample Make(string name, string kind, Level? r)
    {
        if (r is { } v) { LastKnown[name] = v.Percent; return new(name, kind, v.Percent, v.Charging, true, v.Approximate); }
        return new(name, kind, LastKnown.TryGetValue(name, out var last) ? last : null, false, false);
    }

    static IEnumerable<BatterySample> ReadModels(List<Endpoint> all)
    {
        foreach (var g in all.Where(e => !e.Bluetooth).GroupBy(e => (e.Vid, e.Pid)))
            foreach (var m in Models.All[g.Key])
            {
                Level? level = null;
                foreach (var e in g.Where(e => (m.Page == -1 || (m.Page == 0 ? e.Page >= 0xFF00 : e.Page == m.Page)) && (m.Interface < 0 || e.Interface is -1 || e.Interface == m.Interface)))
                    if ((level = Log.Try<Level?>(m.Name, null, () => Read(e, m))) is not null) break;
                yield return Make(m.Name, m.Kind, level);
            }
    }

    static Level? Read(Endpoint e, Model m)
    {
        var link = e.Open();
        if (link is null) return null;
        using var _ = (IDisposable)link;
        return m.Read(link);
    }

    static readonly Dictionary<(int, int), string?> Names = [];

    /// <summary>Pilini okumayı bilmediğimiz ama adından kablosuz olduğu anlaşılan USB alıcıları; en azından listede görünsün.</summary>
    static IEnumerable<BatterySample> Unknown(List<Endpoint> all, List<BatterySample> found)
    {
        foreach (var g in all.Where(e => !e.Bluetooth && e.Vid is not (0x054C or 0x045E)).GroupBy(e => (e.Vid, e.Pid)))
        {
            if (Models.All.Contains(g.Key) || g.Key.Vid == 0x1532 && Razer.Knows(g.Key.Pid) || g.Key.Vid == 0x1B1C && Corsair.Knows(g.Key.Pid)) continue;
            if (g.Key.Vid == 0x046D && found.Any(b => b.Name.StartsWith("Logitech"))) continue;
            if (!Names.TryGetValue(g.Key, out var name)) Names[g.Key] = name = Log.Try<string?>("Cihaz adı", null, () => FullName(g.First().Device.GetManufacturer(), g.First().Device.GetProductName()));
            if (name is null || !LooksWireless(name)) continue;
            bool Is(int usage) => g.Any(e => e.Page == 1 && e.Usage == usage);
            var kind = Regex.IsMatch(name, "headset|headphone|kulakl", RegexOptions.IgnoreCase) || g.All(e => e.Page is 0x0C or >= 0xFF00) ? "headset" : Is(2) && !Regex.IsMatch(name, "keyboard", RegexOptions.IgnoreCase) ? "mouse" : Is(6) ? "keyboard" : "other";
            yield return new(name, kind, null, false, true);
        }
    }

    public static bool LooksWireless(string name) => Regex.IsMatch(name, @"wireless|receiver|dongle|2\.4 ?g|lightspeed|hyperspeed|slipstream", RegexOptions.IgnoreCase) && !Regex.IsMatch(name, "bluetooth|wi-?fi|lan|charg", RegexOptions.IgnoreCase);

    static string FullName(string? maker, string? product) =>
        string.IsNullOrWhiteSpace(maker) || (product ?? "").Contains(maker.Trim(), StringComparison.OrdinalIgnoreCase) ? (product ?? "").Trim() : $"{maker.Trim()} {product?.Trim()}";
}
