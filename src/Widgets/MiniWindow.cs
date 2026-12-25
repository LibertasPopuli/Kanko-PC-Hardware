using Kanko.Clip;
using Kanko.Documents;

namespace Kanko.Widgets;

/// <summary>Sürüklenebilen küçük gösterge. Her donanım bir satırdır.</summary>
sealed class MiniWindow : Overlay
{
    readonly Settings _settings;
    readonly ClipStore _clips;
    List<Cell> _cells = [];
    Point _at;
    Point? _grab;
    bool _dragging;
    float _width;

    public MiniWindow(Settings settings, ClipStore clips, ConvertDesk desk, Action pick, Action openMain, Action close) : base(openMain, close, "Mini pencere")
    {
        _settings = settings;
        _clips = clips;
        AcceptFiles(desk, pick);
        var area = Screen.PrimaryScreen!.WorkingArea;
        var fallback = new Point(area.Right - 260, area.Top + 16);
        var saved = settings is { MiniX: { } x, MiniY: { } y } ? new Point(x, y) : fallback;
        // Kayıtlı yer artık bağlı olmayan bir monitördeyse görünür alana dön.
        _at = Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(new Rectangle(saved, new Size(120, 40)))) ? saved : fallback;
        Location = _at;
    }

    public void Set(List<Cell> cells, bool layoutChanged)
    {
        _cells = cells;
        if (layoutChanged) _width = 0;
        Redraw();
    }

    bool Converts => _settings.MiniItems.Contains(WidgetData.Convert);
    protected override bool FilesOver() => Converts;

    public override void Redraw()
    {
        if (!Visible) return;
        using var bold = Bold(15);
        using var plain = Plain(13);
        using var tiny = Plain(12);
        float pad = S(14), row = S(26), gap = S(12);
        // Pano seçiliyse son üç kayıt ve ilk üç sabit altta satır olarak durur.
        var showClips = _settings.MiniItems.Contains(WidgetData.Clip);
        List<ClipItem> clips = showClips && _settings.Clip ? [.. _clips.Recent.Take(3), .. _clips.Pinned.Take(3)] : [];
        var note = !showClips || clips.Count > 0 ? null : _settings.Clip ? "Pano boş" : "Pano geçmişi kapalı";
        var extra = Math.Max(clips.Count, note is null ? 0 : 1);
        var values = extra > 0 || Converts ? _cells.Count : Math.Max(1, _cells.Count);
        using (var g = CreateGraphics())
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            var need = _cells.Count == 0 ? extra > 0 || Converts ? 0 : Measure(g, "Değer seçilmedi", plain) : _cells.Max(c => Math.Min(S(150), Measure(g, c.Label, plain)) + c.Values.Sum(v => gap + Measure(g, v.Value!, bold)));
            // Sayılar değiştikçe pencere titremesin: genişlik yalnızca büyür.
            _width = Math.Max(_width, Math.Max(S(Converts ? 270 : extra > 0 ? 230 : 150), need + S(4)) + 2 * pad);
        }
        var size = new Size((int)MathF.Ceiling(_width), (int)(values * row + S(16) + (extra > 0 ? extra * row + (values > 0 ? S(9) : 0) : 0) + (Converts ? S(ConvertHeight) + (values + extra > 0 ? S(14) : S(8)) : 0)));
        Hits.Clear();
        Render(_at, size, g =>
        {
            using var shape = Rounded(new RectangleF(.5f, .5f, size.Width - 1, size.Height - 1), S(11));
            using var fill = new SolidBrush(Color.FromArgb(238, 18, 23, 26));
            using var pen = new Pen(Color.FromArgb(64, 76, 81));
            g.FillPath(fill, shape);
            g.DrawPath(pen, shape);
            if (_cells.Count == 0 && extra == 0 && !Converts) Write(g, "Değer seçilmedi", plain, Soft, pad, S(12));
            for (var i = 0; i < _cells.Count; i++)
            {
                float y = S(8) + i * row, right = size.Width - pad;
                for (var j = _cells[i].Values.Count - 1; j >= 0; j--)
                {
                    var v = _cells[i].Values[j];
                    right -= Measure(g, v.Value!, bold);
                    Write(g, v.Value!, bold, LevelColor(v.Level), right, y + (row - bold.Height) / 2);
                    right -= gap;
                }
                Write(g, _cells[i].Label, plain, Soft, pad, y + (row - plain.Height) / 2, right - pad);
            }
            if (Converts) DrawConvert(g, new RectangleF(pad, size.Height - S(ConvertHeight) - S(12), size.Width - 2 * pad, S(ConvertHeight)), plain, tiny, 1);
            if (extra == 0) return;
            var top = S(8) + values * row;
            if (values > 0) { using var line = new Pen(Color.FromArgb(50, 60, 64)); g.DrawLine(line, pad, top + S(4), size.Width - pad, top + S(4)); top += S(9); }
            if (note is not null) Write(g, note, plain, Soft, pad, top + (row - plain.Height) / 2);
            for (var i = 0; i < clips.Count; i++) DrawClip(g, _clips, clips[i], new RectangleF(S(6), top + i * row, size.Width - S(12), row), plain, 1);
        });
    }

    protected override void OnShown(EventArgs e) { base.OnShown(e); Redraw(); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) _grab = new Point(Cursor.Position.X - _at.X, Cursor.Position.Y - _at.Y); base.OnMouseDown(e); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_grab is { } g)
        {
            var next = new Point(Cursor.Position.X - g.X, Cursor.Position.Y - g.Y);
            // Satıra tıklarken elin titremesi sürükleme sayılmasın.
            if (!_dragging && Math.Abs(next.X - _at.X) + Math.Abs(next.Y - _at.Y) > S(5)) { _dragging = true; CancelClick(); }
            if (_dragging) { _at = next; Redraw(); return; }
        }
        base.OnMouseMove(e);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_dragging) { (_settings.MiniX, _settings.MiniY) = (_at.X, _at.Y); _settings.Save(); }
        _grab = null;
        _dragging = false;
        base.OnMouseUp(e);
    }
}
