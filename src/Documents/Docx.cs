using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace Kanko.Documents;

/// <summary>Word belgesi (.docx) okuma ve yazma. Biçim, Word'ün sırasıyla hesaplanır: varsayılan, tablo stili, paragraf stili, karakter stili, doğrudan biçim.</summary>
static class Docx
{
    static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main", R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships",
        A = "http://schemas.openxmlformats.org/drawingml/2006/main", P = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing", Rel = "http://schemas.openxmlformats.org/package/2006/relationships",
        Mc = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    static string? V(XElement? e, string name = "val") => (string?)e?.Attribute(W + name);
    static bool On(XElement e) => (V(e) ?? "true") is not ("false" or "0" or "off" or "none");

    /// <summary>Word ölçüsü (1/20 punto ya da birimli yazı) punto olarak.</summary>
    static double? Pt(string? v)
    {
        if (v is null) return null;
        var unit = v.Length > 2 && char.IsLetter(v[^1]) ? v[^2..] : "";
        if (!double.TryParse(unit.Length > 0 ? v[..^2] : v, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || !double.IsFinite(n)) return null;
        return unit switch { "" => n / 20, "pt" => n, "in" => n * 72, "cm" => n * 72 / 2.54, "mm" => n * 72 / 25.4, "pc" or "pi" => n * 12, _ => null };
    }

    public static Doc Read(byte[] file)
    {
        ZipArchive zip;
        try { zip = new ZipArchive(new MemoryStream(file)); }
        catch (InvalidDataException) { throw new ConvertException(file is [0xD0, 0xCF, ..] ? "Bu belge parolalı ya da eski Word biçiminde. Word'de açıp .docx olarak kaydet." : "Word belgesi bozuk, açılamadı."); }
        using (zip)
        {
            try { return new Reader(zip).Read(); }
            catch (System.Xml.XmlException) { throw new ConvertException("Word belgesi bozuk, açılamadı."); }
        }
    }

    /// <summary>Yazı özellikleri. Boş olan üst düzeyden gelir.</summary>
    sealed record Look(string? Family = null, double? Size = null, bool? Bold = null, bool? Italic = null, bool? Under = null, bool? Strike = null, int? Color = null, int? Back = null, bool? Hidden = null, bool? Caps = null)
    {
        public Look With(Look n) => new(n.Family ?? Family, n.Size ?? Size, n.Bold ?? Bold, n.Italic ?? Italic, n.Under ?? Under, n.Strike ?? Strike, n.Color ?? Color, n.Back ?? Back, n.Hidden ?? Hidden, n.Caps ?? Caps);
        /// <summary>Stil düzeyleri arasında kalın ve italik birbirini tersine çevirir.</summary>
        public Look Toggle(Look n) => With(n) with { Bold = n.Bold is null ? Bold : (Bold ?? false) ^ n.Bold, Italic = n.Italic is null ? Italic : (Italic ?? false) ^ n.Italic };
    }

    sealed class Reader
    {
        readonly ZipArchive _zip;
        readonly string _main;
        readonly Dictionary<string, XElement> _styles = [];
        readonly Dictionary<string, string> _defaults = [], _theme = [];
        readonly Dictionary<string, Dictionary<string, XElement>> _levels = [];
        readonly Dictionary<string, (string Abstract, Dictionary<string, int> Start)> _lists = [];
        readonly Dictionary<string, Dictionary<string, int>> _counters = [];
        readonly HashSet<string> _seen = [];
        readonly Dictionary<string, string> _notes = [];
        readonly List<string> _used = [];
        readonly Look _baseLook = new("Times New Roman", 10);
        readonly XElement? _basePara;
        readonly Doc _doc = new();
        string _part;
        Dictionary<string, string> _links = [];

        public Reader(ZipArchive zip)
        {
            _zip = zip;
            var root = Links("");
            _main = root.Values.FirstOrDefault(t => t.EndsWith("document.xml", StringComparison.OrdinalIgnoreCase)) ?? "word/document.xml";
            _part = _main;
            _links = Links(_main);
            if (Part("theme") is { } theme)
                foreach (var kind in (string[])["major", "minor"])
                    if ((string?)theme.Descendants(A + (kind + "Font")).Elements(A + "latin").FirstOrDefault()?.Attribute("typeface") is { Length: > 0 } f) _theme[kind] = f;
            if (Part("styles") is { } styles)
            {
                foreach (var s in styles.Elements(W + "style"))
                {
                    if (V(s, "styleId") is not { } id) continue;
                    _styles[id] = s;
                    if (V(s, "default") is "1" or "true" or "on") _defaults[V(s, "type") ?? ""] = id;
                }
                _baseLook = _baseLook.With(Props(styles.Element(W + "docDefaults")?.Element(W + "rPrDefault")?.Element(W + "rPr")));
                _basePara = styles.Element(W + "docDefaults")?.Element(W + "pPrDefault")?.Element(W + "pPr");
            }
            if (Pt(V(Part("settings")?.Element(W + "defaultTabStop"))) is > 5 and var step) _doc.TabStep = step;
            if (Part("numbering") is { } numbering)
            {
                foreach (var a in numbering.Elements(W + "abstractNum")) _levels[V(a, "abstractNumId") ?? ""] = a.Elements(W + "lvl").GroupBy(l => V(l, "ilvl") ?? "0").ToDictionary(g => g.Key, g => g.First());
                foreach (var n in numbering.Elements(W + "num"))
                    _lists[V(n, "numId") ?? ""] = (V(n.Element(W + "abstractNumId")) ?? "", n.Elements(W + "lvlOverride").Where(o => o.Element(W + "startOverride") is not null)
                        .GroupBy(o => V(o, "ilvl") ?? "0").ToDictionary(g => g.Key, g => int.TryParse(V(g.First().Element(W + "startOverride")), out var s) ? s : 1));
            }
            foreach (var kind in (string[])["footnote", "endnote"])
                foreach (var n in Part(kind + "s")?.Elements(W + kind) ?? [])
                    if (V(n, "type") is null or "normal") _notes[kind + V(n, "id")] = string.Join(" ", n.Descendants(W + "p").Select(p => string.Concat(p.Descendants(W + "t").Select(t => t.Value))).Where(t => t.Length > 0)).Trim();
        }

        // ---- Paket ----
        Dictionary<string, string> Links(string part)
        {
            var folder = part.Contains('/') ? part[..(part.LastIndexOf('/') + 1)] : "";
            var name = part[folder.Length..];
            if (Find($"{folder}_rels/{name}.rels") is not { } rels) return [];
            return SafeXml.Parse(SafeXml.Read(rels)).Root!.Elements(Rel + "Relationship").Where(r => (string?)r.Attribute("TargetMode") != "External")
                .GroupBy(r => (string?)r.Attribute("Id") ?? "").ToDictionary(g => g.Key, g => Resolve(folder, (string?)g.First().Attribute("Target") ?? ""));
        }
        static string Resolve(string folder, string target)
        {
            if (target.StartsWith('/')) return target[1..];
            var parts = new List<string>();
            foreach (var p in (folder + target).Split('/')) if (p == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); } else if (p is not ("." or "")) parts.Add(p);
            return string.Join('/', parts);
        }
        ZipArchiveEntry? Find(string name) => _zip.GetEntry(name) ?? _zip.Entries.FirstOrDefault(e => e.FullName.Equals(name, StringComparison.OrdinalIgnoreCase));
        XElement? Part(string kind) => _links.Values.FirstOrDefault(t => Path.GetFileName(t).StartsWith(kind, StringComparison.OrdinalIgnoreCase) && t.EndsWith(".xml")) is { } t && Find(t) is { } e ? SafeXml.Parse(SafeXml.Read(e)).Root : null;

        // ---- Stiller ----
        Look Props(XElement? r)
        {
            if (r is null) return new();
            bool? Flag(string n) => r.Element(W + n) is { } e ? On(e) : null;
            var fonts = r.Element(W + "rFonts");
            var themed = V(fonts, "asciiTheme") ?? V(fonts, "hAnsiTheme");
            var color = V(r.Element(W + "color"));
            var back = V(r.Element(W + "highlight")) is { } h ? Highlight(h) : V(r.Element(W + "shd"), "fill") is { Length: 6 } f && int.TryParse(f, NumberStyles.HexNumber, null, out var fill) && fill != 0xFFFFFF ? fill : (int?)null;
            return new(themed is not null && _theme.TryGetValue(themed.StartsWith("major") ? "major" : "minor", out var t) ? t : V(fonts, "ascii") ?? V(fonts, "hAnsi"),
                Pt(V(r.Element(W + "sz"))) * 10, Flag("b"), Flag("i"), V(r.Element(W + "u")) is { } u ? u is not ("none" or "false" or "0") : null, Flag("strike"),
                color is { Length: 6 } && int.TryParse(color, NumberStyles.HexNumber, null, out var c) ? c : color is null ? null : -1, back, Flag("vanish"), Flag("caps"));
        }
        static int? Highlight(string name) => name switch { "yellow" => 0xFFFF00, "green" => 0x00FF00, "cyan" => 0x00FFFF, "magenta" => 0xFF00FF, "red" => 0xFF0000, "blue" => 0x0000FF, "lightGray" => 0xC0C0C0, "darkGray" => 0x808080, "darkYellow" => 0x808000, _ => null };

        List<XElement> Chain(string? id, string type)
        {
            if (id is null || !_styles.TryGetValue(id, out var s) || V(s, "type") != type) s = _defaults.TryGetValue(type, out var d) ? _styles[d] : null;
            var chain = new List<XElement>();
            while (s is not null && !chain.Contains(s)) { chain.Insert(0, s); s = V(s.Element(W + "basedOn")) is { } b ? _styles.GetValueOrDefault(b) : null; }
            return chain;
        }
        Look StyleLook(string? id, string type) => Chain(id, type).Aggregate(new Look(), (l, s) => l.With(Props(s.Element(W + "rPr"))));

        // ---- Numaralar ----
        static string Roman(int n)
        {
            var s = "";
            foreach (var (v, t) in ((int, string)[])[(1000, "m"), (900, "cm"), (500, "d"), (400, "cd"), (100, "c"), (90, "xc"), (50, "l"), (40, "xl"), (10, "x"), (9, "ix"), (5, "v"), (4, "iv"), (1, "i")]) while (n >= v) { s += t; n -= v; }
            return s;
        }
        static string Count(int n, string? format) => format switch
        {
            "lowerLetter" => new string((char)('a' + (Math.Max(1, n) - 1) % 26), (n - 1) / 26 + 1), "upperLetter" => new string((char)('A' + (Math.Max(1, n) - 1) % 26), (n - 1) / 26 + 1),
            "lowerRoman" => Roman(Math.Clamp(n, 0, 3999)), "upperRoman" => Roman(Math.Clamp(n, 0, 3999)).ToUpperInvariant(), "decimalZero" => n.ToString("00"), "none" => "", _ => n.ToString(),
        };

        (string Text, XElement? Indent) Number(XElement? own, List<XElement> styles)
        {
            string? list = null, level = null;
            foreach (var pr in styles.Select(s => s.Element(W + "pPr")).Append(own).Reverse())
            {
                var n = pr?.Element(W + "numPr");
                level ??= V(n?.Element(W + "ilvl"));
                list ??= V(n?.Element(W + "numId"));
                if (list is not null) break;
            }
            level ??= "0";
            if (list is null || !_lists.TryGetValue(list, out var l) || !_levels.TryGetValue(l.Abstract, out var levels) || !levels.TryGetValue(level, out var lv)) return ("", null);
            var counts = _counters.TryGetValue(l.Abstract, out var k) ? k : _counters[l.Abstract] = [];
            if (_seen.Add(list)) foreach (var o in l.Start.Keys) counts.Remove(o);
            int Start(string id, XElement e) => l.Start.TryGetValue(id, out var s) ? s : int.TryParse(V(e.Element(W + "start")), out s) ? s : 1;
            counts[level] = counts.TryGetValue(level, out var now) ? now + 1 : Start(level, lv);
            foreach (var deeper in counts.Keys.Where(d => string.CompareOrdinal(d, level) > 0).ToList()) counts.Remove(deeper);
            var indent = lv.Element(W + "pPr");
            if (V(lv.Element(W + "numFmt")) == "bullet") return ("•", indent);
            var text = V(lv.Element(W + "lvlText")) ?? "";
            foreach (var (id, e) in levels) text = text.Replace("%" + (int.Parse(id) + 1), Count(counts.TryGetValue(id, out var c) ? c : Start(id, e), V(e.Element(W + "numFmt"))));
            return (text, indent);
        }

        // ---- Belge ----
        public Doc Read()
        {
            var root = SafeXml.Parse(SafeXml.Read(Find(_main) ?? throw new ConvertException("Bu dosya bir Word belgesi değil."))).Root!;
            var body = root.Element(W + "body") ?? throw new ConvertException("Bu dosya bir Word belgesi değil.");
            if (_zip.Entries.Any(e => e.FullName.StartsWith("_xmlsignatures/"))) _doc.Notes.Add("E-imza kopyaya geçmez, imzalı asıl dosyayı sakla.");
            var section = body.Element(W + "sectPr") ?? body.Descendants(W + "sectPr").LastOrDefault();
            if (section?.Element(W + "pgMar") is { } m)
                (_doc.Left, _doc.Right, _doc.Top, _doc.Bottom) = (Pt(V(m, "left") ?? V(m, "start")) ?? 70.9, Pt(V(m, "right") ?? V(m, "end")) ?? 70.9, Math.Abs(Pt(V(m, "top")) ?? 70.9), Math.Abs(Pt(V(m, "bottom")) ?? 70.9));
            if (section?.Element(W + "pgSz") is { } size) _doc.Landscape = V(size, "orient") == "landscape" || Pt(V(size, "w")) > Pt(V(size, "h"));
            Blocks(body, _doc.Body);
            if (_used.Count > 0) _doc.Notes.Add("Dipnotlar belgenin sonuna yazıldı.");
            for (var i = 0; i < _used.Count; i++) _doc.Body.Add(new Para { Runs = [new($"[{i + 1}] {_used[i]}") { Size = 10 }], Before = i == 0 ? 12 : 0 });
            _doc.Header = Side(section, "headerReference");
            _doc.Footer = Side(section, "footerReference");
            return _doc;
        }

        List<Para> Side(XElement? section, string kind)
        {
            var link = section?.Elements(W + kind).FirstOrDefault(e => V(e, "type") is "default" or null);
            if ((string?)link?.Attribute(R + "id") is not { } id || !_links.TryGetValue(id, out var part) || Find(part) is not { } entry) return [];
            var (oldPart, oldLinks) = (_part, _links);
            (_part, _links) = (part, Links(part));
            var root = SafeXml.Parse(SafeXml.Read(entry)).Root!;
            if (root.Descendants(W + "instrText").Any(t => t.Value.Contains("PAGE")) || root.Descendants(W + "fldSimple").Any(f => (V(f, "instr") ?? "").Contains("PAGE")))
            {
                _doc.PageNumbers = true;
                // Numaranın kendisi sayfa numarası olarak yazılır; sabit "1" kalmasın.
                foreach (var p in root.Descendants(W + "p").Where(p => p.Descendants(W + "instrText").Any(t => t.Value.Contains("PAGE")) || p.Descendants(W + "fldSimple").Any()).ToList()) p.Elements().Where(e => e.Name != W + "pPr").Remove();
            }
            var list = new List<Block>();
            Blocks(root, list);
            (_part, _links) = (oldPart, oldLinks);
            var paras = list.SelectMany(b => b is Para p ? [p] : b is Table t ? t.Rows.SelectMany(r => r.Cells).SelectMany(c => c.Paras) : Enumerable.Empty<Para>()).ToList();
            return paras.All(p => p.Text.Trim().Length == 0 && p.Runs.All(r => r.Image is null)) ? [] : paras;
        }

        void Blocks(XElement container, List<Block> to, (Look, List<XElement>)? table = null)
        {
            foreach (var e in container.Elements())
                if (e.Name == W + "p") Paragraph(e, to, table);
                else if (e.Name == W + "tbl") { if (table is null) to.Add(ReadTable(e)); else foreach (var c in e.Elements(W + "tr").Elements(W + "tc")) Blocks(c, to, table); } // iç içe tablo hücrenin içine açılır
                else if (e.Name == W + "sdt" && e.Element(W + "sdtContent") is { } inner) Blocks(inner, to, table);
                else if (e.Name == W + "ins" || e.Name == W + "customXml" || e.Name == W + "smartTag") Blocks(e, to, table);
        }

        static IEnumerable<XElement> RunsOf(XElement e)
        {
            foreach (var c in e.Elements())
                if (c.Name == W + "r") yield return c;
                else if (c.Name.Namespace == W && c.Name.LocalName is "hyperlink" or "ins" or "moveTo" or "smartTag" or "fldSimple" or "customXml") { foreach (var r in RunsOf(c)) yield return r; }
                else if (c.Name == W + "sdt" && c.Element(W + "sdtContent") is { } s) foreach (var r in RunsOf(s)) yield return r;
        }

        void Paragraph(XElement e, List<Block> to, (Look Look, List<XElement> Styles)? table)
        {
            var own = e.Element(W + "pPr");
            var id = V(own?.Element(W + "pStyle"));
            var styles = Chain(id, "paragraph");
            var (number, numberIndent) = Number(own, styles);
            // Aynı ayar birden çok düzeyde olabilir; en yakındaki kazanır.
            var direct = own?.Element(W + "numPr") is not null;
            List<XElement?> levels = [_basePara, .. table?.Styles.Select(s => s.Element(W + "pPr")) ?? [], .. direct ? [] : new[] { numberIndent }, .. styles.Select(s => s.Element(W + "pPr")), .. direct ? new[] { numberIndent } : [], own];
            string? Last(string tag, params string[] names) => levels.Select(l => l?.Element(W + tag)).Select(x => names.Select(n => V(x, n)).FirstOrDefault(v => v is not null)).LastOrDefault(v => v is not null);
            var first = 0.0;
            foreach (var x in levels.Select(l => l?.Element(W + "ind")).Where(x => x is not null))
                if (Pt(V(x, "hanging")) is { } hang) first = -hang; else if (Pt(V(x, "firstLine")) is { } line) first = line;
            double Gap(string side) => Last("spacing", side + "Autospacing") is "1" or "true" or "on" ? 14 : Pt(Last("spacing", side)) ?? 0;
            var spacing = Pt(Last("spacing", "line"));
            var p = new Para
            {
                Align = Last("jc", "val") switch { "center" => Align.Center, "right" or "end" => Align.Right, null or "left" or "start" => Align.Left, _ => Align.Justify },
                Left = Pt(Last("ind", "left", "start")) ?? 0, Right = Pt(Last("ind", "right", "end")) ?? 0, First = first, Before = Gap("before"), After = Gap("after"),
                Spacing = spacing is not { } sp ? 0 : Math.Round(Math.Clamp((Last("spacing", "lineRule") is null or "auto" ? sp / 12 : sp / 13.8) - 1, 0, 3), 2),
            };
            if (Last("contextualSpacing", "val") is not ("0" or "false") && levels.Any(l => l?.Element(W + "contextualSpacing") is not null))
            {
                static bool Same(XElement? o, string? id) => o?.Name == W + "p" && V(o.Element(W + "pPr")?.Element(W + "pStyle")) == id;
                if (Same(e.ElementsBeforeSelf().LastOrDefault(), id)) p.Before = 0;
                if (Same(e.ElementsAfterSelf().FirstOrDefault(), id)) p.After = 0;
            }
            var tabs = new SortedDictionary<double, int>();
            foreach (var t in levels.SelectMany(l => l?.Element(W + "tabs")?.Elements(W + "tab") ?? []))
                if (Pt(V(t, "pos")) is not { } at) continue;
                else if (V(t) == "clear") tabs.Remove(at);
                else tabs[at] = V(t) switch { "right" or "end" => 1, "center" => 2, "decimal" => 3, _ => 0 };
            p.Tabs = [.. tabs.Select(t => new TabStop(t.Key, t.Value))];

            var inherited = _baseLook.With(table?.Look ?? new()).Toggle(StyleLook(id, "paragraph"));
            if (levels.Select(l => l?.Element(W + "pageBreakBefore")).LastOrDefault(x => x is not null) is { } brk && On(brk) && table is null && to.Count > 0) to.Add(new PageBreak());
            var line0 = p;
            void Break(bool page)
            {
                to.Add(p);
                if (page && table is null) to.Add(new PageBreak());
                p = new Para { Align = line0.Align, Left = line0.Left, Right = line0.Right, After = line0.After, Spacing = line0.Spacing, Tabs = line0.Tabs };
                to.OfType<Para>().Last().After = 0;
            }
            var boxes = new List<XElement>();
            Run Make(string text, Look l) => new(l.Caps == true ? text.ToUpper(CultureInfo.GetCultureInfo("tr-TR")) : text)
            {
                Family = l.Family ?? "Times New Roman", Size = l.Size ?? 10, Bold = l.Bold ?? false, Italic = l.Italic ?? false, Underline = l.Under ?? false, Strike = l.Strike ?? false,
                // Koyu zemindeki beyaz yazı, zemin taşınmadığında görünmez kalmasın.
                Color = l.Color is null or -1 or 0 || l.Back is null && (l.Color >> 16 & 255) > 0xD0 && (l.Color >> 8 & 255) > 0xD0 && (l.Color & 255) > 0xD0 ? null : l.Color, Back = l.Back,
            };
            var mark = inherited.With(Props(own?.Element(W + "rPr")));
            if (number.Length > 0)
            {
                Udf.Add(p, Make(number + (p.First < 0 ? "\t" : " "), mark));
                // Asılı girintide yazı, numaradan sonra girintinin olduğu yerden başlar.
                if (p.First < 0 && !p.Tabs.Any(t => t.At <= p.Left && t.At > p.Left + p.First)) { p.Tabs.Add(new(p.Left, 0)); p.Tabs.Sort((a, b) => a.At.CompareTo(b.At)); }
            }
            int field = 0; // 1: alan kodu okunuyor (gösterilmez)
            foreach (var r in RunsOf(e))
            {
                var pr = r.Element(W + "rPr");
                var look = V(pr?.Element(W + "rStyle")) is { } rs ? inherited.Toggle(StyleLook(rs, "character")).With(Props(pr)) : inherited.With(Props(pr));
                if (look.Hidden == true) continue;
                foreach (var c in r.Elements())
                {
                    if (c.Name == Mc + "AlternateContent") { Inline((c.Element(Mc + "Choice") ?? c.Element(Mc + "Fallback"))?.Elements() ?? []); continue; }
                    if (c.Name.Namespace != W) continue;
                    switch (c.Name.LocalName)
                    {
                        case "fldChar": field = V(c, "fldCharType") switch { "begin" => 1, "separate" or "end" => 0, _ => field }; break;
                        case "t" when field == 0: Udf.Add(p, Make(c.Value.Replace('\n', ' ').Replace("\r", ""), look)); break;
                        case "tab" or "ptab": Udf.Add(p, Make("\t", look)); break;
                        case "noBreakHyphen": Udf.Add(p, Make("-", look)); break;
                        case "sym": Udf.Add(p, Make("•", look)); break;
                        case "br" or "cr": Break(V(c, "type") == "page"); break;
                        case "footnoteReference" or "endnoteReference":
                            if (_notes.TryGetValue(c.Name.LocalName[..^9] + V(c, "id"), out var note)) { _used.Add(note); Udf.Add(p, Make($"[{_used.Count}]", look)); }
                            break;
                        case "drawing" or "pict" or "object": Inline([c]); break;
                    }
                }
            }
            void Inline(IEnumerable<XElement> drawings)
            {
                foreach (var d in drawings)
                {
                    var boxed = d.Descendants(W + "txbxContent").ToList();
                    if (boxed.Count > 0) { boxes.AddRange(boxed.Where(b => !b.Ancestors(W + "txbxContent").Any())); continue; }
                    var link = (string?)d.Descendants(A + "blip").FirstOrDefault()?.Attribute(R + "embed") ?? (string?)d.Descendants().FirstOrDefault(x => x.Name.LocalName == "imagedata")?.Attribute(R + "id");
                    if (link is null) continue;
                    var extent = d.Descendants(P + "extent").FirstOrDefault();
                    double Size(string n) => double.TryParse((string?)extent?.Attribute(n), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 ? v / 12700 : 120;
                    if (_links.TryGetValue(link, out var t) && Find(t) is { } file && Images.ForDocument(SafeXml.Read(file)) is { } data) p.Runs.Add(new("") { Image = new(data, Size("cx"), Size("cy")) });
                    else _doc.Notes.Add("Bir resim taşınamadı.");
                }
            }
            if (p.Runs.Count == 0) p.Runs.Add(Make("", mark));
            // Sayfa sonundan sonra kalan boş satır yeni sayfayı aşağı itmesin.
            if (!(ReferenceEquals(p, line0) is false && p.Text.Length == 0 && to.LastOrDefault() is PageBreak)) to.Add(p);
            foreach (var b in boxes) Blocks(b, to, table ?? (new Look(), []));
        }

        Table ReadTable(XElement e)
        {
            var pr = e.Element(W + "tblPr");
            var styles = V(pr?.Element(W + "tblStyle")) is { } id && _styles.ContainsKey(id) ? Chain(id, "table") : [];
            var look = styles.Aggregate(new Look(), (l, s) => l.With(Props(s.Element(W + "rPr"))));
            var t = new Table { Columns = [.. e.Element(W + "tblGrid")?.Elements(W + "gridCol").Select(g => Pt(V(g, "w")) ?? 0) ?? []] };
            var borders = pr?.Element(W + "tblBorders") ?? styles.Select(s => s.Element(W + "tblPr")?.Element(W + "tblBorders")).LastOrDefault(b => b is not null);
            t.Border = borders is not null && borders.Elements().Any(b => V(b) is not (null or "none" or "nil")) || e.Descendants(W + "tcBorders").Elements().Any(b => V(b) is not (null or "none" or "nil"));
            var head = V(pr?.Element(W + "tblLook"), "firstRow") is "1" or "true" or null;
            var rows = e.Elements().SelectMany(x => x.Name == W + "sdt" ? x.Element(W + "sdtContent")?.Elements() ?? [] : [x]).Where(x => x.Name == W + "tr").ToList();
            var open = new Dictionary<int, Cell>();
            for (var i = 0; i < rows.Count; i++)
            {
                var rowLook = i == 0 && head ? styles.SelectMany(s => s.Elements(W + "tblStylePr")).Where(s => V(s, "type") == "firstRow").Aggregate(look, (l, s) => l.With(Props(s.Element(W + "rPr")))) : look;
                var row = new Row();
                var col = 0;
                foreach (var c in rows[i].Elements().SelectMany(x => x.Name == W + "sdt" ? x.Element(W + "sdtContent")?.Elements() ?? [] : [x]).Where(x => x.Name == W + "tc"))
                {
                    var cp = c.Element(W + "tcPr");
                    var cell = new Cell { Span = Math.Clamp(int.TryParse(V(cp?.Element(W + "gridSpan")), out var span) ? span : 1, 1, 256) };
                    if (V(cp?.Element(W + "shd"), "fill") is { Length: 6 } fill && int.TryParse(fill, NumberStyles.HexNumber, null, out var back) && back != 0xFFFFFF) cell.Back = back;
                    var merge = cp?.Element(W + "vMerge");
                    if (merge is not null && V(merge) != "restart" && open.TryGetValue(col, out var above)) { cell.Continued = true; above.Down++; }
                    else
                    {
                        if (merge is not null) open[col] = cell; else open.Remove(col);
                        var blocks = new List<Block>();
                        Blocks(c, blocks, (rowLook, styles));
                        cell.Paras = [.. blocks.OfType<Para>()];
                    }
                    row.Cells.Add(cell);
                    col += cell.Span;
                }
                if (row.Cells.Count > 0) t.Rows.Add(row);
            }
            var width = t.Rows.Count == 0 ? 1 : t.Rows.Max(r => r.Cells.Sum(c => c.Span));
            if (t.Columns.Count < width || t.Columns.Any(w => w <= 0)) t.Columns = [.. Enumerable.Repeat(1.0, Math.Max(width, t.Columns.Count))];
            return t;
        }
    }

    // ---- Yazma ----
    public static byte[] Write(Doc doc)
    {
        var w = new Writer(doc);
        var body = w.Body();
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            void Put(string name, string xml) { using var e = zip.CreateEntry(name).Open(); e.Write(new UTF8Encoding(false).GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" + xml)); }
            const string types = "application/vnd.openxmlformats-officedocument.wordprocessingml.";
            Put("[Content_Types].xml", $"""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Default Extension="png" ContentType="image/png"/><Default Extension="jpeg" ContentType="image/jpeg"/><Default Extension="gif" ContentType="image/gif"/><Default Extension="bmp" ContentType="image/bmp"/><Override PartName="/word/document.xml" ContentType="{types}document.main+xml"/><Override PartName="/word/styles.xml" ContentType="{types}styles+xml"/>{string.Concat(w.Sides.Select(s => $"<Override PartName=\"/word/{s.Name}.xml\" ContentType=\"{types}{s.Name}+xml\"/>"))}</Types>""");
            const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            Put("_rels/.rels", $"""<Relationships xmlns="{Rel}"><Relationship Id="rId1" Type="{rel}/officeDocument" Target="word/document.xml"/></Relationships>""");
            var images = string.Concat(w.Pictures.Select((p, i) => $"<Relationship Id=\"img{i + 1}\" Type=\"{rel}/image\" Target=\"media/image{i + 1}.{p.Mime[6..]}\"/>"));
            Put("word/_rels/document.xml.rels", $"""<Relationships xmlns="{Rel}"><Relationship Id="rId1" Type="{rel}/styles" Target="styles.xml"/>{string.Concat(w.Sides.Select(s => $"<Relationship Id=\"{s.Name}\" Type=\"{rel}/{s.Name}\" Target=\"{s.Name}.xml\"/>"))}{images}</Relationships>""");
            Put("word/styles.xml", $"""<w:styles xmlns:w="{W}"><w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii="Times New Roman" w:hAnsi="Times New Roman" w:eastAsia="Times New Roman" w:cs="Times New Roman"/><w:sz w:val="24"/><w:szCs w:val="24"/><w:lang w:val="tr-TR"/></w:rPr></w:rPrDefault><w:pPrDefault><w:pPr><w:spacing w:before="0" w:after="0" w:line="240" w:lineRule="auto"/></w:pPr></w:pPrDefault></w:docDefaults><w:style w:type="paragraph" w:default="1" w:styleId="Normal"><w:name w:val="Normal"/></w:style></w:styles>""");
            Put("word/document.xml", body);
            foreach (var s in w.Sides)
            {
                Put($"word/{s.Name}.xml", s.Xml);
                if (images.Length > 0) Put($"word/_rels/{s.Name}.xml.rels", $"<Relationships xmlns=\"{Rel}\">{images}</Relationships>");
            }
            for (var i = 0; i < w.Pictures.Count; i++) { using var e = zip.CreateEntry($"word/media/image{i + 1}.{w.Pictures[i].Mime[6..]}").Open(); e.Write(w.Pictures[i].Data); }
        }
        return stream.ToArray();
    }

    sealed class Writer(Doc doc)
    {
        public readonly List<Picture> Pictures = [];
        public readonly List<(string Name, string Xml)> Sides = [];
        readonly string _open = $"xmlns:w=\"{W}\" xmlns:r=\"{R}\" xmlns:wp=\"{P}\" xmlns:a=\"{A}\"";
        static int T(double pt) => (int)Math.Round(pt * 20);

        public string Body()
        {
            var s = new StringBuilder();
            for (var i = 0; i < doc.Body.Count; i++)
                if (doc.Body[i] is Para p) Write(s, p, doc.TextWidth);
                else if (doc.Body[i] is Table t)
                {
                    Write(s, t);
                    // Word, tablodan sonra belge bitiyorsa ya da yeni tablo geliyorsa arada paragraf ister.
                    if (i + 1 >= doc.Body.Count || doc.Body[i + 1] is Table) s.Append("<w:p><w:pPr><w:spacing w:line=\"20\" w:lineRule=\"exact\"/></w:pPr></w:p>");
                }
                else s.Append("<w:p><w:r><w:br w:type=\"page\"/></w:r></w:p>");
            var section = new StringBuilder("<w:sectPr>");
            foreach (var (name, tag, paras) in ((string, string, List<Para>)[])[("header", "hdr", doc.Header), ("footer", "ftr", doc.Footer)])
            {
                var page = name == "footer" && doc.PageNumbers;
                if (paras.Count == 0 && !page) continue;
                var x = new StringBuilder($"<w:{tag} {_open}>");
                foreach (var p in paras) Write(x, p, doc.TextWidth);
                if (page) x.Append("<w:p><w:pPr><w:jc w:val=\"center\"/></w:pPr><w:r><w:fldChar w:fldCharType=\"begin\"/></w:r><w:r><w:instrText xml:space=\"preserve\"> PAGE </w:instrText></w:r><w:r><w:fldChar w:fldCharType=\"separate\"/></w:r><w:r><w:t>1</w:t></w:r><w:r><w:fldChar w:fldCharType=\"end\"/></w:r></w:p>");
                Sides.Add((name, x.Append($"</w:{tag}>").ToString()));
                section.Append($"<w:{name}Reference w:type=\"default\" r:id=\"{name}\"/>");
            }
            section.Append($"<w:pgSz w:w=\"{T(doc.Width)}\" w:h=\"{T(doc.Height)}\"{(doc.Landscape ? " w:orient=\"landscape\"" : "")}/><w:pgMar w:top=\"{T(doc.Top)}\" w:right=\"{T(doc.Right)}\" w:bottom=\"{T(doc.Bottom)}\" w:left=\"{T(doc.Left)}\" w:header=\"400\" w:footer=\"400\" w:gutter=\"0\"/></w:sectPr>");
            return $"<w:document {_open}><w:body>{s}{section}</w:body></w:document>";
        }

        void Write(StringBuilder s, Para p, double width)
        {
            s.Append("<w:p><w:pPr>");
            if (doc.Stops(p) is { Count: > 0 } stops) s.Append("<w:tabs>").Append(string.Concat(stops.Select(t => $"<w:tab w:val=\"{t.Kind switch { 1 => "right", 2 => "center", 3 => "decimal", _ => "left" }}\" w:pos=\"{T(t.At)}\"/>"))).Append("</w:tabs>");
            if (p.Before > 0 || p.After > 0 || p.Spacing > 0) s.Append($"<w:spacing w:before=\"{T(Math.Max(0, p.Before))}\" w:after=\"{T(Math.Max(0, p.After))}\" w:line=\"{(int)Math.Round(240 * (1 + p.Spacing))}\" w:lineRule=\"auto\"/>");
            if (p.Left != 0 || p.Right != 0 || p.First != 0) s.Append($"<w:ind w:left=\"{T(p.Left)}\" w:right=\"{T(p.Right)}\" w:{(p.First < 0 ? "hanging" : "firstLine")}=\"{T(Math.Abs(p.First))}\"/>");
            if (p.Align != Align.Left) s.Append($"<w:jc w:val=\"{p.Align switch { Align.Center => "center", Align.Right => "right", _ => "both" }}\"/>");
            if (p.Text.Length == 0) s.Append(Look(p.Runs.FirstOrDefault(r => r.Image is null) ?? new("")));
            s.Append("</w:pPr>");
            foreach (var r in p.Runs)
            {
                if (r.Image is { } i) { Write(s, i, width); continue; }
                if (r.Text.Length == 0) continue;
                s.Append("<w:r>").Append(Look(r));
                var parts = SafeXml.Escape(r.Text).Split('\t');
                for (var k = 0; k < parts.Length; k++)
                {
                    if (k > 0) s.Append("<w:tab/>");
                    if (parts[k].Length > 0) s.Append("<w:t xml:space=\"preserve\">").Append(parts[k]).Append("</w:t>");
                }
                s.Append("</w:r>");
            }
            s.Append("</w:p>");
        }

        static string Look(Run r)
        {
            var f = SafeXml.Escape(r.Family);
            return $"<w:rPr><w:rFonts w:ascii=\"{f}\" w:hAnsi=\"{f}\" w:cs=\"{f}\"/>{(r.Bold ? "<w:b/>" : "")}{(r.Italic ? "<w:i/>" : "")}{(r.Strike ? "<w:strike/>" : "")}{(r.Color is { } c ? $"<w:color w:val=\"{c:X6}\"/>" : "")}<w:sz w:val=\"{(int)Math.Round(r.Size * 2)}\"/><w:szCs w:val=\"{(int)Math.Round(r.Size * 2)}\"/>{(r.Underline ? "<w:u w:val=\"single\"/>" : "")}{(r.Back is { } b ? $"<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"{b:X6}\"/>" : "")}</w:rPr>";
        }

        void Write(StringBuilder s, Picture i, double width)
        {
            if (Images.ForDocument(i.Data) is not { } data) { doc.Notes.Add("Bir resim taşınamadı."); return; }
            Pictures.Add(new(data, i.Width, i.Height));
            var n = Pictures.Count;
            var k = Math.Min(1, width / Math.Max(1, i.Width));
            long cx = (long)(Math.Max(1, i.Width * k) * 12700), cy = (long)(Math.Max(1, i.Height * k) * 12700);
            const string pic = "http://schemas.openxmlformats.org/drawingml/2006/picture";
            s.Append($"<w:r><w:drawing><wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\"><wp:extent cx=\"{cx}\" cy=\"{cy}\"/><wp:docPr id=\"{n}\" name=\"Resim {n}\"/><a:graphic><a:graphicData uri=\"{pic}\"><pic:pic xmlns:pic=\"{pic}\"><pic:nvPicPr><pic:cNvPr id=\"{n}\" name=\"Resim {n}\"/><pic:cNvPicPr/></pic:nvPicPr><pic:blipFill><a:blip r:embed=\"img{n}\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill><pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"{cx}\" cy=\"{cy}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr></pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r>");
        }

        void Write(StringBuilder s, Table t)
        {
            if (t.Rows.Count == 0) return;
            var all = t.Columns.Sum();
            var w = t.Columns.Select(c => c / all * doc.TextWidth).ToList();
            s.Append($"<w:tbl><w:tblPr><w:tblW w:w=\"{T(doc.TextWidth)}\" w:type=\"dxa\"/>");
            if (t.Border) s.Append("<w:tblBorders>").Append(string.Concat(((string[])["top", "left", "bottom", "right", "insideH", "insideV"]).Select(b => $"<w:{b} w:val=\"single\" w:sz=\"6\" w:space=\"0\" w:color=\"000000\"/>"))).Append("</w:tblBorders>");
            s.Append("<w:tblLayout w:type=\"fixed\"/></w:tblPr><w:tblGrid>").Append(string.Concat(w.Select(x => $"<w:gridCol w:w=\"{T(x)}\"/>"))).Append("</w:tblGrid>");
            foreach (var r in t.Rows)
            {
                s.Append("<w:tr>");
                var col = 0;
                foreach (var c in r.Cells)
                {
                    var width = w.Skip(col).Take(c.Span).Sum();
                    col += c.Span;
                    s.Append($"<w:tc><w:tcPr><w:tcW w:w=\"{T(width)}\" w:type=\"dxa\"/>");
                    if (c.Span > 1) s.Append($"<w:gridSpan w:val=\"{c.Span}\"/>");
                    if (c.Continued) s.Append("<w:vMerge/>"); else if (c.Down > 1) s.Append("<w:vMerge w:val=\"restart\"/>");
                    if (c.Back is { } b) s.Append($"<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"{b:X6}\"/>");
                    s.Append("</w:tcPr>");
                    foreach (var p in c.Paras.Count > 0 ? c.Paras : [new()]) Write(s, p, width - 11);
                    s.Append("</w:tc>");
                }
                s.Append("</w:tr>");
            }
            s.Append("</w:tbl>");
        }
    }
}
