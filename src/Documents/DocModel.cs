using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Kanko.Documents;

/// <summary>Kullanıcıya gösterilecek, anlaşılır dönüştürme hatası.</summary>
sealed class ConvertException(string message) : Exception(message);

/// <summary>Bütün belge türlerinin çevrildiği ortak yapı. Ölçüler punto.</summary>
sealed class Doc
{
    public double Left = 70.9, Right = 70.9, Top = 70.9, Bottom = 70.9;
    public bool Landscape, PageNumbers;
    public List<Block> Body = [];
    public List<Para> Header = [], Footer = [];
    public HashSet<string> Notes = [];
    /// <summary>Durak tanımlanmamışsa sekmelerin aralığı. UYAP Editör'de 2,5 cm, Word'de 1,25 cm.</summary>
    public double TabStep = 35.4;
    /// <summary>Sekme içeren paragrafın bütün durakları, varsayılan olanlar dahil.</summary>
    public List<TabStop> Stops(Para p)
    {
        if (!p.Text.Contains('\t')) return p.Tabs;
        var last = p.Tabs.Count > 0 ? p.Tabs[^1].At : 0;
        return [.. p.Tabs, .. Enumerable.Range(1, 60).Select(i => Math.Round(i * TabStep, 2)).Where(at => at > last + 1 && at < TextWidth).Select(at => new TabStop(at, 0))];
    }
    public double Width => Landscape ? 841.9 : 595.3;
    public double Height => Landscape ? 595.3 : 841.9;
    public double TextWidth => Math.Max(50, Width - Left - Right);

    public IEnumerable<Para> Paras => Body.SelectMany(b => b switch { Para p => [p], Table t => t.Rows.SelectMany(r => r.Cells).SelectMany(c => c.Paras), _ => Enumerable.Empty<Para>() });
    public string Text()
    {
        var lines = new List<string>();
        foreach (var b in Body)
            if (b is Para p) lines.Add(p.Text);
            else if (b is Table t) lines.AddRange(t.Rows.Select(r => string.Join("\t", r.Cells.Select(c => string.Join(" ", c.Paras.Select(q => q.Text).Where(s => s.Length > 0))))));
        return string.Join("\r\n", lines) + "\r\n";
    }
}

abstract class Block;
sealed class PageBreak : Block;
enum Align { Left, Center, Right, Justify }
/// <summary>TabKind: UDF'deki numaralar (0 sol, 1 sağ, 2 orta, 3 ondalık).</summary>
readonly record struct TabStop(double At, int Kind);

sealed class Para : Block
{
    public List<Run> Runs = [];
    public Align Align;
    /// <summary>First, ilk satırın Left'e göre farkıdır; asılı girintide eksidir.</summary>
    public double Left, Right, First, Before, After;
    /// <summary>Tek satırın üstüne eklenen oran: 0,5 = bir buçuk satır.</summary>
    public double Spacing;
    public List<TabStop> Tabs = [];
    public string Text => string.Concat(Runs.Select(r => r.Text));
    public double Size => Runs.Count > 0 ? Runs.Max(r => r.Size) : 12;
}

sealed record Run(string Text)
{
    public string Family { get; init; } = "Times New Roman";
    public double Size { get; init; } = 12;
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public bool Underline { get; init; }
    public bool Strike { get; init; }
    public int? Color { get; init; }       // RRGGBB
    public int? Back { get; init; }
    public Picture? Image { get; init; }
    public bool SameLook(Run o) => Image is null && o.Image is null && this with { Text = "" } == o with { Text = "" };
}
sealed record Picture(byte[] Data, double Width, double Height)
{
    public string Mime => Data switch { [0x89, 0x50, ..] => "image/png", [0xFF, 0xD8, ..] => "image/jpeg", [0x47, 0x49, ..] => "image/gif", [0x42, 0x4D, ..] => "image/bmp", _ => "" };
}

sealed class Table : Block
{
    /// <summary>Sütun genişliklerinin oranları.</summary>
    public List<double> Columns = [];
    public List<Row> Rows = [];
    public bool Border = true;

    /// <summary>Aşağı doğru birleşen hücrelerin altına "devam" hücreleri koyar; Word her satırda bütün hücreleri ister.</summary>
    public void FillMerged()
    {
        if (!Rows.Any(r => r.Cells.Any(c => c.Down > 1))) return;
        var open = new Dictionary<int, (int Span, int Left)>();
        foreach (var r in Rows)
        {
            List<Cell> cells = [];
            Dictionary<int, (int, int)> next = [];
            var col = 0;
            void Continue() { while (open.TryGetValue(col, out var o)) { cells.Add(new() { Span = o.Span, Continued = true }); if (o.Left > 1) next[col] = (o.Span, o.Left - 1); col += o.Span; } }
            foreach (var c in r.Cells)
            {
                Continue();
                cells.Add(c);
                if (c.Down > 1) next[col] = (c.Span, c.Down - 1);
                col += c.Span;
            }
            Continue();
            r.Cells = cells;
            open = next;
        }
        var width = Rows.Max(r => r.Cells.Sum(c => c.Span));
        if (Columns.Count < width) Columns = [.. Enumerable.Repeat(1.0, width)];
    }
}
sealed class Row { public List<Cell> Cells = []; public List<double> Own = []; }
sealed class Cell { public List<Para> Paras = []; public int Span = 1, Down = 1; public int? Back; /** <summary>Yukarıdaki hücrenin devamı.</summary> */ public bool Continued; }

/// <summary>Güvenilmeyen ZIP/XML dosyaları için sınırlar.</summary>
static class SafeXml
{
    const long Max = 256 << 20;

    public static byte[] Read(ZipArchiveEntry entry)
    {
        using var from = entry.Open();
        using var to = new MemoryStream();
        var buffer = new byte[81920];
        for (int n; (n = from.Read(buffer)) > 0;)
        {
            to.Write(buffer, 0, n);
            if (to.Length > Max) throw new ConvertException("Dosya beklenenden çok büyük, güvenlik için açılmadı.");
        }
        return to.ToArray();
    }

    public static XDocument Parse(byte[] xml)
    {
        using var reader = XmlReader.Create(new MemoryStream(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    /// <summary>XML'de yazılamayan denetim karakterlerini atar.</summary>
    public static string Clean(string s) => s.All(XmlConvert.IsXmlChar) ? s : new string([.. s.Where((c, i) => XmlConvert.IsXmlChar(c) || char.IsSurrogate(c) &&
        (char.IsHighSurrogate(c) ? i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) : i > 0 && char.IsHighSurrogate(s[i - 1])))]);
    public static string Escape(string s) => Clean(s).Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
}

static partial class PlainText
{
    /// <summary>UTF-8 değilse eski Türkçe Windows kodlaması sayılır.</summary>
    public static string Decode(byte[] b)
    {
        if (b is [0xEF, 0xBB, 0xBF, ..]) return Encoding.UTF8.GetString(b, 3, b.Length - 3);
        if (b is [0xFF, 0xFE, ..]) return Encoding.Unicode.GetString(b, 2, b.Length - 2);
        if (b is [0xFE, 0xFF, ..]) return Encoding.BigEndianUnicode.GetString(b, 2, b.Length - 2);
        try { return new UTF8Encoding(false, true).GetString(b); }
        catch (DecoderFallbackException) { return Turkish.GetString(b); }
    }

    public static readonly Encoding Turkish = CodePagesEncodingProvider.Instance.GetEncoding(1254)!;

    public static Doc Read(byte[] b)
    {
        var text = NewLine().Replace(Decode(b), "\n").TrimEnd('\n');
        var doc = new Doc();
        foreach (var page in text.Split('\f').Select((t, i) => (t, i)))
        {
            if (page.i > 0) doc.Body.Add(new PageBreak());
            foreach (var line in page.t.Split('\n')) doc.Body.Add(new Para { Runs = line.Length > 0 ? [new(line)] : [] });
        }
        return doc;
    }

    [GeneratedRegex("\r\n|\r")] private static partial Regex NewLine();
}
