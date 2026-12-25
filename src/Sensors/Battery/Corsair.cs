namespace Kanko.Sensors.Battery;

/// <summary>
/// Corsair Slipstream alıcıları ve yeni kulaklıkları. Yalnızca "özellik oku" komutu kullanılır; iCUE'nun yaptığı gibi
/// cihaz yazılım kipine alınmaz, çünkü o zaman tuş atamaları ve ışıklar değişir. Protokol: OpenLinkHub, HeadsetControl, HaloBattery.
/// </summary>
static class Corsair
{
    const int LevelProperty = 0x0F, ChargeProperty = 0x10, ProductProperty = 0x12, SlotsProperty = 0x36;

    static readonly Dictionary<int, (string Name, string Kind)> Names = new[]
    {
        ("mouse", "1B7E Dark Core RGB Pro SE;1B7F Dark Core RGB Pro SE;1B80 Dark Core RGB Pro;1B81 Dark Core RGB Pro;1B4C Ironclaw RGB Wireless;1B66 Ironclaw RGB Wireless;2B32 Ironclaw Wireless SE;1B5E Harpoon RGB Wireless;1B65 Harpoon RGB Wireless;2B2E Harpoon V2 Wireless;1B98 Sabre RGB Pro Wireless;1BB5 M65 RGB Ultra Wireless;1BD6 M65 RGB Ultra Wireless;1BF1 M75 Wireless;2B08 M75 Wireless;1BF2 M75 Air;1BFB M55 Wireless;1BDB Scimitar RGB Elite Wireless;2B22 Scimitar Elite Wireless SE;1BB8 Nightsabre Wireless;1BB2 Darkstar Wireless;1B94 Katar Pro Wireless"),
        ("keyboard", "1B62 K57 RGB Wireless;1B6E K57 RGB Wireless;1BAB K100 Air Wireless;1BB6 K70 Pro Mini Wireless;1BD3 K70 Pro Mini Wireless;2B02 K70 Core TKL Wireless;2B07 K65 Plus Wireless;2B10 K65 Plus Wireless;2B11 K65 Plus Wireless;2B23 K65 Plus Wireless;2B04 MAKR 75"),
        ("headset", "2A08 Void Wireless v2;2A02 Virtuoso Max Wireless;0A97 HS80 Max Wireless;0A40 Virtuoso RGB Wireless SE;0A3E Virtuoso RGB Wireless SE;0A3D Virtuoso RGB Wireless SE;0A64 Virtuoso RGB Wireless XT;0A62 Virtuoso RGB Wireless XT;0A3F Virtuoso RGB Wireless SE;0A41 Virtuoso RGB Wireless;0A42 Virtuoso RGB Wireless;0A43 Virtuoso RGB Wireless;0A44 Virtuoso RGB Wireless"),
    }.SelectMany(g => g.Item2.Split(';').Select(m => (Pid: Convert.ToInt32(m[..4], 16), Value: ("Corsair " + m[5..], g.Item1)))).ToDictionary(x => x.Pid, x => x.Value);

    /// <summary>Fare ve klavyelerin ortak alıcıları.</summary>
    static readonly int[] Receivers = [0x1BDC, 0x1BA6, 0x2B00, 0x1B7F, 0x1B81, 0x1B65, 0x1B66, 0x1B62, 0x1B94, 0x2B07];

    public static bool Knows(int pid) => Names.ContainsKey(pid) || Receivers.Contains(pid);

    public static IEnumerable<BatterySample> Read(List<Endpoint> all)
    {
        var found = new List<BatterySample>();
        foreach (var g in all.Where(e => e.Vid == 0x1B1C && !e.Bluetooth && e is { Page: 0xFF42, Usage: 1 } && Knows(e.Pid)).GroupBy(e => e.Pid))
            Log.Try("Corsair pili", false, () =>
            {
                var before = found.Count;
                // Birden çok arayüz varsa numarası büyük olan yanıt verir.
                foreach (var e in g.OrderByDescending(e => e.Interface))
                {
                    var link = e.Open();
                    if (link is null) continue;
                    using var _ = (IDisposable)link;
                    found.AddRange(ReadDevice(link, e.Pid));
                    if (found.Count > before) return true;
                }
                if (!Receivers.Contains(g.Key)) found.Add(Batteries.Make(Names[g.Key].Name, Names[g.Key].Kind, null));
                return true;
            });
        return found;
    }

    public static List<BatterySample> ReadDevice(ILink link, int pid)
    {
        var headset = Names.TryGetValue(pid, out var own) && own.Kind == "headset";
        var list = new List<BatterySample>();
        // Hedef 8 alıcının kendisi (ya da kabloyla bağlı cihaz), 8+n ise n numaralı yuvadaki cihaz.
        var slots = headset ? 2 : Get(link, 8, SlotsProperty, false) is { } map && (map & 0xFE) != 0 ? (int)map & 0xFE : 2;
        for (var slot = 1; slot <= 7; slot++)
        {
            if ((slots >> slot & 1) == 0 || ReadTarget(link, 8 + slot, headset) is not { } level) continue;
            var name = own;
            if (!headset && Get(link, 8 + slot, ProductProperty, false) is { } id && Names.TryGetValue((int)id, out var known)) name = known;
            list.Add(Batteries.Make(name.Name ?? "Corsair kablosuz cihaz", name.Kind ?? "other", level));
        }
        if (list.Count == 0 && own.Name is not null && ReadTarget(link, 8, headset) is { } wired) list.Add(Batteries.Make(own.Name, own.Kind, wired));
        return list;
    }

    static Level? ReadTarget(ILink link, int target, bool headset)
    {
        if (headset) Get(link, target, ProductProperty, true); // yeni kulaklıklar ilk soruda uyanıyor
        // Yanıtta hangi özelliğin sorulduğu yazmıyor; iCUE'nun yanıtıyla karışmasın diye iki okuma tutmalı.
        long? a = Get(link, target, LevelProperty, headset), b = Get(link, target, LevelProperty, headset);
        if (a is not (>= 10 and <= 1000) || b is not { } second || Math.Abs(a.Value - second) > 10) return null;
        return new((int)second / 10, Get(link, target, ChargeProperty, headset) == 1);
    }

    static long? Get(ILink link, int target, int property, bool headset)
    {
        byte[] request = headset ? [0x02, (byte)target, 0x02, (byte)property] : [(byte)target, 0x02, (byte)property];
        long? value = null;
        // Önceki sorunun geç kalan yanıtı bu sorununki sanılmasın.
        for (var i = 0; i < 32 && link.Receive(1) is not null; i++) { }
        link.Ask(request, r => Parse(r, target, headset, out value), 350);
        return value;
    }

    /// <summary>Yanıt: [1] yuva, 02, durum, değer. Baştaki rapor numarası yalnızca kulaklıklarda var.</summary>
    static bool Parse(byte[] r, int target, bool headset, out long? value)
    {
        value = null;
        var at = headset ? 1 : 0;
        if (r.Length < at + 5 || headset && r[0] != 1 || r[at + 1] != 2 || r[at] != target && r[at] != target - 8) return false;
        if (r[at + 2] == 0) value = r[at + 3] | r[at + 4] << 8;
        return true;
    }
}
