using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace Kanko.Documents;

/// <summary>
/// UYAP Doküman Editörü biçimi. Resmî belgesi yoktur; yapı bilgisi uyap-udf projesinden (MIT, Fevzi Yaşkır) ve örnek dosyalardandır.
/// ZIP içinde content.xml: bütün metin tek parçadır, paragraflar metne konum ve uzunlukla başvurur.
/// </summary>
static class Udf
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static string? A(XElement e, string name) => (string?)e.Attribute(name);
    static double D(XElement e, string name, double fallback = 0) => double.TryParse(A(e, name), NumberStyles.Float, Inv, out var v) && double.IsFinite(v) ? v : fallback;
    static bool B(string? v) => string.Equals(v, "true", StringComparison.OrdinalIgnoreCase);
    static int? Rgb(string? v) => int.TryParse(v, out var c) ? c & 0xFFFFFF : null;

    public static Doc Read(byte[] file)
    {
        byte[] xml;
        var signed = false;
        if (file is [0x50, 0x4B, ..])
        {
            using var zip = Open(file);
            xml = SafeXml.Read(zip.GetEntry("content.xml") ?? throw new ConvertException("Bu dosya bir UYAP belgesi değil."));
            signed = zip.Entries.Any(e => e.Name.EndsWith(".sgn", StringComparison.OrdinalIgnoreCase));
        }
        else xml = file;
        XElement root;
        try { root = SafeXml.Parse(xml).Root!; }
        catch (System.Xml.XmlException) { throw new ConvertException("UDF dosyası bozuk, açılamadı."); }
        if (root.Name.LocalName != "template") throw new ConvertException("Bu dosya bir UYAP belgesi değil.");
        var doc = new Reader(root).Read();
        if (signed) doc.Notes.Add("E-imza kopyaya geçmez, imzalı asıl dosyayı sakla.");
        return doc;
    }

    static ZipArchive Open(byte[] file)
    {
        try { return new ZipArchive(new MemoryStream(file)); }
        catch (InvalidDataException) { throw new ConvertException("Dosya bozuk, açılamadı."); }
    }

    sealed class Reader(XElement root)
    {
        // XML satır sonlarını \n yapar; konumlar da buna göredir.
        readonly string _text = root.Element("content")?.Value ?? "";
        readonly Dictionary<string, XElement> _styles = (root.Element("styles") ?? root.Element("style"))?.Elements("style").GroupBy(s => A(s, "name") ?? "").ToDictionary(g => g.Key, g => g.First()) ?? [];
        readonly Dictionary<string, string> _fields = root.Element("data")?.Elements().GroupBy(e => e.Name.LocalName).ToDictionary(g => g.Key, g => g.First().Value) ?? [];
        readonly Dictionary<(string, int), int> _counters = [];

        public Doc Read()
        {
            var doc = new Doc { Left = 42.5, Right = 42.5, Top = 42.5, Bottom = 42.5, TabStep = 70.866 };
            if (root.Element("properties")?.Element("pageFormat") is { } page)
            {
                (doc.Left, doc.Right, doc.Top, doc.Bottom) = (D(page, "leftMargin", 42.5), D(page, "rightMargin", 42.5), D(page, "topMargin", 42.5), D(page, "bottomMargin", 42.5));
                doc.Landscape = A(page, "paperOrientation") == "2";
            }
            foreach (var e in root.Element("elements")?.Elements() ?? [])
                switch (e.Name.LocalName)
                {
                    case "paragraph": doc.Body.Add(Paragraph(e)); break;
                    case "table": doc.Body.Add(ReadTable(e)); break;
                    // Editör yalnızca içi dolu page-break'te sayfa keser.
                    case "page-break": if (e.Descendants("content").Any(c => D(c, "length") > 0)) doc.Body.Add(new PageBreak()); break;
                    case "header": doc.Header = [.. e.Elements("paragraph").Select(Paragraph)]; break;
                    case "footer": doc.Footer = [.. e.Elements("paragraph").Select(Paragraph)]; doc.PageNumbers |= A(e, "pageNumber-spec") is { Length: > 0 }; break;
                    case "image": if (Image(e) is { } r) doc.Body.Add(new Para { Runs = [r] }); break;
                }
            if (doc.Header.All(p => p.Text.Trim().Length == 0 && p.Runs.All(r => r.Image is null))) doc.Header = [];
            if (doc.Footer.All(p => p.Text.Trim().Length == 0 && p.Runs.All(r => r.Image is null))) doc.Footer = [];
            if (doc.Body.Count == 0) doc.Body.AddRange(PlainText.Read(Encoding.UTF8.GetBytes(_text)).Body);
            return doc;
        }

        string? Look(XElement e, string name, string? resolver) => A(e, name)
            ?? (_styles.TryGetValue(A(e, "resolver") ?? resolver ?? "hvl-default", out var s) ? A(s, name) : null)
            ?? (_styles.TryGetValue("hvl-default", out s) ? A(s, name) : null);

        static Run? Image(XElement e)
        {
            if (A(e, "imageData") is not { Length: > 0 } data) return null;
            try { return new Run("") { Image = new(Convert.FromBase64String(data), D(e, "width", 100), D(e, "height", 100)) }; }
            catch (FormatException) { return null; }
        }

        Para Paragraph(XElement e)
        {
            var hanging = D(e, "Hanging"); // ikinci ve sonraki satırların ek girintisi
            var p = new Para
            {
                Align = A(e, "Alignment") switch { "1" => Align.Center, "2" => Align.Right, "3" => Align.Justify, _ => Align.Left },
                Left = D(e, "LeftIndent") + hanging, Right = D(e, "RightIndent"), First = D(e, "FirstLineIndent") - hanging,
                Before = D(e, "SpaceAbove", D(e, "SpaceBefore")), After = D(e, "SpaceBelow", D(e, "SpaceAfter")), Spacing = Math.Clamp(D(e, "LineSpacing"), 0, 3),
            };
            foreach (var t in (A(e, "TabSet") ?? "").Split(','))
                if (t.Split(':') is [var at, .. var rest] && double.TryParse(at, NumberStyles.Float, Inv, out var x)) p.Tabs.Add(new(x, rest is [var k, ..] && int.TryParse(k, out var kind) ? kind : 0));
            p.Tabs.Sort((a, b) => a.At.CompareTo(b.At));
            var resolver = A(e, "resolver");
            foreach (var c in e.Elements())
            {
                if (c.Name.LocalName == "image") { if (Image(c) is { } r) p.Runs.Add(r); continue; }
                var tag = c.Name.LocalName;
                if (tag is not ("content" or "space" or "tab" or "field")) continue;
                int start = (int)D(c, "startOffset", -1), length = (int)D(c, "length");
                var text = start >= 0 && start < _text.Length && length > 0 ? _text.Substring(start, Math.Min(length, _text.Length - start)) : tag == "tab" ? "\t" : tag == "space" ? " " : "";
                // Editör alanın adını değil, belgeye kaydedilmiş değerini gösterir.
                if (tag == "field" && A(c, "fieldName") is { } field && _fields.TryGetValue(field, out var value)) text = value;
                text = text.Replace("\r", "").Replace("\n", "").Replace("\u200b", "").Replace("\ufffc", "");
                if (text.Length == 0 && p.Runs.Count > 0) continue;
                var size = double.TryParse(Look(c, "size", resolver), NumberStyles.Float, Inv, out var sz) && sz is > 0 and < 400 ? sz : 12;
                Add(p, new Run(text)
                {
                    Family = Look(c, "family", resolver) ?? "Times New Roman", Size = size, Bold = B(Look(c, "bold", resolver)), Italic = B(Look(c, "italic", resolver)),
                    Underline = B(A(c, "underline")), Strike = B(A(c, "strikethrough")), Color = Rgb(A(c, "foreground")) is var f && f == 0 ? null : f, Back = Rgb(A(c, "background")) is var k2 && k2 == 0xFFFFFF ? null : k2,
                });
            }
            if (Number(e) is { Length: > 0 } number) p.Runs.Insert(0, (p.Runs.FirstOrDefault(r => r.Image is null) ?? new("")) with { Text = number + " " });
            return p;
        }

        string Number(XElement e)
        {
            if (!B(A(e, "Numbered"))) return "";
            var (id, level) = (A(e, "ListId") ?? "", Math.Max(1, (int)D(e, "ListLevel", 1)));
            var n = _counters[(id, level)] = _counters.GetValueOrDefault((id, level)) + 1;
            foreach (var k in _counters.Keys.Where(k => k.Item1 == id && k.Item2 > level).ToList()) _counters.Remove(k);
            var type = A(e, "NumberType") ?? "";
            return (level == 2 && n <= 26 ? ((char)(96 + n)).ToString() : n.ToString()) + (type.EndsWith("PARANTHESE") ? ")" : type.EndsWith("TRE") ? "-" : ".");
        }

        static List<double> Ratios(string? s) => [.. (s ?? "").Split(',').Select(x => double.TryParse(x, NumberStyles.Float, Inv, out var v) && double.IsFinite(v) ? v : 0).Where(v => v > 0).Take(256)];

        Table ReadTable(XElement e)
        {
            var t = new Table { Border = !(A(e, "border") ?? "").Contains("None"), Columns = Ratios(A(e, "columnSpans")) };
            foreach (var r in e.Elements("row"))
            {
                var row = new Row { Own = Ratios(A(r, "columnSpans")) };
                foreach (var c in r.Elements("cell").Take(256))
                    row.Cells.Add(new Cell
                    {
                        Span = Math.Clamp((int)D(c, "colspan", 1), 1, 256), Down = Math.Clamp((int)D(c, "rowspan", 1), 1, 5000),
                        Back = Rgb(A(c, "bgColor") ?? A(c, "fillColor")) is var b && b == 0xFFFFFF ? null : b, Paras = [.. c.Elements("paragraph").Select(Paragraph)],
                    });
                if (row.Cells.Count > 0) t.Rows.Add(row);
            }
            t.FillMerged();
            var width = t.Rows.Count == 0 ? 1 : t.Rows.Max(r => r.Cells.Sum(c => c.Span));
            // Satır kendi genişlikleriyle geldiyse ve sütun sayısı tutmuyorsa eşit bölünür.
            if (t.Columns.Count < width) t.Columns = [.. Enumerable.Repeat(1.0, width)];
            foreach (var r in t.Rows)
                if (r.Cells.All(c => c is { Span: 1, Down: 1, Continued: false }) && r.Cells.Count < t.Columns.Count) Fit(t, r);
            return t;
        }

        // Birleşik hücreli satır, ortak sütunlardan kendi oranına en yakın olanlara oturtulur.
        static void Fit(Table t, Row r)
        {
            int n = t.Columns.Count, k = r.Cells.Count;
            if (t.Rows.Any(x => x.Cells.Any(c => c.Down > 1))) return;
            var own = r.Own.Count == k ? r.Own : [.. Enumerable.Repeat(1.0, k)];
            double total = own.Sum(), all = t.Columns.Sum(), want = 0, at = 0;
            var col = 0;
            for (var i = 0; i < k; i++)
            {
                want += own[i] / total;
                var start = col;
                do at += t.Columns[col++] / all;
                while (col < n - (k - 1 - i) && (i == k - 1 || Math.Abs(at + t.Columns[col] / all - want) < Math.Abs(at - want)));
                r.Cells[i].Span = col - start;
            }
        }
    }

    public static void Add(Para p, Run r)
    {
        if (p.Runs.Count > 0 && p.Runs[^1] is var last && (last.Text.Length == 0 && last.Image is null)) p.Runs.RemoveAt(p.Runs.Count - 1);
        if (p.Runs.Count > 0 && p.Runs[^1].SameLook(r)) p.Runs[^1] = r with { Text = p.Runs[^1].Text + r.Text };
        else p.Runs.Add(r);
    }

    // ---- Yazma ----
    public static byte[] Write(Doc doc)
    {
        var w = new Writer(doc);
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        using (var entry = zip.CreateEntry("content.xml").Open())
            entry.Write(new UTF8Encoding(false).GetBytes(w.Xml()));
        return stream.ToArray();
    }

    sealed class Writer(Doc doc)
    {
        readonly StringBuilder _text = new(), _body = new();
        static string N(double v) => Math.Round(v, 2).ToString("0.0#", Inv);
        // Editör yalnızca tam sayı puntoyu okur.
        static int Size(double s) => Math.Clamp((int)Math.Round(s, MidpointRounding.AwayFromZero), 1, 200);

        public string Xml()
        {
            Part("header", doc.Header, "");
            foreach (var b in doc.Body)
                if (b is Para p) Write(p, doc.TextWidth);
                else if (b is Table t) Write(t);
                else { _body.Append("<page-break>"); Piece("\n", new("")); _body.Append("</page-break>"); }
            if (doc.Body.Count == 0) Write(new Para(), 100);
            Part("footer", doc.Footer, doc.PageNumbers ? " pageNumber-spec=\"BSP32_40\" pageNumber-fontFace=\"Times New Roman\" pageNumber-fontSize=\"11\" pageNumber-fontBold=\"false\" pageNumber-fontItalic=\"false\" pageNumber-color=\"-16777216\"" : "");
            // mediaSizeName sayı olmalı (1 = A4); aksi halde editör belgeyi açmaz.
            return $"""
                <?xml version="1.0" encoding="UTF-8" ?>

                <template format_id="1.8" >
                <content><![CDATA[{_text}]]></content><properties><pageFormat mediaSizeName="1" leftMargin="{N(doc.Left)}" rightMargin="{N(doc.Right)}" topMargin="{N(doc.Top)}" bottomMargin="{N(doc.Bottom)}" paperOrientation="{(doc.Landscape ? 2 : 1)}" headerFOffset="20.0" footerFOffset="20.0" /></properties>
                <elements resolver="hvl-default" >
                {_body}
                </elements>
                <styles><style name="default" description="Geçerli" family="Dialog" size="12" bold="false" italic="false" FONT_ATTRIBUTE_KEY="javax.swing.plaf.FontUIResource[family=Dialog,name=Dialog,style=plain,size=12]" foreground="-13421773" /><style name="hvl-default" family="Times New Roman" size="12" description="Gövde" /></styles>
                </template>
                """.Replace("\r\n", "\n");
        }

        void Part(string tag, List<Para> paras, string attributes)
        {
            if (paras.Count == 0 && attributes.Length == 0) return;
            _body.Append('<').Append(tag).Append(attributes).Append('>');
            foreach (var p in paras.Count > 0 ? paras : [new()]) Write(p, doc.TextWidth);
            _body.Append("</").Append(tag).Append('>');
        }

        void Piece(string text, Run r, string tag = "content", string more = "")
        {
            _body.Append('<').Append(tag).Append($" family=\"{SafeXml.Escape(r.Family)}\" size=\"{Size(r.Size)}\" resolver=\"hvl-default\"");
            if (r.Bold) _body.Append(" bold=\"true\"");
            if (r.Italic) _body.Append(" italic=\"true\"");
            if (r.Underline) _body.Append(" underline=\"true\"");
            if (r.Strike) _body.Append(" strikethrough=\"true\"");
            // Opaklık baytı yazılmazsa editör yazıyı saydam sayar.
            if (r.Color is { } c) _body.Append($" foreground=\"{unchecked((int)0xFF000000 | c)}\"");
            if (r.Back is { } b) _body.Append($" background=\"{unchecked((int)0xFF000000 | b)}\"");
            _body.Append(more).Append($" startOffset=\"{_text.Length}\" length=\"{text.Length}\" />");
            _text.Append(text);
        }

        void Write(Para p, double width)
        {
            _body.Append("<paragraph resolver=\"hvl-default\"");
            if (p.Align != Align.Left) _body.Append($" Alignment=\"{(int)p.Align}\"");
            if (p.Left != 0) _body.Append($" LeftIndent=\"{N(p.Left)}\"");
            if (p.Right != 0) _body.Append($" RightIndent=\"{N(p.Right)}\"");
            if (p.First != 0) _body.Append($" FirstLineIndent=\"{N(p.First)}\"");
            if (p.Spacing > 0) _body.Append($" LineSpacing=\"{N(p.Spacing)}\"");
            if (p.Before > 0) _body.Append($" SpaceAbove=\"{N(p.Before)}\"");
            if (p.After > 0) _body.Append($" SpaceBelow=\"{N(p.After)}\"");
            if (doc.Stops(p) is { Count: > 0 } stops) _body.Append($" TabSet=\"{string.Join(",", stops.Select(t => $"{N(t.At)}:{t.Kind}:0"))}\"");
            _body.Append('>');
            foreach (var r in p.Runs)
                if (r.Image is { } i)
                {
                    if (Images.ForDocument(i.Data) is not { } data) { doc.Notes.Add("Bir resim taşınamadı."); continue; }
                    // Editör sayfaya sığmayan resmin paragrafını hiç çizmez.
                    var k = Math.Min(1, Math.Min(width / Math.Max(1, i.Width), (doc.Height - doc.Top - doc.Bottom - 40) / Math.Max(1, i.Height)));
                    Piece("\ufffc", new("") { Size = 10 }, "image", $" imageData=\"{Convert.ToBase64String(data)}\" width=\"{N(i.Width * k)}\" height=\"{N(i.Height * k)}\"");
                }
                else if (Printable.Convert(SafeXml.Clean(r.Text).Replace("\n", " ").Replace("\r", "").Replace("]]>", "]] >")) is { Length: > 0 } text) Piece(text, r);
            Piece("\n", p.Runs.LastOrDefault(r => r.Image is null) is { } last ? last with { Underline = false, Back = null } : new("")); // her paragraf satır sonuyla biter
            _body.Append("</paragraph>");
        }

        static string Ratio(IEnumerable<double> w) { var l = w.ToList(); var sum = l.Sum(); return string.Join(",", l.Select(x => Math.Max(1, (int)Math.Round(x / sum * 300)))); }

        void Write(Table t)
        {
            if (t.Rows.Count == 0) return;
            _body.Append($"<table tableName=\"Tablo\" columnCount=\"{t.Columns.Count}\" columnSpans=\"{Ratio(t.Columns)}\" border=\"{(t.Border ? "borderCell" : "borderNone")}\">");
            var all = t.Columns.Sum();
            for (var i = 0; i < t.Rows.Count; i++)
            {
                var widths = new List<double>();
                var col = 0;
                foreach (var c in t.Rows[i].Cells) { widths.Add(Math.Max(all / 1000, t.Columns.Skip(col).Take(c.Span).Sum())); col += c.Span; }
                _body.Append($"<row rowName=\"row{i + 1}\" rowType=\"dataRow\"{(widths.Count != t.Columns.Count ? $" columnSpans=\"{Ratio(widths)}\"" : "")}>");
                foreach (var (c, w) in t.Rows[i].Cells.Zip(widths))
                {
                    _body.Append("<cell>");
                    foreach (var p in c.Paras.Count > 0 && !c.Continued ? c.Paras : [new()]) Write(p, doc.TextWidth * w / all - 12);
                    _body.Append("</cell>");
                }
                _body.Append("</row>");
            }
            _body.Append("</table>");
        }
    }
}

/// <summary>UYAP Editör, Windows-1254 dışındaki karakterleri "?" basar. Bunları okunur karşılığına çevirir (₺ → TL).</summary>
static class Printable
{
    static readonly Dictionary<char, string> Known = new()
    {
        ['₺'] = "TL", ['−'] = "-", ['‐'] = "-", ['‑'] = "-", ['‒'] = "–", ['―'] = "—", ['∕'] = "/", ['⁄'] = "/", ['′'] = "'", ['″'] = "\"", ['‛'] = "‘", ['‣'] = "•", ['∙'] = "·", ['⋅'] = "·", ['∗'] = "*", ['∼'] = "~",
        ['→'] = "->", ['←'] = "<-", ['↔'] = "<->", ['⇒'] = "=>", ['≥'] = ">=", ['≤'] = "<=", ['≠'] = "!=", ['≈'] = "~", ['∞'] = "sonsuz", ['√'] = "karekök", ['∑'] = "toplam",
        ['☐'] = "[ ]", ['□'] = "[ ]", ['☑'] = "[x]", ['☒'] = "[x]", ['✓'] = "[x]", ['✔'] = "[x]", ['✗'] = "[-]", ['✘'] = "[-]", ['Ω'] = "ohm", ['đ'] = "d", ['Đ'] = "D", ['ł'] = "l", ['Ł'] = "L",
        ['Ġ'] = "İ", ['ġ'] = "Ş", ['Ģ'] = "ş", // eski Türkçe yazı tiplerinden bozuk gelen harfler
    };
    static readonly Encoding Strict = CodePagesEncodingProvider.Instance.GetEncoding(1254, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;

    static bool Ok(string s) { try { Strict.GetByteCount(s); return true; } catch (EncoderFallbackException) { return false; } }

    public static string Convert(string s)
    {
        if (Ok(s)) return s;
        var to = new StringBuilder();
        foreach (var rune in s.Normalize(NormalizationForm.FormC).EnumerateRunes())
        {
            var c = rune.ToString();
            if (Ok(c)) { to.Append(c); continue; }
            var kind = Rune.GetUnicodeCategory(rune);
            if (kind is UnicodeCategory.Format or UnicodeCategory.NonSpacingMark or UnicodeCategory.Control) continue;
            if (c.Length == 1 && Known.TryGetValue(c[0], out var known)) { to.Append(known); continue; }
            var plain = string.Concat(c.Normalize(NormalizationForm.FormKD).Where(x => CharUnicodeInfo.GetUnicodeCategory(x) != UnicodeCategory.NonSpacingMark));
            to.Append(plain.Length > 0 && Ok(plain) ? plain : kind is UnicodeCategory.OtherSymbol or UnicodeCategory.PrivateUse or UnicodeCategory.MathSymbol ? "•" : "?");
        }
        return to.ToString();
    }
}
