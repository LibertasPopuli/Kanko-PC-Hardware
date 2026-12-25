using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Kanko.Sensors.Battery;

/// <summary>Razer fare ve klavyeleri: 90 baytlık özellik raporu. Protokol ve model listesi: openrazer, HaloBattery.</summary>
static class Razer
{
    sealed record Entry(int Pid, byte Transaction, string Kind, string Name);

    static readonly Dictionary<int, Entry> Known = new Entry[][]
    {
        [
            .. List(0x9F, "keyboard", "0290 DeathStalker V2 Pro;0296 DeathStalker V2 Pro TKL;0271 BlackWidow V3 Mini HyperSpeed;02BA BlackWidow V4 Mini HyperSpeed;02D5 BlackWidow V4 Tenkeyless HyperSpeed;025C BlackWidow V3 Pro;027B Pro Type Ultra;02C9 BlackWidow V4 Low-profile HyperSpeed;02C2 Pro Type Ergo;02D2 BlackWidow V4 Low-profile TKL HyperSpeed"),
            .. List(0x1F, "keyboard", "0292 DeathStalker V2 Pro;0298 DeathStalker V2 Pro TKL;0258 BlackWidow V3 Mini HyperSpeed;02B9 BlackWidow V4 Mini HyperSpeed;02D7 BlackWidow V4 Tenkeyless HyperSpeed;02CC BlackWidow V4 Low-profile HyperSpeed;02C4 Pro Type Ergo;02CD Joro;02D4 BlackWidow V4 Low-profile TKL HyperSpeed"),
            .. List(0xFF, "mouse", "001F Naga Epic;0024 Mamba (2012);0025 Mamba (2012);0032 Ouroboros;003E Naga Epic Chroma;003F Naga Epic Chroma;0044 Mamba;0045 Mamba;007A Viper Ultimate;007B Viper Ultimate;0083 Basilisk X HyperSpeed"),
            .. List(0x3F, "mouse", "0059 Lancehead;005A Lancehead;0072 Mamba Wireless;0073 Mamba Wireless;007C DeathAdder V2 Pro;007D DeathAdder V2 Pro"),
            .. List(0x1F, "mouse", "0062 Atheris;006F Lancehead Wireless;0070 Lancehead Wireless;0077 Pro Click;0080 Pro Click;0086 Basilisk Ultimate;0088 Basilisk Ultimate;008F Naga Pro;0090 Naga Pro;0094 Orochi V2;009A Pro Click Mini;009C DeathAdder V2 X HyperSpeed;009E Viper Mini SE;009F Viper Mini SE;00A5 Viper V2 Pro;00A6 Viper V2 Pro;00A7 Naga V2 Pro;00A8 Naga V2 Pro;00AA Basilisk V3 Pro;00AB Basilisk V3 Pro;00AF Cobra Pro;00B0 Cobra Pro;00B3 kablosuz fare;00B4 Naga V2 HyperSpeed;00B6 DeathAdder V3 Pro;00B7 DeathAdder V3 Pro;00B8 Viper V3 HyperSpeed;00B9 Basilisk V3 X HyperSpeed;00BE DeathAdder V4 Pro;00BF DeathAdder V4 Pro;00C0 Viper V3 Pro;00C1 Viper V3 Pro;00DE Viper V3 Pro SE;00DF Viper V3 Pro SE;00E5 Viper V4 Pro;00E6 Viper V4 Pro;00E2 Basilisk V4 Pro;00E3 Basilisk V4 Pro;00C2 DeathAdder V3 Pro;00C3 DeathAdder V3 Pro;00C4 DeathAdder V3 HyperSpeed;00C5 DeathAdder V3 HyperSpeed;00C7 Pro Click V2 Vertical Edition;00C8 Pro Click V2 Vertical Edition;00CC Basilisk V3 Pro 35K;00CD Basilisk V3 Pro 35K;00D0 Pro Click V2;00D1 Pro Click V2;00D3 Basilisk Mobile;00D4 Basilisk Mobile;00D6 Basilisk V3 Pro 35K Phantom Green;00D7 Basilisk V3 Pro 35K Phantom Green;0095 Orochi V2;00E0 Orochi V2;00DA Cobra HyperSpeed;00DB Cobra HyperSpeed;00E7 Naga V3 Pro;00E8 Naga V3 Pro;00EA Basilisk V4 HyperSpeed;00EB Basilisk V4 HyperSpeed;00EF DeathAdder V4 Pro;00F0 DeathAdder V4 Pro"),
            .. List(0x3F, "keyboard", "025A BlackWidow V3 Pro"),
        ],
    }.SelectMany(x => x).ToDictionary(e => e.Pid);

    static IEnumerable<Entry> List(byte transaction, string kind, string models) =>
        models.Split(';').Select(m => new Entry(Convert.ToInt32(m[..4], 16), transaction, kind, "Razer " + m[5..]));

    public static bool Knows(int pid) => Known.ContainsKey(pid);

    public static IEnumerable<BatterySample> Read(List<Endpoint> all)
    {
        foreach (var product in all.Where(e => e.Vid == 0x1532 && !e.Bluetooth && e.Feature == 91 && Knows(e.Pid)).GroupBy(e => e.Pid))
        {
            var model = Known[product.Key];
            // Klavyelerde pili hangi arayüzün söylediği modele göre değişiyor; ilk yanıt yeterli.
            Level? level = null;
            foreach (var e in product)
                if ((level = Log.Try<Level?>("Razer pili", null, () => Read(e.Path, model.Transaction))) is not null) break;
            yield return Batteries.Make(model.Name, model.Kind, level);
        }
    }

    public static byte[] Request(byte command, byte transaction = 0x1F)
    {
        var b = new byte[91]; // [0] rapor numarası, ardından 90 baytlık paket
        b[2] = transaction; b[6] = 2; b[7] = 0x07; b[8] = command;
        for (var i = 3; i < 89; i++) b[89] ^= b[i];
        return b;
    }

    static Level? Read(string path, byte transaction)
    {
        // Windows fareyi kendine ayırır; erişim hakkı istemeden açmak özellik raporları için yeterlidir.
        using var h = Endpoint.CreateFileW(path, 0, 3, 0, 3, 0, 0);
        if (h.IsInvalid || Ask(h, 0x80, transaction) is not { } level) return null;
        return new((int)Math.Round(level * 100 / 255.0), Ask(h, 0x84, transaction) is > 0);
    }

    static byte? Ask(SafeFileHandle h, byte command, byte transaction)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var request = Request(command, transaction);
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
                if (r[1] == 0x04) break; // cihaz uykuda
            }
        }
        return null;
    }

    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_SetFeature(SafeFileHandle device, byte[] buffer, int length);
    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetFeature(SafeFileHandle device, byte[] buffer, int length);
}
