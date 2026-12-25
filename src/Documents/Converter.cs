namespace Kanko.Documents;

record Target(string Id, string Name);
/// <summary>Output: oluşan dosya ya da klasör. Hata varsa boştur.</summary>
record Result(string Source, string? Output, string? Note, string? Error);

/// <summary>Bir dosyayı istenen türe çevirir. Asıl dosyaya hiçbir zaman yazılmaz.</summary>
sealed class Converter(Func<string, Task<byte[]>> printPdf)
{
    static readonly Dictionary<string, string> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image", [".jpeg"] = "image", [".jfif"] = "image", [".png"] = "image", [".webp"] = "image", [".heic"] = "image", [".heif"] = "image", [".avif"] = "image", [".tif"] = "image", [".tiff"] = "image", [".bmp"] = "image", [".gif"] = "image",
        [".pdf"] = "pdf", [".udf"] = "udf", [".docx"] = "docx", [".docm"] = "docx", [".doc"] = "doc", [".rtf"] = "doc", [".odt"] = "doc", [".txt"] = "txt",
    };
    static readonly Target[] All = [new("pdf", "PDF"), new("docx", "Word"), new("udf", "UDF"), new("txt", "Metin"), new("jpg", "JPG"), new("png", "PNG"), new("webp", "WEBP"), new("tiff", "TIFF"), new("merge", "Tek PDF yap"), new("shrink", "Küçült")];
    public static string Filter => "Desteklenen dosyalar|" + string.Join(";", Kinds.Keys.Select(k => "*" + k));
    public static string? KindOf(string file) => Kinds.GetValueOrDefault(Path.GetExtension(file));

    static string[] For(string file) => KindOf(file) switch
    {
        "image" => [.. ((string[])["pdf", "jpg", "png", "webp", "tiff"]).Where(t => t != Path.GetExtension(file).ToLowerInvariant() switch { ".jpg" or ".jpeg" or ".jfif" => "jpg", ".tif" or ".tiff" => "tiff", var x => x.TrimStart('.') }), "shrink"],
        "pdf" => ["docx", "udf", "txt", "jpg", "png", "shrink"],
        "docx" => ["pdf", "udf", "txt"],
        "doc" => ["pdf", "docx", "udf", "txt"],
        "udf" => ["pdf", "docx", "txt"],
        "txt" => ["pdf", "docx", "udf"],
        _ => [],
    };

    /// <summary>Seçilen dosyaların hepsine uyan türler.</summary>
    public static List<Target> Targets(IReadOnlyList<string> files) => files.Count == 0 ? [] :
        [.. All.Where(t => t.Id == "merge" ? files.Count > 1 : files.All(f => For(f).Contains(t.Id)))];

    public async Task<Result> Run(string file, string target, string folder, double megabytes)
    {
        try { return await Work(folder, Path.GetFileNameWithoutExtension(file), file, notes => One(file, target, megabytes, notes)); }
        catch (Exception e) { return Failed(file, e); }
    }

    /// <summary>Bütün dosyaları sırayla tek PDF'te toplar; PDF olmayanlar önce çevrilir.</summary>
    public async Task<Result> Merge(IReadOnlyList<string> files, string folder, Action<int> progress)
    {
        var current = files[0];
        try
        {
            return await Work(folder, Path.GetFileNameWithoutExtension(files[0]) + " (birleşik)", files[0], async notes =>
            {
                var parts = new List<byte[]>();
                foreach (var f in files)
                {
                    current = f;
                    parts.Add(KindOf(f) == "pdf" ? await ReadFile(f, notes) : (await One(f, "pdf", 0, notes))[0].Item3);
                    progress(parts.Count);
                }
                return [("", ".pdf", await Task.Run(() => Pdf.Merge(parts)))];
            });
        }
        catch (Exception e) { return Failed(current, e); }
    }

    static Result Failed(string file, Exception e)
    {
        if (e is not ConvertException) Log.Error("Dönüştürme", e);
        return new(file, null, null, e switch
        {
            ConvertException => e.Message,
            FileNotFoundException or DirectoryNotFoundException => "Dosya bulunamadı, taşınmış ya da silinmiş olabilir.",
            UnauthorizedAccessException => "Dosyaya ya da klasöre erişim izni yok.",
            IOException io when (io.HResult & 0xFFFF) is 32 or 33 => "Dosya başka bir programda açık. Kapatıp tekrar dene.",
            IOException io when (io.HResult & 0xFFFF) is 39 or 112 => "Diskte yer kalmadı.",
            _ => "Dönüştürülemedi. Dosya bozuk ya da alışılmadık bir yapıda olabilir.",
        });
    }

    static async Task<Result> Work(string folder, string name, string source, Func<HashSet<string>, Task<List<(string Suffix, string Ext, byte[] Data)>>> make)
    {
        var notes = new HashSet<string>();
        var files = await make(notes);
        return await Task.Run(() =>
        {
            Directory.CreateDirectory(folder);
            string output;
            if (files.Count == 1) Put(output = Free(folder, name, files[0].Ext), files[0].Data);
            else
            {
                Directory.CreateDirectory(output = Free(folder, name + " (sayfalar)", ""));
                foreach (var f in files) Put(Path.Combine(output, name + f.Suffix + f.Ext), f.Data);
            }
            return new Result(source, output, notes.Count > 0 ? string.Join(" ", notes) : null, null);
        });
    }

    /// <summary>Var olan dosyanın üzerine yazılmaz: "ad (2).pdf".</summary>
    static string Free(string folder, string name, string ext)
    {
        for (var i = 1; ; i++)
        {
            var path = Path.Combine(folder, name + (i == 1 ? "" : $" ({i})") + ext);
            if (!File.Exists(path) && !Directory.Exists(path)) return path;
        }
    }

    // Yarım kalan yazma bozuk dosya bırakmasın.
    static void Put(string path, byte[] data)
    {
        var temp = path + ".tmp";
        try { File.WriteAllBytes(temp, data); File.Move(temp, path); }
        catch { File.Delete(temp); throw; }
    }

    static async Task<byte[]> ReadFile(string file, HashSet<string> notes)
    {
        if (new FileInfo(file).Length > 500L << 20) throw new ConvertException("Dosya 500 MB'tan büyük.");
        // Word'de açık duran belge de okunabilsin diye paylaşımlı açılır.
        await using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var data = new byte[s.Length];
        await s.ReadExactlyAsync(data);
        if (data.Length == 0) throw new ConvertException("Dosya boş.");
        if (KindOf(file) == "pdf" && Pdf.Signed(data)) notes.Add("E-imza kopyaya geçmez, imzalı asıl dosyayı sakla.");
        return data;
    }

    /// <summary>Word'e iş yaptırır. Word asıl dosyaya değil, geçici kopyaya bakar.</summary>
    static async Task<byte[]> ByWord(string file, int format, HashSet<string> notes)
    {
        var temp = Directory.CreateTempSubdirectory("kanko-");
        try
        {
            var copy = Path.Combine(temp.FullName, "belge" + Path.GetExtension(file));
            await File.WriteAllBytesAsync(copy, await ReadFile(file, notes));
            var output = Path.Combine(temp.FullName, format == WordApp.Pdf ? "sonuc.pdf" : "sonuc.docx");
            await WordApp.Save(copy, output, format);
            return await File.ReadAllBytesAsync(output);
        }
        finally { Log.Try("Geçici klasör", 0, () => { temp.Delete(true); return 0; }); }
    }

    async Task<List<(string, string, byte[])>> One(string file, string target, double megabytes, HashSet<string> notes)
    {
        var kind = KindOf(file) ?? throw new ConvertException("Bu dosya türü desteklenmiyor.");
        if (kind == "doc" && !WordApp.Available) throw new ConvertException("Bu tür için bilgisayarda Microsoft Word kurulu olmalı.");
        static List<(string, string, byte[])> Single(string ext, byte[] data) => [("", ext, data)];

        if (target == "shrink")
        {
            var data = await ReadFile(file, notes);
            var max = (long)(megabytes * 1024 * 1024);
            if (data.Length <= max) throw new ConvertException($"Dosya zaten {Size(data.Length)}, sınırın altında.");
            if (kind == "image") return Single(".jpg", await Task.Run(() => Images.Shrink(data, max)) ?? throw new ConvertException("Resim bu boyuta indirilemedi."));
            var (small, reached) = await Task.Run(() => Pdf.Shrink(data, max));
            if (!reached) notes.Add($"İstenen boyuta inemedi, en fazla {Size(small.Length)} oldu.");
            return Single(".pdf", small);
        }
        if (kind == "image")
        {
            var data = await ReadFile(file, notes);
            if (target == "pdf") return Single(".pdf", await Task.Run(() => Pdf.FromImage(data)));
            var pages = await Task.Run(() => Images.To(data, target));
            return pages.Count == 1 ? Single("." + target, pages[0]) : [.. pages.Select((p, i) => ($" - {i + 1:00}", "." + target, p))];
        }
        if (kind == "pdf" && target is "jpg" or "png")
        {
            var data = await ReadFile(file, notes);
            var pages = new List<(string, string, byte[])>();
            await Task.Run(() => Pdf.ToImages(data, target == "png", (i, n, page) => pages.Add((n == 1 ? "" : $" - {(i + 1).ToString(new string('0', Math.Max(2, n.ToString().Length)))}", "." + target, page))));
            return pages;
        }
        // Word dosyaları için en iyi sonucu Word'ün kendisi verir; PDF'i Word'e çevirmek de öyle.
        if (WordApp.Available && (kind is "docx" or "doc" && target == "pdf" || kind is "doc" or "pdf" && target == "docx"))
            try
            {
                var made = await ByWord(file, target == "pdf" ? WordApp.Pdf : WordApp.Docx, notes);
                if (kind == "pdf") notes.Add("PDF'te paragraf bilgisi olmadığı için düzeni kontrol et.");
                return Single("." + target, made);
            }
            catch (ConvertException) when (kind != "doc") { notes.Add("Word kullanılamadı, görünüm yaklaşık olabilir."); }

        var doc = await Task.Run(async () => kind switch
        {
            "udf" => Udf.Read(await ReadFile(file, notes)),
            "docx" => Docx.Read(await ReadFile(file, notes)),
            "doc" => Docx.Read(await ByWord(file, WordApp.Docx, notes)),
            "pdf" => Pdf.Read(await ReadFile(file, notes)),
            _ => PlainText.Read(await ReadFile(file, notes)),
        });
        var bytes = target switch
        {
            "pdf" => await printPdf(await Task.Run(() => Html.Write(doc))),
            "docx" => await Task.Run(() => Docx.Write(doc)),
            "udf" => await Task.Run(() => Udf.Write(doc)),
            "txt" => [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(doc.Text())],
            _ => throw new ConvertException("Bu dönüşüm desteklenmiyor."),
        };
        if (kind == "docx" && target == "pdf" && !WordApp.Available) notes.Add("Word kurulu olmadığı için görünüm yaklaşık olabilir.");
        if (target == "udf") notes.Add("Göndermeden önce UYAP Editör'de kontrol et.");
        foreach (var n in doc.Notes) notes.Add(n);
        return Single("." + target, bytes);
    }

    public static string Limit(double mb) => mb.ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("tr-TR")) + " MB";
    public static string Size(long bytes) => Widgets.WidgetData.Bytes(bytes);
}
