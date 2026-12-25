using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Kanko.Sensors.Battery;

/// <summary>
/// Şu anda bağlı Bluetooth cihazları. Pili cihazın kendisi Windows'a bildirir (Ayarlar, Bluetooth sayfasındaki sayı);
/// marka farketmez. Cihaza hiçbir şey gönderilmez.
/// </summary>
static partial class Bluetooth
{
    internal sealed record Node(string Id, string? Name, int? Percent, bool? Connected, uint? Class);

    static readonly PropertyKey FriendlyName = new("A45C254E-DF1C-4EFD-8020-67D146A850E0", 14), Name = new("B725F130-47EF-101A-A5F1-02608C9EEBAC", 10),
        Battery = new("104EA319-6EE2-4701-BD47-8DDBF425BBE5", 2), Connected = new("83DA6326-97A6-4088-9453-A1923F573B29", 15),
        DeviceClass = new("2BD67D8B-8BEB-48D5-87E0-6CDA3428040A", 10);

    public static List<BatterySample> Read() => Group(Nodes());

    static List<Node> Nodes()
    {
        var list = new List<Node>();
        foreach (var bus in new[] { "BTHENUM", "BTHLE", "BTHLEDEVICE" })
        {
            const uint Present = 0x101; // yalnızca bu veri yolu, yalnızca takılı olanlar
            if (CM_Get_Device_ID_List_SizeW(out var size, bus, Present) != 0 || size < 2) continue;
            var buffer = new char[size];
            if (CM_Get_Device_ID_ListW(bus, buffer, size, Present) != 0) continue;
            foreach (var id in new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries))
                if (CM_Locate_DevNodeW(out var node, id, 0) == 0)
                    list.Add(new(id, Text(node, Name) ?? Text(node, FriendlyName), Get(node, Battery) is { Length: > 0 } b ? b[0] : null,
                        Get(node, Connected) is { Length: > 0 } c ? c[0] != 0 : null, Get(node, DeviceClass) is { Length: 4 } k ? BitConverter.ToUInt32(k) : null));
        }
        return list;
    }

    /// <summary>Bir cihaz Windows'ta ses, eller serbest gibi birçok kayıtla durur; hepsi adresinden birleştirilir.</summary>
    public static List<BatterySample> Group(List<Node> nodes)
    {
        var list = new List<BatterySample>();
        foreach (var g in nodes.Select(n => (Address: Address(n.Id), Node: n)).Where(x => x.Address is not null).GroupBy(x => x.Address))
        {
            var root = g.Select(x => x.Node).FirstOrDefault(n => RootPattern().IsMatch(n.Id));
            if (root is null) continue;
            int? percent = g.Select(x => x.Node.Percent).FirstOrDefault(p => p is >= 0 and <= 100);
            // Eşleşmiş ama bağlı olmayan cihazın son bilinen pili de kayıtta kalır; onu gösterme.
            if (g.Any(x => x.Node.Connected == false) ? !g.Any(x => x.Node.Connected == true) : !g.Any(x => x.Node.Connected == true) && percent is null) continue;
            var name = root.Name is { Length: > 0 } n ? n : "Bluetooth cihazı";
            list.Add(new(name, Kind(root.Class, name), percent, false, true));
        }
        // Telefon gibi cihazlar iki ayrı bağlantıyla iki kez görünebilir.
        return [.. list.GroupBy(b => b.Name).Select(g => g.OrderByDescending(b => b.Percent is not null).First())];
    }

    static string? Address(string id)
    {
        if (Regex.Match(id, "DEV_([0-9A-F]{12})(?![0-9A-F])", RegexOptions.IgnoreCase) is { Success: true } root) return root.Groups[1].Value.ToUpperInvariant();
        // Hizmet numaralarının sonundaki ortak bölüm adres değildir.
        return Regex.Matches(id, "(?<![0-9A-F])[0-9A-F]{12}(?![0-9A-F])", RegexOptions.IgnoreCase).Select(m => m.Value.ToUpperInvariant()).LastOrDefault(a => a is not ("00805F9B34FB" or "000000000000"));
    }

    static string Kind(uint? cod, string name)
    {
        uint major = (cod ?? 0) >> 8 & 31, minor = (cod ?? 0) >> 2 & 63;
        if (major == 2) return "phone";
        if (major == 4) return minor is 5 or 7 or 10 ? "speaker" : "headset";
        if (major == 5) return (minor & 15) is 1 or 2 ? "gamepad" : (minor >> 4) switch { 2 => "mouse", 1 or 3 => "keyboard", _ => "other" };
        (string Words, string Kind)[] hints = [("mouse|fare|MX Master|MX Anywhere", "mouse"), ("keyboard|klavye|keys", "keyboard"), ("controller|gamepad|xbox", "gamepad"),
            ("buds|pods|headphone|headset|kulakl|WH-|WF-", "headset"), ("speaker|soundbar|hoparl|flip|charge|boom", "speaker"), ("phone|galaxy [asz]", "phone")];
        return hints.FirstOrDefault(h => Regex.IsMatch(name, h.Words, RegexOptions.IgnoreCase)).Kind ?? "other";
    }

    [GeneratedRegex(@"^(BTHENUM|BTHLE)\\DEV_[0-9A-F]{12}", RegexOptions.IgnoreCase)] private static partial Regex RootPattern();

    static string? Text(uint node, PropertyKey key) => Get(node, key) is { Length: > 2 } b ? Encoding.Unicode.GetString(b).TrimEnd('\0') : null;

    static byte[]? Get(uint node, PropertyKey key)
    {
        uint size = 0;
        CM_Get_DevNode_PropertyW(node, in key, out _, null, ref size, 0);
        if (size is 0 or > 4096) return null;
        var b = new byte[size];
        return CM_Get_DevNode_PropertyW(node, in key, out _, b, ref size, 0) == 0 ? b : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    readonly struct PropertyKey(string format, uint id) { readonly Guid _format = new(format); readonly uint _id = id; }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_List_SizeW(out uint length, string filter, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, uint length, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_DevNode_PropertyW(uint node, in PropertyKey key, out uint type, byte[]? buffer, ref uint size, uint flags);
}
