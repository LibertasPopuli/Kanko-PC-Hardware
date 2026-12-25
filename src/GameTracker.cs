using System.Diagnostics;
using System.Text.Json;

namespace Kanko;

record Stat(double Average, double Max);
record GameReport(string Game, long Start, int Seconds, Stat? GpuTemp, Stat? GpuPower, Stat? GpuLoad, Stat? CpuTemp, Stat CpuLoad, Stat MemUsedGb, double? GpuWh, Stat? Fps = null);

/// <summary>
/// Oyunları yalnızca çalışan süreçlerin adına bakarak tanır. Oyun sürecini açmaz, belleğine bakmaz, içine bir şey eklemez.
/// </summary>
sealed class GameTracker(string? file, Action<GameReport?> changed)
{
    public static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cs2"] = "Counter-Strike 2", ["League of Legends"] = "League of Legends", ["WorldOfTanks"] = "World of Tanks", ["TslGame"] = "PUBG",
        ["VALORANT-Win64-Shipping"] = "VALORANT", ["FortniteClient-Win64-Shipping"] = "Fortnite", ["r5apex"] = "Apex Legends", ["r5apex_dx12"] = "Apex Legends",
        ["dota2"] = "Dota 2", ["RocketLeague"] = "Rocket League", ["Overwatch"] = "Overwatch 2", ["GTA5"] = "GTA V", ["GTA5_Enhanced"] = "GTA V",
        ["RDR2"] = "Red Dead Redemption 2", ["Cyberpunk2077"] = "Cyberpunk 2077", ["witcher3"] = "The Witcher 3", ["eldenring"] = "Elden Ring",
        ["bg3"] = "Baldur's Gate 3", ["bg3_dx11"] = "Baldur's Gate 3", ["RainbowSix"] = "Rainbow Six Siege", ["WorldOfWarships64"] = "World of Warships",
        ["aces"] = "War Thunder", ["EuroTrucks2"] = "Euro Truck Simulator 2", ["EscapeFromTarkov"] = "Escape from Tarkov", ["RustClient"] = "Rust", ["Minecraft.Windows"] = "Minecraft",
    };

    const int MinSeconds = 120, Keep = 50;
    sealed class Acc { public double Sum, Max; public int N; public void Add(double? v) { if (v is { } x) { Sum += x; N++; Max = N == 1 ? x : Math.Max(Max, x); } } public Stat? Get() => N == 0 ? null : new(Sum / N, Max); }

    readonly Lock _lock = new();
    readonly List<GameReport> _reports = Load(file);
    Acc[] _acc = [];
    string? _process;
    long _start, _last;
    int _missing;
    double _wattSeconds;

    public List<GameReport> Reports { get { lock (_lock) return [.. _reports]; } }
    public string? Active { get { lock (_lock) return _process is null ? null : NameOf(_process); } }

    static List<GameReport> Load(string? file) => file is null || !File.Exists(file) ? [] :
        Log.Try("Raporlar", new List<GameReport>(), () => JsonSerializer.Deserialize<List<GameReport>>(File.ReadAllText(file), Program.Json) ?? []);

    static string NameOf(string process) => Known.GetValueOrDefault(process, process);

    public static HashSet<string> RunningProcesses()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses()) using (p) names.Add(p.ProcessName);
        return names;
    }

    /// <summary>Birkaç saniyede bir çağrılır; oyunun başladığını ve bittiğini anlar.</summary>
    public void Scan(HashSet<string> running, IEnumerable<string> custom, long now)
    {
        GameReport? done = null;
        lock (_lock)
        {
            if (_process is not null)
            {
                if (running.Contains(_process)) { _missing = 0; return; }
                if (++_missing < 2) return;
                done = Finish();
            }
            else
            {
                _process = Known.Keys.Concat(custom).FirstOrDefault(running.Contains);
                if (_process is null) return;
                _acc = [.. Enumerable.Range(0, 7).Select(_ => new Acc())];
                _start = _last = now;
                _missing = 0;
                _wattSeconds = 0;
            }
        }
        changed(done);
    }

    public void Add(KeyValues v, long now)
    {
        lock (_lock)
        {
            if (_process is null || _missing > 0) return;
            double?[] values = [v.GpuTemp, v.GpuPower, v.GpuLoad, v.CpuTemp, v.CpuLoad, v.MemUsedGb, v.Fps];
            for (var i = 0; i < values.Length; i++) _acc[i].Add(values[i]);
            // Uyku gibi uzun boşluklarda enerji eklenmez.
            if (v.GpuPower is { } w && now - _last < 5000) _wattSeconds += w * (now - _last) / 1000.0;
            _last = now;
        }
    }

    /// <summary>Uygulama kapanırken ya da özellik kapatılırken süren oturumu kaydeder.</summary>
    public void Stop()
    {
        GameReport? done;
        lock (_lock)
        {
            if (_process is null) return;
            done = Finish();
        }
        changed(done);
    }

    public void Clear()
    {
        lock (_lock)
        {
            _reports.Clear();
            if (file is not null) Settings.SaveJson(file, _reports);
        }
        changed(null);
    }

    GameReport? Finish()
    {
        var name = NameOf(_process!);
        _process = null;
        var seconds = (int)((_last - _start) / 1000);
        if (seconds < MinSeconds || _acc[4].Get() is not { } cpu || _acc[5].Get() is not { } mem) return null;
        var r = new GameReport(name, _start, seconds, _acc[0].Get(), _acc[1].Get(), _acc[2].Get(), _acc[3].Get(), cpu, mem, _acc[1].N > 0 ? _wattSeconds / 3600 : null, _acc[6].Get());
        _reports.Insert(0, r);
        if (_reports.Count > Keep) _reports.RemoveRange(Keep, _reports.Count - Keep);
        if (file is not null) Settings.SaveJson(file, _reports);
        return r;
    }

    public static string Summary(GameReport r)
    {
        var parts = new List<string> { r.Seconds >= 3600 ? $"{r.Seconds / 3600} sa {r.Seconds % 3600 / 60} dk" : $"{r.Seconds / 60} dk" };
        if (r.GpuTemp is { } t) parts.Add($"ekran kartı en fazla {t.Max:0} °C");
        if (r.GpuPower is { } p) parts.Add($"ortalama {p.Average:0} W");
        if (r.Fps is { } f) parts.Add($"ortalama {f.Average:0} FPS");
        return string.Join(", ", parts);
    }
}
