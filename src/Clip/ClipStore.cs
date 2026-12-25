using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kanko.Clip;

/// <summary>Kopyalanmış tek bir şey. Kind: text, link, image. Resmin kendisi ayrı dosyadadır, burada küçüğü durur.</summary>
sealed record ClipItem(string Id, string Kind, string Text, long Time, bool Pinned = false, string? Hash = null, int Width = 0, int Height = 0, byte[]? Thumb = null)
{
    /// <summary>Tek satırlık kısa yazı.</summary>
    [JsonIgnore]
    public string Label
    {
        get
        {
            if (Kind == "image") return $"Resim {Width}×{Height}";
            var t = string.Join(' ', ClipStore.Cut(Text, 300).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (Kind == "link") t = t[(t.IndexOf("://", StringComparison.Ordinal) + 3)..];
            return ClipStore.Cut(t, 120);
        }
    }
}

/// <summary>
/// Pano geçmişi. Kayıtlar Windows hesabına bağlı şifreyle (DPAPI) yalnızca bu bilgisayarda tutulur.
/// Yalnızca arayüz iş parçacığından kullanılır; diske yazma arka planda yapılır.
/// </summary>
sealed class ClipStore : IDisposable
{
    public const int MaxText = 100_000;
    const int MaxItems = 300, MaxImages = 50, MaxPinned = 100, MaxTotalText = 5_000_000;
    readonly string _folder;
    readonly Action _changed;
    readonly Lock _disk = new();
    readonly Dictionary<string, Bitmap> _pictures = [];
    List<ClipItem> _items = [];
    Task _writing = Task.CompletedTask;
    int _version, _written;
    uint _ownSequence;
    string? _copied;
    long _copiedAt;

    public ClipStore(string folder, Action changed)
    {
        _folder = folder;
        _changed = changed;
        Load();
    }

    /// <summary>En yeni en başta.</summary>
    public IReadOnlyList<ClipItem> Items => _items;
    public IEnumerable<ClipItem> Recent => _items.Where(i => !i.Pinned);
    public IEnumerable<ClipItem> Pinned => _items.Where(i => i.Pinned);
    public bool JustCopied(string id) => _copied == id && Environment.TickCount64 - _copiedAt < 1500;

    string Index => Path.Combine(_folder, "items.dat");
    string PictureFile(string id) => Path.Combine(_folder, id + ".img");
    static byte[] Seal(byte[] data) => ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser);
    static byte[] Unseal(byte[] data) => ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser);
    static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public static string Cut(string s, int max) => s.Length <= max ? s : s[..(char.IsHighSurrogate(s[max - 1]) ? max - 1 : max)] + "…";

    void Load()
    {
        if (!File.Exists(Index)) return;
        try { _items = JsonSerializer.Deserialize<List<ClipItem>>(Unseal(File.ReadAllBytes(Index)), Program.Json) ?? []; }
        catch (Exception e)
        {
            // Okunamayan geçmişin üzerine yazma, kenara ayır.
            Log.Error("Pano geçmişi", e);
            Log.Try("Pano geçmişi", 0, () => { File.Move(Index, Index + ".bozuk", true); return 0; });
            return;
        }
        // Yarıda kalmış silmelerden artan resimleri temizle.
        var known = _items.Select(i => i.Id).ToHashSet();
        Log.Try("Pano resimleri", 0, () =>
        {
            foreach (var f in Directory.GetFiles(_folder, "*.img").Where(f => !known.Contains(Path.GetFileNameWithoutExtension(f)))) File.Delete(f);
            return 0;
        });
    }

    // ---- Değişiklikler ----
    public static string KindOf(string text)
    {
        var t = text.Trim();
        return t.Length < 2000 && !t.Any(char.IsWhiteSpace) && Uri.TryCreate(t, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && t.Contains("://") ? "link" : "text";
    }

    public void AddText(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxText) return;
        Add(_items.Find(i => i.Kind != "image" && i.Text == text), () => new(Guid.NewGuid().ToString("N"), KindOf(text), text, Now));
    }

    public sealed record Picture(byte[] Png, byte[] Thumb, string Hash, int Width, int Height);

    public void AddPicture(Picture p) =>
        Add(_items.Find(i => i.Hash == p.Hash), () =>
        {
            var item = new ClipItem(Guid.NewGuid().ToString("N"), "image", "", Now, false, p.Hash, p.Width, p.Height, p.Thumb);
            Directory.CreateDirectory(_folder);
            File.WriteAllBytes(PictureFile(item.Id), Seal(p.Png));
            return item;
        });

    // Aynı şey yeniden kopyalanırsa ikinci kayıt açılmaz, eskisi başa gelir.
    void Add(ClipItem? same, Func<ClipItem> create)
    {
        var item = same is null ? create() : same with { Time = Now };
        Replace([item, .. _items.Where(i => i.Id != item.Id)]);
    }

    public void Pin(string id, bool on)
    {
        if (on && Pinned.Count() >= MaxPinned) return;
        Replace([.. _items.Select(i => i.Id == id ? i with { Pinned = on } : i)]);
    }

    public void Remove(string id) => Replace([.. _items.Where(i => i.Id != id)]);
    /// <summary>Sabitlenenler kalır.</summary>
    public void Clear() => Replace([.. Pinned]);

    public void Expire(int days)
    {
        var oldest = Now - days * 86_400_000L;
        if (Recent.Any(i => i.Time < oldest)) Replace([.. _items.Where(i => i.Pinned || i.Time >= oldest)]);
    }

    void Replace(List<ClipItem> next)
    {
        int count = 0, images = 0; long total = 0;
        next = [.. next.Where(i => i.Pinned || ++count <= MaxItems && (total += i.Text.Length) <= MaxTotalText && (i.Kind != "image" || ++images <= MaxImages))];
        var gone = _items.Where(i => i.Kind == "image").Select(i => i.Id).Except(next.Select(i => i.Id)).ToList();
        foreach (var id in gone) if (_pictures.Remove(id, out var b)) b.Dispose();
        _items = next;
        var version = ++_version;
        _writing = Task.Run(async () =>
        {
            await Task.Delay(300); // art arda kopyalarda bir kez yazılsın
            Write(next, version);
            Log.Try("Pano resmi silme", 0, () => { foreach (var id in gone) File.Delete(PictureFile(id)); return 0; });
        });
        _changed();
    }

    void Write(List<ClipItem> items, int version)
    {
        lock (_disk)
        {
            if (version <= _written || version < Volatile.Read(ref _version)) return;
            Log.Try("Pano kaydetme", 0, () =>
            {
                Directory.CreateDirectory(_folder);
                File.WriteAllBytes(Index + ".tmp", Seal(JsonSerializer.SerializeToUtf8Bytes(items, Program.Json)));
                File.Move(Index + ".tmp", Index, true);
                _written = version;
                return 0;
            });
        }
    }

    // ---- Arama: büyük/küçük harf ve Türkçe harf farkı gözetmez, "musteki" yazınca "MÜŞTEKİ" bulunur ----
    public static string Fold(string s) => string.Create(s.Length, s, (to, from) =>
    {
        for (var i = 0; i < to.Length; i++)
            to[i] = from[i] switch { 'İ' or 'I' or 'ı' or 'î' or 'Î' => 'i', 'Ş' or 'ş' => 's', 'Ğ' or 'ğ' => 'g', 'Ü' or 'ü' or 'û' or 'Û' => 'u', 'Ö' or 'ö' => 'o', 'Ç' or 'ç' => 'c', 'â' or 'Â' => 'a', var c => char.ToLowerInvariant(c) };
    });

    public List<string> Find(string query)
    {
        var q = Fold(query.Trim());
        return [.. _items.Where(i => Fold(i.Kind == "image" ? i.Label : i.Text).Contains(q, StringComparison.Ordinal)).Select(i => i.Id)];
    }

    /// <summary>Küçük pencerelerde çizilecek resim.</summary>
    public Bitmap? Thumbnail(ClipItem item)
    {
        if (_pictures.TryGetValue(item.Id, out var b)) return b;
        if (item.Thumb is null) return null;
        return Log.Try<Bitmap?>("Pano küçük resmi", null, () =>
        {
            using var stream = new MemoryStream(item.Thumb);
            using var image = Image.FromStream(stream);
            return _pictures[item.Id] = new Bitmap(image);
        });
    }

    // ---- Windows panosu ----
    /// <summary>Kaydı panoya geri koyar. Yapıştırmayı kullanıcı yapar; hiçbir programa tuş gönderilmez.</summary>
    public bool Copy(string id)
    {
        if (_items.Find(i => i.Id == id) is not { } item) return false;
        var ok = Log.Try("Panoya koyma", false, () =>
        {
            var data = new DataObject();
            using var stream = item.Kind == "image" ? new MemoryStream(Unseal(File.ReadAllBytes(PictureFile(id)))) : null;
            using var image = stream is null ? null : new Bitmap(stream);
            if (image is null) data.SetText(item.Text, TextDataFormat.UnicodeText); else data.SetImage(image);
            Clipboard.SetDataObject(data, true, 6, 50);
            return true;
        });
        _ownSequence = GetClipboardSequenceNumber();
        if (ok) { _copied = id; _copiedAt = Environment.TickCount64; }
        return ok;
    }

    /// <summary>Panodaki yeni şeyi kaydeder. Pano başka programdaysa false döner, sonra yeniden denenir.</summary>
    public bool Capture()
    {
        if (GetClipboardSequenceNumber() == _ownSequence || IsPrivate()) return true;
        try
        {
            if (Clipboard.ContainsText(TextDataFormat.UnicodeText) && Clipboard.GetText(TextDataFormat.UnicodeText) is { } text && !string.IsNullOrWhiteSpace(text))
            {
                AddText(text);
                return true;
            }
            if (!Clipboard.ContainsImage()) return true;
            var image = Clipboard.GetImage();
            if (image is null) return false;
            if ((long)image.Width * image.Height > 40_000_000) { image.Dispose(); return true; }
            var ui = SynchronizationContext.Current;
            Task.Run(() =>
            {
                using (image)
                    if (Log.Try("Pano resmi", null, () => Encode(image)) is { } p)
                        ui?.Post(_ => Log.Try("Pano resmi", 0, () => { AddPicture(p); return 0; }), null);
            });
            return true;
        }
        catch (ExternalException) { return false; }
        catch (Exception e) { Log.Error("Pano okuma", e); return true; }
    }

    public static Picture Encode(Image image)
    {
        using var png = new MemoryStream();
        image.Save(png, ImageFormat.Png);
        var scale = Math.Min(1, Math.Min(360f / image.Width, 200f / image.Height));
        using var small = new Bitmap(Math.Max(1, (int)(image.Width * scale)), Math.Max(1, (int)(image.Height * scale)), PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(small))
        {
            g.Clear(Color.FromArgb(32, 28, 24));
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(image, 0, 0, small.Width, small.Height);
        }
        using var jpg = new MemoryStream();
        small.Save(jpg, ImageFormat.Jpeg);
        var bytes = png.ToArray();
        return new(bytes, jpg.ToArray(), Convert.ToHexString(SHA256.HashData(bytes)), image.Width, image.Height);
    }

    // Parola yöneticilerinin "geçmişe alma" işaretleri. Windows'un kendi pano geçmişi de bunlara uyar.
    static readonly uint Excluded = RegisterClipboardFormatW("ExcludeClipboardContentFromMonitorProcessing"),
        Ignored = RegisterClipboardFormatW("Clipboard Viewer Ignore"), History = RegisterClipboardFormatW("CanIncludeInClipboardHistory");

    static bool IsPrivate()
    {
        if (IsClipboardFormatAvailable(Excluded) || IsClipboardFormatAvailable(Ignored)) return true;
        if (!IsClipboardFormatAvailable(History)) return false;
        for (var i = 0; i < 10; i++, Thread.Sleep(10))
        {
            if (!OpenClipboard(0)) continue;
            try
            {
                var handle = GetClipboardData(History);
                var p = handle == 0 ? 0 : GlobalLock(handle);
                if (p == 0) return true;
                try { return GlobalSize(handle) < 4 || Marshal.ReadInt32(p) == 0; }
                finally { GlobalUnlock(handle); }
            }
            finally { CloseClipboard(); }
        }
        return true; // işaret okunamadıysa kaydetmemek daha güvenli
    }

    public void Dispose()
    {
        // Bekleyen silme ve yazma işleri bitsin
        Log.Try("Pano kapanış", false, () => _writing.Wait(2000));
        Write(_items, _version);
        foreach (var b in _pictures.Values) b.Dispose();
        _pictures.Clear();
    }

    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormatW(string name);
    [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] static extern bool OpenClipboard(nint window);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern nint GetClipboardData(uint format);
    [DllImport("kernel32.dll")] static extern nint GlobalLock(nint handle);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(nint handle);
    [DllImport("kernel32.dll")] static extern nuint GlobalSize(nint handle);
}
