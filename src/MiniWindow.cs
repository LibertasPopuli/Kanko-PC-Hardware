using System.Drawing.Drawing2D;

namespace Kanko;

/// <summary>Hep üstte duran küçük gösterge. Odağı hiç almaz, bu yüzden oyunu bölmez.</summary>
sealed class MiniWindow : Form
{
    static readonly Color Back = Color.FromArgb(20, 25, 28), Ink = Color.FromArgb(237, 241, 239), Soft = Color.FromArgb(169, 180, 177), Edge = Color.FromArgb(58, 69, 74);
    readonly Settings _settings;
    KeyValues? _values;
    Point? _grab;

    public MiniWindow(Settings settings, Action openMain, Action close)
    {
        _settings = settings;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = Back;
        Opacity = 0.94;
        Text = "Kanko mini";
        StartPosition = FormStartPosition.Manual;
        var menu = new ContextMenuStrip();
        menu.Items.Add("Ana pencereyi aç", null, (_, _) => openMain());
        menu.Items.Add("Mini pencereyi kapat", null, (_, _) => close());
        ContextMenuStrip = menu;
        DoubleClick += (_, _) => openMain();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x80 | 0x8; return p; } // etkinleşmez, görev çubuğunda yok, üstte
    }

    int S(int v) => (int)Math.Round(v * DeviceDpi / 96.0);

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Fit();
        var area = Screen.PrimaryScreen!.WorkingArea;
        var at = _settings is { MiniX: { } x, MiniY: { } y } ? new Point(x, y) : new Point(area.Right - Width - S(16), area.Top + S(16));
        // Kayıtlı yer artık bağlı olmayan bir monitördeyse görünür alana dön.
        Location = Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(new Rectangle(at, Size))) ? at : new Point(area.Right - Width - S(16), area.Top + S(16));
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e) { base.OnDpiChanged(e); Fit(); }

    void Fit()
    {
        Size = new Size(S(216), S(96));
        using var path = Rounded(Width, Height);
        Region = new Region(path);
        Invalidate();
    }

    GraphicsPath Rounded(int w, int h)
    {
        var path = new GraphicsPath();
        int d = S(20);
        path.AddArc(0, 0, d, d, 180, 90); path.AddArc(w - d, 0, d, d, 270, 90);
        path.AddArc(w - d, h - d, d, d, 0, 90); path.AddArc(0, h - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Set(KeyValues v) { _values = v; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var bold = new Font("Segoe UI Semibold", S(15), GraphicsUnit.Pixel);
        using var plain = new Font("Segoe UI", S(13), GraphicsUnit.Pixel);
        static string F(double? v, string unit) => v is { } x ? $"{x:0}{unit}" : "–";
        var v = _values;
        (string, string, string, string)[] rows =
        [
            ("İşlemci", F(v?.CpuTemp, "°"), "%" + F(v?.CpuLoad, ""), ""),
            ("Ekran k.", F(v?.GpuTemp, "°"), v?.GpuLoad is null ? "–" : "%" + F(v.GpuLoad, ""), F(v?.GpuPower, " W")),
            ("Bellek", "", "%" + F(v?.MemPercent, ""), F(v?.MemUsedGb, " GB")),
        ];
        const TextFormatFlags right = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding, left = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
        for (var i = 0; i < rows.Length; i++)
        {
            int y = S(9 + i * 26), h = S(26);
            TextRenderer.DrawText(e.Graphics, rows[i].Item1, plain, new Rectangle(S(14), y, S(62), h), Soft, left);
            TextRenderer.DrawText(e.Graphics, rows[i].Item2, bold, new Rectangle(S(74), y, S(38), h), Ink, right);
            TextRenderer.DrawText(e.Graphics, rows[i].Item3, bold, new Rectangle(S(110), y, S(44), h), Ink, right);
            TextRenderer.DrawText(e.Graphics, rows[i].Item4, plain, new Rectangle(S(154), y, S(48), h), Soft, right);
        }
        using var pen = new Pen(Edge, S(1));
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var border = Rounded(Width - 1, Height - 1);
        e.Graphics.DrawPath(pen, border);
    }

    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) _grab = e.Location; base.OnMouseDown(e); }
    protected override void OnMouseMove(MouseEventArgs e) { if (_grab is { } g) Location = new Point(Left + e.X - g.X, Top + e.Y - g.Y); base.OnMouseMove(e); }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_grab is not null) { _grab = null; _settings.MiniX = Left; _settings.MiniY = Top; _settings.Save(); }
        base.OnMouseUp(e);
    }
}
