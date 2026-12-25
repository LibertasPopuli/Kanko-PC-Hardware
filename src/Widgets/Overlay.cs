using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace Kanko.Widgets;

/// <summary>Kenarları yumuşak, saydam, hep üstte duran ve odağı hiç almayan pencere.</summary>
abstract class Overlay : Form
{
    protected static readonly Color Ink = Color.FromArgb(240, 244, 242), Soft = Color.FromArgb(165, 176, 173);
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
        DoubleClick += (_, _) => openMain();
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
