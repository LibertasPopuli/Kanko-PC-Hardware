using System.Text.Json;
using Microsoft.Win32;

namespace Kanko;

/// <summary>Kullanıcı ayarları. Pil göstergesi dışında her şey kapalı başlar.</summary>
sealed class Settings
{
    public bool Tray { get; set; }
    public bool Mini { get; set; }
    public bool Report { get; set; }
    public bool Battery { get; set; } = true;
    public bool TrayHintShown { get; set; }
    public int? MiniX { get; set; }
    public int? MiniY { get; set; }
    public List<string> Games { get; set; } = [];
    // Listeler başka iş parçacıklarından okunur; yerinde değiştirilmez, yenisiyle değiştirilir.
    public List<string> MiniItems { get; set; } = ["cpuTemp", "cpuLoad", "gpuTemp", "gpuLoad", "gpuPower", "mem", "memGb"];
    public bool Island { get; set; }
    public List<string> IslandSmall { get; set; } = ["cpuLoad", "gpuTemp"];
    public List<string> IslandBig { get; set; } = ["cpuTemp", "cpuLoad", "gpuTemp", "gpuLoad", "gpuPower", "mem", "netDown", "vol:C:"];
    public bool IslandHide { get; set; }
    public bool IslandHideFullscreen { get; set; } = true;
    public string? IslandScreen { get; set; }
    public Dictionary<int, string> FanNames { get; set; } = [];

    public string FanName(int i) => FanNames.GetValueOrDefault(i) ?? $"Fan {i + 1}";
    public bool WantsFps => Mini && MiniItems.Contains("fps") || Island && (IslandSmall.Contains("fps") || IslandBig.Contains("fps"));

    static string File => Path.Combine(DataFolder, "settings.json");

    // Kurulum klasörü güncellemede yenilendiği için veriler ayrı klasörde durur.
    public static readonly string DataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KankoPCHardware.Data");

    public static Settings Load() => Log.Try("Ayarlar", new Settings(), () =>
        System.IO.File.Exists(File) ? JsonSerializer.Deserialize<Settings>(System.IO.File.ReadAllText(File), Program.Json) ?? new() : new());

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
