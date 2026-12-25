namespace Kanko.Widgets;

/// <summary>Sürüklenebilen küçük gösterge. Her donanım bir satırdır.</summary>
sealed class MiniWindow : Overlay
{
    readonly Settings _settings;
    List<Cell> _cells = [];
    Point _at;
    Point? _grab;
    float _width;

    public MiniWindow(Settings settings, Action openMain, Action close) : base(openMain, close, "Mini pencere")
    {
        _settings = settings;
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

    public override void Redraw()
    {
        if (!Visible) return;
        using var bold = Bold(15);
        using var plain = Plain(13);
        float pad = S(14), row = S(26), gap = S(12);
        using (var g = CreateGraphics())
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            var need = _cells.Count == 0 ? Measure(g, "Değer seçilmedi", plain) : _cells.Max(c => Math.Min(S(150), Measure(g, c.Label, plain)) + c.Values.Sum(v => gap + Measure(g, v.Value!, bold)));
            // Sayılar değiştikçe pencere titremesin: genişlik yalnızca büyür.
            _width = Math.Max(_width, Math.Max(S(150), need + S(4)) + 2 * pad);
        }
        var size = new Size((int)MathF.Ceiling(_width), (int)(Math.Max(1, _cells.Count) * row + S(16)));
        Render(_at, size, g =>
        {
            using var shape = Rounded(new RectangleF(.5f, .5f, size.Width - 1, size.Height - 1), S(11));
            using var fill = new SolidBrush(Color.FromArgb(238, 18, 23, 26));
            using var pen = new Pen(Color.FromArgb(64, 76, 81));
            g.FillPath(fill, shape);
            g.DrawPath(pen, shape);
            if (_cells.Count == 0) Write(g, "Değer seçilmedi", plain, Soft, pad, S(12));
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
        });
    }

    protected override void OnShown(EventArgs e) { base.OnShown(e); Redraw(); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) _grab = new Point(Cursor.Position.X - _at.X, Cursor.Position.Y - _at.Y); base.OnMouseDown(e); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_grab is { } g) { _at = new Point(Cursor.Position.X - g.X, Cursor.Position.Y - g.Y); Redraw(); }
        base.OnMouseMove(e);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_grab is not null) { _grab = null; (_settings.MiniX, _settings.MiniY) = (_at.X, _at.Y); _settings.Save(); }
        base.OnMouseUp(e);
    }
}
