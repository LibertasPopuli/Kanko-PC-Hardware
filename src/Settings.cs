using System.Text.Json;
using Microsoft.Win32;

namespace Kanko;

/// <summary>Adanın bir sayfası. Items: gösterge anahtarları ve araçlar (clip, convert).</summary>
sealed record IslandPage(string Id, string Name, List<string> Items);

/// <summary>Kullanıcı ayarları. Pil göstergesi dışında her şey kapalı başlar.</summary>
sealed class Settings
{
    public bool Tray { get; set; }
    public bool Mini { get; set; }
    public bool Report { get; set; }
    public bool Battery { get; set; } = true;
    public bool TrayHintShown { get; set; }
    /// <summary>İlk kurulum karşılaması henüz geçilmedi.</summary>
    public bool FirstRun { get; set; }
    /// <summary>Yenilikleri en son görülen sürüm. 1.6 ve öncesi bunu yazmazdı, Load ayar dosyasından çıkarır.</summary>
    public string? SeenVersion { get; set; }
    public int? MiniX { get; set; }
    public int? MiniY { get; set; }
    public List<string> Games { get; set; } = [];
    // Listeler başka iş parçacıklarından okunur; yerinde değiştirilmez, yenisiyle değiştirilir.
    public List<string> MiniItems { get; set; } = ["cpuTemp", "cpuLoad", "gpuTemp", "gpuLoad", "gpuPower", "mem", "memGb"];
    public bool Island { get; set; }
    public List<string> IslandSmall { get; set; } = ["cpuLoad", "gpuTemp"];
    public List<string> IslandBig { get; set; } = ["cpuTemp", "cpuLoad", "gpuTemp", "gpuLoad", "gpuPower", "mem", "netDown", "vol:C:"];
    /// <summary>Adanın sayfaları. IslandBig 1.4 ve öncesinden kalmadır, ilk sayfaya taşınır.</summary>
    public List<IslandPage> Pages { get; set; } = [];
    public string? LastPage { get; set; }
    public bool Clip { get; set; }
    public bool ClipPaused { get; set; }
    public bool ClipPageAdded { get; set; }
    public bool ConvertPageAdded { get; set; }
    /// <summary>Boşsa Belgeler\Kanko Dönüştürülenler.</summary>
    public string? ConvertFolder { get; set; }
    public double ConvertMb { get; set; } = 5;
    public int ClipDays { get; set; } = 7;
    public bool IslandHide { get; set; }
    public bool IslandHideFullscreen { get; set; } = true;
    public string? IslandScreen { get; set; }
    public Dictionary<int, string> FanNames { get; set; } = [];

    public string FanName(int i) => FanNames.GetValueOrDefault(i) ?? $"Fan {i + 1}";
    public bool WantsFps => Mini && MiniItems.Contains("fps") || Island && (IslandSmall.Contains("fps") || Pages.Any(p => p.Items.Contains("fps")));

    static string File => Path.Combine(DataFolder, "settings.json");

    // Kurulum klasörü güncellemede yenilendiği için veriler ayrı klasörde durur.
    public static readonly string DataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KankoPCHardware.Data");

    public static Settings Load() => Log.Try("Ayarlar", new Settings(), () =>
        System.IO.File.Exists(File) ? Parse(System.IO.File.ReadAllText(File)) : new() { FirstRun = true }).Upgrade();

    public static Settings Parse(string json)
    {
        var s = JsonSerializer.Deserialize<Settings>(json, Program.Json) ?? new();
        s.SeenVersion ??= json.Contains("\"convertPageAdded\"") ? "1.6.0" : json.Contains("\"clipPageAdded\"") ? "1.5.0" : "1.4.0";
        return s;
    }

    public Settings Upgrade()
    {
        if (Pages.Count == 0) Pages = [new("genel", "Genel", IslandBig)];
        // Adaya bir kez hazır Dönüştür sayfası koyulur; kullanıcı silerse yeniden eklenmez.
        if (!ConvertPageAdded)
        {
            ConvertPageAdded = true;
            if (!Pages.Any(p => p.Items.Contains(Widgets.WidgetData.Convert))) AddPage("Dönüştür", Widgets.WidgetData.Convert);
        }
        return this;
    }

    public const int MaxPages = 6;
    static string PageName(string name, string fallback) => name.Trim() is { Length: > 0 } n ? n[..Math.Min(16, n.Length)] : fallback;
    public void AddPage(string name, params List<string> items)
    {
        if (Pages.Count < MaxPages) Pages = [.. Pages, new(Guid.NewGuid().ToString("N")[..8], PageName(name, "Sayfa"), items)];
    }
    public void RenamePage(string id, string name) => Pages = [.. Pages.Select(p => p.Id == id ? p with { Name = PageName(name, p.Name) } : p)];
    public void RemovePage(string id) { if (Pages.Count > 1) Pages = [.. Pages.Where(p => p.Id != id)]; }
    public void MovePage(string id, int by)
    {
        List<IslandPage> next = [.. Pages];
        int from = next.FindIndex(p => p.Id == id), to = from + by;
        if (from < 0 || to < 0 || to >= next.Count) return;
        (next[from], next[to]) = (next[to], next[from]);
        Pages = next;
    }

    public void Save() => SaveJson(File, this);

    /// <summary>Yarım kalan yazma eski dosyayı bozmasın diye önce geçici dosyaya yazar.</summary>
    public static void SaveJson<T>(string path, T value) => Log.Try("Kaydetme", 0, () =>
    {
        Directory.CreateDirectory(DataFolder);
        System.IO.File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value, Program.Json));
        System.IO.File.Move(path + ".tmp", path, true);
        return 0;
    });

    // Windows ile açılma ayarının tek kaynağı kayıt defteridir.
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "KankoPCHardware";

    public static bool Autostart
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue(RunName) is not null; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue(RunName, $"\"{Environment.ProcessPath}\" --tray");
            else k.DeleteValue(RunName, false);
        }
    }
}
