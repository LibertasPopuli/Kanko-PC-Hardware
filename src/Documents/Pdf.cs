using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using ImageMagick;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using UglyToad.PdfPig.Content;

namespace Kanko.Documents;

static class Pdf
{
    const string Locked = "PDF parolalı, önce parolasını kaldırman gerekiyor.", Broken = "PDF bozuk, açılamadı.";

    static PdfDocument Open(byte[] file, PdfDocumentOpenMode mode)
    {
        try { return PdfReader.Open(new MemoryStream(file), mode); }
        catch (PdfReaderException e) { throw new ConvertException(e.Message.Contains("password", StringComparison.OrdinalIgnoreCase) ? Locked : Broken); }
        catch (Exception e) when (e is not ConvertException) { Log.Error("PDF okuma", e); throw new ConvertException(Broken); }
    }

    static byte[] Save(PdfDocument d) { using var s = new MemoryStream(); d.Save(s, false); return s.ToArray(); }

    /// <summary>İmza alanı izi; dönüştürülen kopyada imza geçersiz olur.</summary>
    public static bool Signed(byte[] file) => file.AsSpan().IndexOf("/ByteRange"u8) >= 0;

    public static byte[] Merge(IEnumerable<byte[]> files)
    {
        using var to = new PdfDocument();
        foreach (var f in files)
        {
            using var from = Open(f, PdfDocumentOpenMode.Import);
            for (var i = 0; i < from.PageCount; i++) to.AddPage(from.Pages[i]);
        }
        return Save(to);
    }

    /// <summary>Her resim bir A4 sayfasına, oranı bozulmadan ve sayfa yönü resme göre seçilerek yerleşir.</summary>
    public static byte[] FromImage(byte[] image)
    {
        using var to = new PdfDocument();
        foreach (var (data, width, height) in Images.ForPdf(image))
        {
            var page = to.AddPage();
            var (w, h) = width > height ? (841.9, 595.3) : (595.3, 841.9);
            (page.Width, page.Height) = (XUnit.FromPoint(w), XUnit.FromPoint(h));
            using var x = XImage.FromStream(new MemoryStream(data));
            // Tam sayfa taramalar kenarına kadar basılır; küçük resimler büyütülüp bulanıklaştırılmaz.
            var scale = Math.Min(Math.Min(w / width, h / height), 72 / 96.0);
            using var g = XGraphics.FromPdfPage(page);
            g.DrawImage(x, (w - width * scale) / 2, (h - height * scale) / 2, width * scale, height * scale);
        }
        return Save(to);
    }

    // ---- Küçültme: yazılara dokunulmaz, içindeki resimler küçültülür ----
    public static (byte[] Data, bool Reached) Shrink(byte[] file, long max)
    {
        byte[]? best = null;
        foreach (var (side, quality) in ((int, uint)[])[(1754, 75), (1500, 65), (1240, 55), (1000, 45), (800, 35)])
        {
            using var d = Open(file, PdfDocumentOpenMode.Modify);
            var changed = 0;
            foreach (var o in d.Internals.GetAllObjects().OfType<PdfDictionary>().Where(o => o.Elements.GetName("/Subtype") == "/Image" && o.Stream is not null))
                changed += Log.Try("PDF resmi", 0, () => Shrink(o, side, quality) ? 1 : 0);
            d.Options.CompressContentStreams = true;
            var next = Save(d);
            if (best is null || next.Length < best.Length) best = next;
            if (best.Length <= max) return (best, true);
            if (changed == 0) break;
        }
        if (best!.Length >= file.Length * 0.97) throw new ConvertException("Bu PDF daha fazla küçültülemiyor.");
        return (best, false);
    }

    static PdfItem? Follow(PdfItem? i) => i is PdfReference r ? r.Value : i;

    static int Channels(PdfDictionary o)
    {
        var cs = Follow(o.Elements["/ColorSpace"]);
        if (cs is PdfName n) return n.Value switch { "/DeviceRGB" => 3, "/DeviceGray" => 1, _ => 0 };
        if (cs is not PdfArray { Elements.Count: > 1 } a) return 0;
        return a.Elements.GetName(0) switch { "/CalRGB" => 3, "/CalGray" => 1, "/ICCBased" when Follow(a.Elements[1]) is PdfDictionary icc => icc.Elements.GetInteger("/N") is var c and (1 or 3) ? c : 0, _ => 0 };
    }

    static bool Shrink(PdfDictionary o, int side, uint quality)
    {
        if (o.Elements.GetBoolean("/ImageMask") || o.Elements["/Decode"] is not null || o.Elements["/Mask"] is not null || Channels(o) is var channels && channels == 0) return false;
        var filter = Follow(o.Elements["/Filter"]) switch { PdfName n => n.Value, PdfArray { Elements.Count: 1 } a => a.Elements.GetName(0), _ => "" };
        int w = o.Elements.GetInteger("/Width"), h = o.Elements.GetInteger("/Height");
        if (w < 64 || h < 64) return false;
        MagickImage image;
        if (filter == "/DCTDecode") image = new MagickImage(o.Stream!.Value, MagickFormat.Jpeg);
        else if (filter == "/FlateDecode" && o.Elements.GetInteger("/BitsPerComponent") == 8)
        {
            var raw = o.Stream!.UnfilteredValue;
            if (raw.Length != (long)w * h * channels) return false;
            image = new MagickImage(raw, new MagickReadSettings { Format = channels == 3 ? MagickFormat.Rgb : MagickFormat.Gray, Width = (uint)w, Height = (uint)h, Depth = 8 });
        }
        else return false;
        using (image)
        {
            if (image.ColorSpace is not (ColorSpace.sRGB or ColorSpace.Gray or ColorSpace.RGB)) return false;
            if (Images.Smaller(image, side, quality, o.Stream!.Value.Length) is not { } small) return false;
            o.Stream.Value = small.Data;
            o.Elements.SetName("/Filter", "/DCTDecode");
            o.Elements.Remove("/DecodeParms");
            o.Elements.SetName("/ColorSpace", small.Gray ? "/DeviceGray" : "/DeviceRGB");
            o.Elements.SetInteger("/BitsPerComponent", 8);
            o.Elements.SetInteger("/Width", small.Width);
            o.Elements.SetInteger("/Height", small.Height);
            return true;
        }
    }

    // ---- Yazıya çevirme ----
    sealed record Line(List<Word> Words, double Left, double Right, double Base, double Size);

    /// <summary>PDF'te paragraf bilgisi yoktur; satırların yerine ve aralığına bakılarak kurulur.</summary>
    public static Doc Read(byte[] file)
    {
        UglyToad.PdfPig.PdfDocument pdf;
        try { pdf = UglyToad.PdfPig.PdfDocument.Open(file); }
        catch (UglyToad.PdfPig.Exceptions.PdfDocumentEncryptedException) { throw new ConvertException(Locked); }
        catch (Exception e) { Log.Error("PDF okuma", e); throw new ConvertException(Broken); }
        using (pdf)
        {
            var doc = new Doc();
            var empty = 0;
            var pages = pdf.GetPages().Select(p => (p.Width, p.Height, Lines: Lines(p))).ToList();
            var full = pages.Where(p => p.Lines.Count > 0).ToList();
            if (full.Count == 0) throw new ConvertException("Bu PDF taranmış görünüyor, içinde seçilebilir yazı yok.");
            doc.Landscape = full[0].Width > full[0].Height;
            doc.Left = Math.Clamp(full.Min(p => p.Lines.Min(l => l.Left)), 20, 120);
            doc.Right = Math.Clamp(full.Min(p => p.Width - p.Lines.Max(l => l.Right)), 20, 120);
            doc.Top = Math.Clamp(full.Min(p => p.Height - p.Lines[0].Base - p.Lines[0].Size), 20, 120);
            doc.Bottom = Math.Clamp(full.Min(p => p.Lines[^1].Base), 20, 90);
            double left = full.Min(p => p.Lines.Min(l => l.Left)), right = full.Max(p => p.Lines.Max(l => l.Right));
            foreach (var p in pages)
            {
                if (p.Lines.Count == 0) { empty++; continue; }
                if (doc.Body.Count > 0) doc.Body.Add(new PageBreak());
                Paragraphs(doc, p.Lines, left, right);
            }
            doc.Notes.Add("PDF'te paragraf bilgisi olmadığı için düzeni kontrol et.");
            if (empty > 0) doc.Notes.Add($"{empty} sayfa taranmış, yazısı alınamadı.");
            return doc;
        }
    }

    static List<Line> Lines(Page page)
    {
        var rows = new List<List<Word>>();
        foreach (var w in page.GetWords().Where(w => w.Text.Trim().Length > 0).OrderByDescending(w => w.Letters[0].StartBaseLine.Y))
        {
            var y = w.Letters[0].StartBaseLine.Y;
            var row = rows.LastOrDefault(r => Math.Abs(r[0].Letters[0].StartBaseLine.Y - y) < Math.Max(2, w.Letters[0].PointSize * .35));
            if (row is null) rows.Add([w]); else row.Add(w);
        }
        return [.. rows.Select(r =>
        {
            var words = r.OrderBy(w => w.BoundingBox.Left).ToList();
            return new Line(words, words[0].BoundingBox.Left, words.Max(w => w.BoundingBox.Right), words[0].Letters[0].StartBaseLine.Y, words.GroupBy(w => Math.Round(w.Letters[0].PointSize)).MaxBy(g => g.Count())!.Key);
        })];
    }

    static void Paragraphs(Doc doc, List<Line> lines, double left, double right)
    {
        double width = Math.Max(1, right - left);
        // Kısa ve iki yanı boş satır ortalıdır.
        bool Centered(Line l) => l.Left - left > width * .06 && Math.Abs(l.Left + l.Right - left - right) < width * .05;
        var gaps = lines.Zip(lines.Skip(1), (a, b) => a.Base - b.Base).Where(g => g > 0).Order().ToList();
        var normal = gaps.Count > 0 ? gaps[gaps.Count / 2] : 14;
        for (var i = 0; i < lines.Count;)
        {
            var first = lines[i];
            var group = new List<Line> { first };
            var centered = Centered(first);
            var end = i + 1;
            for (; end < lines.Count && !centered; end++)
            {
                Line last = lines[end - 1], next = lines[end];
                // Önceki satır sağa kadar doluysa ve yeni satır içeriden başlamıyorsa paragraf sürüyor.
                if (last.Right < right - width * .12 || last.Base - next.Base > Math.Max(normal * 1.35, last.Size * 1.9) || Math.Abs(next.Size - first.Size) > 1 || Centered(next)) break;
                if (next.Left > (group.Count > 1 ? group[1].Left : Math.Min(first.Left, left + width * .1)) + 8) break;
                group.Add(next);
            }
            var margin = group.Count > 1 ? group.Skip(1).Min(l => l.Left) : first.Left;
            var p = new Para
            {
                Align = centered ? Align.Center : group.Count == 1 && first.Left > left + width * .5 && right - first.Right < width * .03 ? Align.Right
                    : group.Count > 2 && group.SkipLast(1).All(l => right - l.Right < width * .02) ? Align.Justify : Align.Left,
                Before = i > 0 ? Math.Clamp(lines[i - 1].Base - first.Base - Math.Max(normal, first.Size * 1.17), 0, 60) : 0,
            };
            if (p.Before < 3) p.Before = 0;
            if (p.Align is Align.Left or Align.Justify) { p.Left = Snap(margin - left); p.First = Snap(first.Left - margin); }
            foreach (var l in group)
                for (var k = 0; k < l.Words.Count; k++)
                {
                    var w = l.Words[k];
                    var letter = w.Letters[0];
                    var font = letter.FontName ?? "";
                    var gap = k == 0 ? 0 : w.BoundingBox.Left - l.Words[k - 1].BoundingBox.Right;
                    var before = k > 0 ? gap > l.Size * 1.8 ? "\t" : " " : ReferenceEquals(l, first) ? "" : " ";
                    // Satır sonunda bölünen kelime birleşir.
                    if (k == 0 && before == " " && p.Runs.LastOrDefault() is { } last && last.Text.EndsWith('-') && last.Text.Length > 1 && char.IsLower(last.Text[^2]) && char.IsLower(w.Text[0])) { p.Runs[^1] = last with { Text = last.Text[..^1] }; before = ""; }
                    Udf.Add(p, new Run(before + w.Text) { Family = Family(font), Size = Math.Clamp(Math.Round(letter.PointSize), 4, 100), Bold = font.Contains("Bold", StringComparison.OrdinalIgnoreCase) || font.Contains("Black", StringComparison.OrdinalIgnoreCase), Italic = font.Contains("Italic", StringComparison.OrdinalIgnoreCase) || font.Contains("Oblique", StringComparison.OrdinalIgnoreCase) });
                }
            doc.Body.Add(p);
            i = end;
        }
    }

    static double Snap(double v) => Math.Abs(v) < 3 ? 0 : Math.Round(v, 1);
    static string Family(string font) => ((string, string)[])[("Arial", "Arial"), ("Helvetica", "Arial"), ("LiberationSans", "Arial"), ("Calibri", "Calibri"), ("Carlito", "Calibri"), ("Cambria", "Cambria"), ("Verdana", "Verdana"), ("Tahoma", "Tahoma"), ("Courier", "Courier New"), ("Georgia", "Georgia"), ("Garamond", "Garamond"), ("Segoe", "Segoe UI")]
        is var known && known.FirstOrDefault(k => font.Replace(" ", "").Contains(k.Item1, StringComparison.OrdinalIgnoreCase)).Item2 is { } f ? f : "Times New Roman";

    // ---- Sayfaları resme çevirme (PDFium) ----
    static readonly Lock Pdfium = new();
    static bool _ready;

    public static unsafe void ToImages(byte[] file, bool png, Action<int, int, byte[]> page)
    {
        lock (Pdfium)
        {
            if (!_ready) { FPDF_InitLibrary(); _ready = true; }
            fixed (byte* data = file)
            {
                var doc = FPDF_LoadMemDocument64(data, (nuint)file.Length, 0);
                if (doc == 0) throw new ConvertException(FPDF_GetLastError() == 4 ? Locked : Broken);
                // Doldurulmuş form alanları da çizilsin.
                var info = NativeMemory.AllocZeroed(1024);
                *(int*)info = 2;
                var form = FPDFDOC_InitFormFillEnvironment(doc, info);
                try
                {
                    var count = FPDF_GetPageCount(doc);
                    for (var i = 0; i < count; i++)
                    {
                        var p = FPDF_LoadPage(doc, i);
                        if (p == 0) throw new ConvertException(Broken);
                        try
                        {
                            double pw = FPDF_GetPageWidthF(p), ph = FPDF_GetPageHeightF(p), dpi = Math.Min(200, 72 * 6000 / Math.Max(pw, ph));
                            int w = Math.Max(1, (int)(pw * dpi / 72)), h = Math.Max(1, (int)(ph * dpi / 72));
                            using var bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
                            var bits = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                            var target = FPDFBitmap_CreateEx(w, h, 3, bits.Scan0, bits.Stride);
                            FPDFBitmap_FillRect(target, 0, 0, w, h, 0xFFFFFFFF);
                            FPDF_RenderPageBitmap(target, p, 0, 0, w, h, 0, 1);
                            if (form != 0) FPDF_FFLDraw(form, target, p, 0, 0, w, h, 0, 1);
                            FPDFBitmap_Destroy(target);
                            bmp.UnlockBits(bits);
                            bmp.SetResolution((float)dpi, (float)dpi);
                            using var s = new MemoryStream();
                            if (png) bmp.Save(s, ImageFormat.Png);
                            else
                            {
                                using var options = new EncoderParameters(1);
                                options.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 90L);
                                bmp.Save(s, ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid), options);
                            }
                            page(i, count, s.ToArray());
                        }
                        finally { FPDF_ClosePage(p); }
                    }
                }
                finally
                {
                    if (form != 0) FPDFDOC_ExitFormFillEnvironment(form);
                    NativeMemory.Free(info);
                    FPDF_CloseDocument(doc);
                }
            }
        }
    }

    [DllImport("pdfium")] static extern void FPDF_InitLibrary();
    [DllImport("pdfium")] static extern unsafe nint FPDF_LoadMemDocument64(byte* data, nuint size, nint password);
    [DllImport("pdfium")] static extern uint FPDF_GetLastError();
    [DllImport("pdfium")] static extern int FPDF_GetPageCount(nint doc);
    [DllImport("pdfium")] static extern nint FPDF_LoadPage(nint doc, int index);
    [DllImport("pdfium")] static extern float FPDF_GetPageWidthF(nint page);
    [DllImport("pdfium")] static extern float FPDF_GetPageHeightF(nint page);
    [DllImport("pdfium")] static extern nint FPDFBitmap_CreateEx(int w, int h, int format, nint scan0, int stride);
    [DllImport("pdfium")] static extern int FPDFBitmap_FillRect(nint bitmap, int x, int y, int w, int h, uint color);
    [DllImport("pdfium")] static extern void FPDF_RenderPageBitmap(nint bitmap, nint page, int x, int y, int w, int h, int rotate, int flags);
    [DllImport("pdfium")] static extern void FPDFBitmap_Destroy(nint bitmap);
    [DllImport("pdfium")] static extern void FPDF_ClosePage(nint page);
    [DllImport("pdfium")] static extern void FPDF_CloseDocument(nint doc);
    [DllImport("pdfium")] static extern unsafe nint FPDFDOC_InitFormFillEnvironment(nint doc, void* info);
    [DllImport("pdfium")] static extern void FPDFDOC_ExitFormFillEnvironment(nint form);
    [DllImport("pdfium")] static extern void FPDF_FFLDraw(nint form, nint bitmap, nint page, int x, int y, int w, int h, int rotate, int flags);
}
