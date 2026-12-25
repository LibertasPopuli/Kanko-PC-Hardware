using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Kanko.Documents;

/// <summary>Dönüştürme masası: sayfa, ada ve mini pencere aynı dosyaları ve sonuçları gösterir. Yalnızca arayüz iş parçacığında kullanılır.</summary>
sealed class ConvertDesk(Settings settings, Func<string, Task<byte[]>> printPdf, Action changed)
{
    const int MaxFiles = 200;
    readonly Converter _converter = new(printPdf);
    readonly List<(string Id, Result Result)> _results = [];

    public List<string> Files { get; private set; } = [];
    public List<Target> Targets { get; private set; } = [];
    public IReadOnlyList<(string Id, Result Result)> Results => _results;
    public bool Busy { get; private set; }
    public int Done { get; private set; }
    public int Total { get; private set; }
    /// <summary>Dosya eklenince ya da iş bitince gösterilecek kısa bilgi.</summary>
    public string? Notice { get; private set; }
    /// <summary>Son bitirilen iş; yeni dosya eklenince silinir.</summary>
    public (int Ok, int Failed)? Last { get; private set; }

    public double Megabytes => settings.ConvertMb;
    public string Folder => settings.ConvertFolder is { Length: > 0 } f ? f : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Kanko Dönüştürülenler");

    public void Add(IEnumerable<string> paths)
    {
        if (Busy) { Notice = "Önce süren iş bitsin."; changed(); return; }
        // Aynı anda bırakılanlar Dosya Gezgini'ndeki sırayla dizilir: "sayfa 2", "sayfa 10"dan önce gelir.
        var added = paths.Where(p => !Files.Contains(p, StringComparer.OrdinalIgnoreCase)).Order(Comparer<string>.Create(StrCmpLogicalW)).ToList();
        var good = added.Where(p => Converter.KindOf(p) is not null && File.Exists(p)).ToList();
        var bad = added.Except(good).ToList();
        Files = [.. Files, .. good.Take(MaxFiles - Files.Count)];
        Last = null;
        Notice = bad.Count == 0 ? null : bad.Count == 1 ? $"“{Path.GetFileName(bad[0])}” desteklenmiyor." : $"{bad.Count} dosya desteklenmediği için eklenmedi.";
        Refresh();
    }

    public void Remove(int i) { if (Busy || i < 0 || i >= Files.Count) return; Files = [.. Files.Where((_, k) => k != i)]; Refresh(); }
    public void Up(int i) { if (Busy || i < 1 || i >= Files.Count) return; List<string> next = [.. Files]; (next[i], next[i - 1]) = (next[i - 1], next[i]); Files = next; Refresh(); }
    public void Clear() { if (Busy) return; Files = []; Notice = null; Last = null; Refresh(); }
    void Refresh()
    {
        Targets = Converter.Targets(Files);
        if (Files.Count > 1 && Targets.Count == 1) Notice ??= "Dosyaların türleri farklı, yalnızca tek PDF'te birleştirilebilir.";
        changed();
    }

    public async Task Run(string target)
    {
        if (Busy || !Targets.Any(t => t.Id == target)) return;
        var files = Files;
        (Busy, Done, Total, Notice, Last) = (true, 0, files.Count, null, null);
        changed();
        int ok = 0, failed = 0;
        void Finish(Result r)
        {
            if (r.Error is null) ok++; else failed++;
            _results.Insert(0, (Guid.NewGuid().ToString("N")[..8], r));
            if (_results.Count > 50) _results.RemoveAt(50);
        }
        try
        {
            if (target == "merge") Finish(await _converter.Merge(files, Folder, n => { Done = n; changed(); }));
            else foreach (var f in files) { Finish(await _converter.Run(f, target, Folder, settings.ConvertMb)); Done++; changed(); }
        }
        finally
        {
            Busy = false;
            Last = (ok, failed);
            // Hata olduysa dosyalar yerinde kalsın, yeniden denenebilsin.
            if (failed == 0) Files = [];
            Refresh();
        }
    }

    string? Output(string id) => _results.Find(r => r.Id == id).Result?.Output is { } o && Path.Exists(o) ? o : null;
    void Start(ProcessStartInfo info) { try { Process.Start(info)?.Dispose(); } catch (Exception e) { Log.Error("Dosyayı açma", e); Notice = "Bu dosyayı açacak bir program bulunamadı."; changed(); } }
    /// <summary>Yalnızca kendi ürettiği dosyaları açar.</summary>
    public void Open(string id) { if (Output(id) is { } o) Start(new(o) { UseShellExecute = true }); else Lost(); }
    public void Show(string id) { if (Output(id) is { } o) Start(new("explorer.exe", $"/select,\"{o}\"")); else Lost(); }
    void Lost() { Notice = "Dosya artık yerinde değil."; changed(); }
    public void OpenFolder() => Start(new(Log.Try("Klasör", Folder, () => Directory.CreateDirectory(Folder).FullName)) { UseShellExecute = true });

    public object State => new
    {
        type = "convert", files = Files.Select(Path.GetFileName), Targets, Busy, Done, Total, Notice, Folder, mb = settings.ConvertMb,
        results = _results.Select(r => new { r.Id, source = Path.GetFileName(r.Result.Source), name = Path.GetFileName(r.Result.Output), r.Result.Note, r.Result.Error, folder = r.Result.Output is { } o && Directory.Exists(o) }),
    };

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] static extern int StrCmpLogicalW(string a, string b);
}
