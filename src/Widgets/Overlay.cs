using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Kanko.Clip;

namespace Kanko.Widgets;

/// <summary>Kenarları yumuşak, saydam, hep üstte duran ve odağı hiç almayan pencere.</summary>
abstract class Overlay : Form
{
    protected static readonly Color Ink = Color.FromArgb(240, 244, 242), Soft = Color.FromArgb(165, 176, 173), Accent = Color.FromArgb(62, 201, 164);
    static readonly Color Warm = Color.FromArgb(232, 150, 74), Hot = Color.FromArgb(240, 110, 92);
    /// <summary>Son çizilen görüntü; otomatik testte kaydedilir.</summary>
    public Bitmap? LastFrame { get; private set; }
    public bool KeepFrames;

    protected Overlay(Action openMain, Action close, string name)
    {
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Text = "Kanko " + name;
        var menu = new ContextMenuStrip();
        menu.Items.Add("Ana pencereyi aç", null, (_, _) => openMain());
        menu.Items.Add(name + " kapat", null, (_, _) => close());
        ContextMenuStrip = menu;
        OpenMain = openMain;
        DoubleClick += (_, _) => { if (HitAt() is null) openMain(); };
    }

    // ---- Tıklanabilir alanlar: her çizimde yeniden doldurulur ----
    protected readonly Action OpenMain;
    protected readonly List<(RectangleF Area, string Id, Action Act)> Hits = [];
    protected string? Hover;
    string? _down;

    string? HitAt() { var p = PointToClient(Cursor.Position); return Hits.FindLast(h => h.Area.Contains(p)).Id; }
    void Track()
    {
        var id = HitAt();
        if (id == Hover) return;
        Hover = id;
        Cursor = id is null ? Cursors.Default : Cursors.Hand;
        Redraw();
    }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); Track(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (Hover is not null) { Hover = null; Redraw(); } }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _down = e.Button == MouseButtons.Left ? HitAt() : null; }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var id = _down;
        _down = null;
        if (e.Button != MouseButtons.Left || id is null || id != HitAt()) return;
        Hits.FindLast(h => h.Id == id).Act();
        if (!IsDisposed) Redraw();
    }
    /// <summary>Sürükleme başladı, bırakınca tıklama sayılmasın.</summary>
    protected void CancelClick() => _down = null;

    /// <summary>Tek satırlık pano kaydı. Tıklanınca panoya kopyalar.</summary>
    protected void DrawClip(Graphics g, ClipStore clips, ClipItem c, RectangleF r, Font f, float alpha)
    {
        var id = "clip:" + c.Id;
        Hits.Add((r, id, () => clips.Copy(c.Id)));
        int A(int a) => (int)(a * Math.Clamp(alpha, 0, 1));
        if (Hover == id)
        {
            using var shape = Rounded(r, S(7));
            using var fill = new SolidBrush(Color.FromArgb(A(28), 255, 255, 255));
            g.FillPath(fill, shape);
        }
        float x = r.X + S(8), end = r.Right - S(8);
        if (clips.JustCopied(c.Id)) { Write(g, "Kopyalandı, yapıştırabilirsin", f, Color.FromArgb(A(255), Accent), x, r.Y + (r.Height - f.Height) / 2, end - x); return; }
        if (c.Kind == "image" && clips.Thumbnail(c) is { } picture)
        {
            var side = r.Height - S(6);
            var width = Math.Clamp(side * picture.Width / picture.Height, side * .6f, side * 2.2f);
            using var fade = new ImageAttributes();
            fade.SetColorMatrix(new ColorMatrix { Matrix33 = Math.Clamp(alpha, 0, 1) });
            g.DrawImage(picture, new Rectangle((int)x, (int)(r.Y + S(3)), (int)width, (int)side), 0, 0, picture.Width, picture.Height, GraphicsUnit.Pixel, fade);
            x += width + S(8);
        }
        Write(g, c.Label, f, Color.FromArgb(A(255), c.Kind == "link" ? Accent : Ink), x, r.Y + (r.Height - f.Height) / 2, end - x);
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        // katmanlı, etkinleşmez, Alt+Tab'da görünmez, üstte
        get { var p = base.CreateParams; p.ExStyle |= 0x80000 | 0x08000000 | 0x80 | 0x8; return p; }
    }
    protected override void OnDpiChanged(DpiChangedEventArgs e) { e.Cancel = true; base.OnDpiChanged(e); Redraw(); }

    protected float Scale96 => DeviceDpi / 96f;
    protected float S(float v) => v * Scale96;
    protected static Color LevelColor(int level) => level switch { 2 => Hot, 1 => Warm, _ => Ink };
    protected Font Bold(float px) => new("Segoe UI Semibold", S(px), GraphicsUnit.Pixel);
    protected Font Plain(float px) => new("Segoe UI", S(px), GraphicsUnit.Pixel);

    public abstract void Redraw();

    /// <summary>Oyunlar kendini üste aldığında pencere altta kalmasın.</summary>
    public void KeepOnTop() { if (Visible) SetWindowPos(Handle, -1, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); }

    protected bool ClickThrough
    {
        set
        {
            var style = GetWindowLongPtrW(Handle, -20);
            var next = value ? style | 0x20 : style & ~0x20;
            if (next != style) SetWindowLongPtrW(Handle, -20, next);
        }
    }

    protected static readonly StringFormat Format = new(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces, Trimming = StringTrimming.EllipsisCharacter };
    protected static float Measure(Graphics g, string text, Font f) => g.MeasureString(text, f, int.MaxValue, Format).Width;
    protected static void Write(Graphics g, string text, Font f, Color c, float x, float y, float width = 10000)
    {
        using var b = new SolidBrush(c);
        g.DrawString(text, f, b, new RectangleF(x, y, width, f.Height * 1.4f), Format);
    }

    protected static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        path.AddArc(r.X, r.Y, d, d, 180, 90); path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    protected unsafe void Render(Point at, Size size, Action<Graphics> draw)
    {
        if (!IsHandleCreated || size.Width <= 0 || size.Height <= 0) return;
        nint screen = GetDC(0), dc = CreateCompatibleDC(screen);
        var info = new BitmapInfo { Size = 40, Width = size.Width, Height = -size.Height, Planes = 1, Bits = 32 };
        var dib = CreateDIBSection(screen, ref info, 0, out var bits, 0, 0);
        try
        {
            if (dib == 0) return;
            using var bmp = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb, bits);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                draw(g);
            }
            if (KeepFrames) { LastFrame?.Dispose(); LastFrame = bmp.Clone(new Rectangle(Point.Empty, size), PixelFormat.Format32bppArgb); }
            var old = SelectObject(dc, dib);
            var src = Point.Empty;
            var blend = new Blend { Alpha = 255, Format = 1 };
            UpdateLayeredWindow(Handle, screen, ref at, ref size, dc, ref src, 0, ref blend, 2);
            SelectObject(dc, old);
        }
        finally
        {
            if (dib != 0) DeleteObject(dib);
            DeleteDC(dc);
            ReleaseDC(0, screen);
        }
    }

    protected override void Dispose(bool disposing) { if (disposing) LastFrame?.Dispose(); base.Dispose(disposing); }

    [StructLayout(LayoutKind.Sequential)] struct BitmapInfo { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, X, Y, Used, Important, Color; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct Blend { public byte Op, Flags, Alpha, Format; }
    [DllImport("user32.dll")] static extern nint GetDC(nint w);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint w, nint dc);
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(nint w, nint screen, ref Point at, ref Size size, nint dc, ref Point src, int key, ref Blend blend, int flags);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint w, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern nint GetWindowLongPtrW(nint w, int index);
    [DllImport("user32.dll")] static extern nint SetWindowLongPtrW(nint w, int index, nint value);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint o);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint o);
    [DllImport("gdi32.dll")] static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
}
