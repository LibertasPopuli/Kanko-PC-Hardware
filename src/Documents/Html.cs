using System.Globalization;
using System.Text;

namespace Kanko.Documents;

/// <summary>Belgeyi yazdırılacak sayfaya çevirir. PDF'i WebView2 üretir.</summary>
static class Html
{
    static string N(double v) => Math.Round(v, 2).ToString(CultureInfo.InvariantCulture);
    static string E(string s) => SafeXml.Escape(s);
    const double Line = 1.17; // editörde ölçülen tek satır yüksekliği / punto

    public static string Write(Doc d)
    {
        bool head = d.Header.Count > 0, foot = d.Footer.Count > 0;
        // Üst bilgi kenar boşluğunun içine, kâğıdın kenarından 20 punto içeriye yazılır.
        double top = head ? Math.Min(20, d.Top) : d.Top, bottom = foot || d.PageNumbers ? Math.Min(20, d.Bottom) : d.Bottom;
        var s = new StringBuilder();
        s.Append($$"""
            <!DOCTYPE html><html lang="tr"><head><meta charset="utf-8"><title>Belge</title><style>
            @page { size: {{N(d.Width)}}pt {{N(d.Height)}}pt; margin: {{N(top)}}pt {{N(d.Right)}}pt {{N(bottom)}}pt {{N(d.Left)}}pt; {{(d.PageNumbers ? "@bottom-center { content: counter(page); font: 11pt 'Times New Roman'; }" : "")}} }
            * { box-sizing: border-box; }
            body { margin: 0; width: {{N(d.TextWidth)}}pt; font: 12pt "Times New Roman", "Liberation Serif", serif; color: #000; -webkit-print-color-adjust: exact; }
            p { margin: 0; white-space: pre-wrap; overflow-wrap: anywhere; orphans: 1; widows: 1; }
            .t { display: inline-block; white-space: pre; }
            img { max-width: 100%; vertical-align: bottom; }
            table { border-collapse: collapse; width: 100%; table-layout: fixed; }
            td { vertical-align: top; padding: 1pt 4pt; }
            .b td { border: .75pt solid #000; }
            .page { break-after: page; height: 0; }
            .frame > thead > tr > td, .frame > tbody > tr > td, .frame > tfoot > tr > td { padding: 0; border: 0; }
            .foot { position: fixed; bottom: 0; left: 0; width: 100%; } .ghost { visibility: hidden; }
            </style></head><body>
            """);
        if (head || foot)
        {
            s.Append("<table class=\"frame\"><thead><tr><td>").Append($"<div style=\"min-height:{N(d.Top - top)}pt\">");
            foreach (var p in d.Header) Write(s, d, p);
            s.Append("</div></td></tr></thead><tfoot><tr><td>").Append($"<div class=\"ghost\" style=\"min-height:{N(d.Bottom - bottom)}pt\">");
            foreach (var p in d.Footer) Write(s, d, p);
            s.Append("</div></td></tr></tfoot><tbody><tr><td>");
        }
        foreach (var b in d.Body)
            if (b is Para p) Write(s, d, p);
            else if (b is Table t) Write(s, d, t);
            else s.Append("<div class=\"page\"></div>");
        if (head || foot) s.Append("</td></tr></tbody></table>");
        if (foot) { s.Append("<div class=\"foot\">"); foreach (var p in d.Footer) Write(s, d, p); s.Append("</div>"); }
        return s.Append("<script>").Append(Tabs).Append("</script></body></html>").ToString();
    }

    // Sekmeler: her sekme bir sonraki durağa kadar genişletilir. Durak yoksa 2,5 cm'de bir.
    const string Tabs = """
        const px = 96 / 72, step = 70.866 * px;
        for (const p of document.querySelectorAll('p')) {
          const tabs = p.querySelectorAll('.t'); if (!tabs.length) continue;
          const base = p.getBoundingClientRect().left - parseFloat(getComputedStyle(p).marginLeft);
          const stops = (p.dataset.tabs || '').split(',').filter(Boolean).map(t => t.split(':').map(Number));
          for (const t of tabs) {
            const x = t.getBoundingClientRect().left - base, stop = stops.find(q => q[0] * px > x + .5);
            let to = stop ? stop[0] * px : (Math.floor((x + .5) / step) + 1) * step;
            if (stop && stop[1]) {
              const r = document.createRange(), next = [...tabs][[...tabs].indexOf(t) + 1];
              r.setStartAfter(t); if (next) r.setEndBefore(next); else r.setEnd(p, p.childNodes.length);
              const w = r.getBoundingClientRect().width; to -= stop[1] === 2 ? w / 2 : w;
            }
            t.style.width = Math.max(3, to - x) + 'px';
          }
        }
        """;

    static void Write(StringBuilder s, Doc d, Para p)
    {
        s.Append($"<p style=\"font-size:{N(p.Size)}pt;line-height:{N(Line * (1 + p.Spacing))}");
        if (p.Align != Align.Left) s.Append(";text-align:").Append(p.Align.ToString().ToLowerInvariant());
        if (p.Left != 0) s.Append($";margin-left:{N(p.Left)}pt");
        if (p.Right != 0) s.Append($";margin-right:{N(p.Right)}pt");
        if (p.First != 0) s.Append($";text-indent:{N(p.First)}pt");
        if (p.Before > 0) s.Append($";padding-top:{N(p.Before)}pt");
        if (p.After > 0) s.Append($";padding-bottom:{N(p.After)}pt");
        s.Append('"');
        if (d.Stops(p) is { Count: > 0 } stops) s.Append($" data-tabs=\"{string.Join(",", stops.Select(t => N(t.At) + ":" + t.Kind))}\"");
        s.Append('>');
        foreach (var r in p.Runs)
        {
            if (r.Image is { } i)
            {
                var data = Images.ForDocument(i.Data);
                if (data is not null) s.Append($"<img src=\"data:{new Picture(data, 0, 0).Mime};base64,{Convert.ToBase64String(data)}\" style=\"width:{N(i.Width)}pt;{(i.Height > 0 ? $"aspect-ratio:{N(i.Width)}/{N(i.Height)}" : "")}\">");
                continue;
            }
            s.Append($"<span style=\"font-family:'{E(r.Family.Replace("'", "").Replace("\\", ""))}','Times New Roman','Liberation Serif',serif;font-size:{N(r.Size)}pt");
            if (r.Bold) s.Append(";font-weight:bold");
            if (r.Italic) s.Append(";font-style:italic");
            if (r.Underline || r.Strike) s.Append(";text-decoration:").Append(r.Underline ? "underline" : "").Append(r.Strike ? " line-through" : "");
            if (r.Color is { } c) s.Append($";color:#{c:x6}");
            if (r.Back is { } b) s.Append($";background:#{b:x6}");
            s.Append("\">").Append(E(r.Text).Replace("\t", "<span class=\"t\">\t</span>")).Append("</span>");
        }
        if (p.Text.Length == 0 && p.Runs.All(r => r.Image is null)) s.Append("<br>");
        s.Append("</p>");
    }

    static void Write(StringBuilder s, Doc d, Table t)
    {
        var all = t.Columns.Sum();
        s.Append(t.Border ? "<table class=\"b\"><colgroup>" : "<table><colgroup>");
        foreach (var w in t.Columns) s.Append($"<col style=\"width:{N(w / all * 100)}%\">");
        s.Append("</colgroup>");
        for (var i = 0; i < t.Rows.Count; i++)
        {
            s.Append("<tr>");
            foreach (var c in t.Rows[i].Cells.Where(c => !c.Continued))
            {
                s.Append("<td");
                if (c.Span > 1) s.Append($" colspan=\"{c.Span}\"");
                if (c.Down > 1) s.Append($" rowspan=\"{Math.Min(c.Down, t.Rows.Count - i)}\"");
                if (c.Back is { } b) s.Append($" style=\"background:#{b:x6}\"");
                s.Append('>');
                foreach (var p in c.Paras) Write(s, d, p);
                s.Append("</td>");
            }
            s.Append("</tr>");
        }
        s.Append("</table>");
    }
}
