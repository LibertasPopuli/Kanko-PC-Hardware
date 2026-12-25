using System.Runtime.InteropServices;
using System.Text;

namespace Kanko.Widgets;

/// <summary>
/// Ekranın üst ortasında duran, fare üzerine gelince büyüyen gösterge.
/// Küçükken tıklamalar altındaki pencereye geçer, böylece tarayıcı sekmelerini kapatmaz.
/// </summary>
sealed class Island : Overlay
{
    const int Columns = 3;
    readonly Settings _settings;
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 60 };
    List<Cell> _small = [], _big = [];
    float _open, _smallWidth;     // _open: 0 küçük, 1 büyük
    bool _target, _covered;
    long _hoverSince, _leftSince, _lastTick;
    Rectangle _bounds;
    /// <summary>Otomatik testte fare olmadan büyütmek için.</summary>
    public bool ForceOpen;

    public Island(Settings settings, Action openMain, Action close) : base(openMain, close, "Ada")
    {
        _settings = settings;
        Location = Target.Bounds.Location; // doğru monitörün ölçeği alınsın
        _timer.Tick += (_, _) => Step();
    }

    Screen Target => Screen.AllScreens.FirstOrDefault(s => s.DeviceName == _settings.IslandScreen) ?? Screen.PrimaryScreen!;

    public void Set(List<Cell> small, List<Cell> big, bool layoutChanged)
    {
        _small = small;
        _big = big;
        if (layoutChanged) _smallWidth = 0;
        _covered = _settings.IslandHideFullscreen && FullscreenOn(Target);
        Redraw();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ClickThrough = true;
        _timer.Start();
        Redraw();
    }

    bool Tiny => _settings.IslandHide || _small.Count == 0;

    void Step()
    {
        var now = Environment.TickCount64;
        var p = Cursor.Position;
        var screen = Target.Bounds;
        // Küçükken: üst kenara değen ya da göstergenin üzerinde kısa süre bekleyen fare açar.
        var zone = _bounds.Width == 0 ? new Rectangle(screen.Left + screen.Width / 2 - (int)S(110), screen.Top, (int)S(220), 2)
            : Rectangle.FromLTRB(_bounds.Left, screen.Top, _bounds.Right, _bounds.Bottom);
        var over = !_covered && zone.Contains(p) || ForceOpen;
        if (over) { _leftSince = 0; if (_hoverSince == 0) _hoverSince = now; } else { _hoverSince = 0; if (_leftSince == 0) _leftSince = now; }
        var edge = p.Y <= screen.Top + 1;
        if (!_target && over && (edge || ForceOpen || now - _hoverSince > 250)) _target = true;
        else if (_target && !over && now - _leftSince > 250) _target = false;

        var goal = _target ? 1f : 0f;
        if (_open == goal) { _timer.Interval = 60; _lastTick = 0; return; }
        if (_lastTick == 0) { _lastTick = now; _timer.Interval = 15; ClickThrough = !_target; }
        var step = SystemInformation.UIEffectsEnabled ? Math.Max(1, now - _lastTick) / 190f : 1;
        _lastTick = now;
        _open = goal > _open ? Math.Min(1, _open + step) : Math.Max(0, _open - step);
        Redraw();
    }

    public override void Redraw()
    {
        if (!Visible) return;
        using Font bold = Bold(13), plain = Plain(12), tileValue = Bold(16), tileLabel = Plain(12);
        float gap = S(14), inner = S(5), smallHeight = S(28);
        float need;
        using (var g = CreateGraphics())
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            need = _small.Sum(c => Measure(g, c.Short, plain) + c.Values.Sum(v => inner + Measure(g, v.Value!, bold))) + Math.Max(0, _small.Count - 1) * gap + S(30);
            _smallWidth = Math.Max(_smallWidth, need);
        }
        // Yatay hareket olmadan yumuşak yavaşlama
        var t = 1 - MathF.Pow(1 - _open, 3);
        var cols = Math.Clamp(_big.Count, 1, Columns);
        var rows = Math.Max(1, (_big.Count + cols - 1) / cols);
        float tileW = S(168), tileH = S(46), pad = S(18);
        var small = Tiny ? new SizeF(S(70), S(4)) : new SizeF(_smallWidth, smallHeight);
        var big = new SizeF(cols * tileW + 2 * pad - S(20), rows * tileH + 2 * S(12));
        var size = new Size((int)MathF.Ceiling(small.Width + (big.Width - small.Width) * t), (int)MathF.Ceiling(small.Height + (big.Height - small.Height) * t));
        var screen = Target.Bounds;
        var at = new Point(screen.Left + (screen.Width - size.Width) / 2, screen.Top + (Tiny && _open == 0 ? 0 : (int)S(6)));
        var hidden = _covered && !ForceOpen || Tiny && _open == 0;
        _bounds = hidden ? Rectangle.Empty : new Rectangle(at, size);
        Render(at, size, g =>
        {
            if (hidden) return; // tamamen saydam
            using var shape = Rounded(new RectangleF(.5f, .5f, size.Width - 1, size.Height - 1), S(14) + S(8) * t);
            using var fill = new SolidBrush(Color.FromArgb(246, 8, 10, 11));
            using var pen = new Pen(Color.FromArgb(52, 62, 66));
            g.FillPath(fill, shape);
            g.DrawPath(pen, shape);
            static Color Fade(Color c, float a) => Color.FromArgb((int)(255 * Math.Clamp(a, 0, 1)), c);
            var smallAlpha = Tiny ? 0 : 1 - t * 2.5f;
            if (smallAlpha > 0)
            {
                var x = (size.Width - (need - S(30))) / 2;
                foreach (var c in _small)
                {
                    Write(g, c.Short, plain, Fade(Soft, smallAlpha), x, (smallHeight - plain.Height) / 2);
                    x += Measure(g, c.Short, plain);
                    foreach (var v in c.Values)
                    {
                        x += inner;
                        Write(g, v.Value!, bold, Fade(LevelColor(v.Level), smallAlpha), x, (smallHeight - bold.Height) / 2);
                        x += Measure(g, v.Value!, bold);
                    }
                    x += gap;
                }
            }
            var bigAlpha = t * 2 - 1;
            if (bigAlpha <= 0) return;
            if (_big.Count == 0) Write(g, "Değer seçilmedi", plain, Fade(Soft, bigAlpha), pad, S(24));
            for (var i = 0; i < _big.Count; i++)
            {
                float x = pad + i % cols * tileW, y = S(12) + i / cols * tileH, w = tileW - S(20);
                Write(g, _big[i].Label, tileLabel, Fade(Soft, bigAlpha), x, y + S(3), w);
                var vx = x;
                using var f = Fit(g, _big[i], w, tileValue);
                foreach (var v in _big[i].Values)
                {
                    Write(g, v.Value!, f, Fade(LevelColor(v.Level), bigAlpha), vx, y + S(20), x + w - vx + S(4));
                    vx += Measure(g, v.Value!, f) + S(9);
                }
            }
        });
    }

    /// <summary>Çok değer seçilen kutuda yazıyı sığacak kadar küçültür.</summary>
    Font Fit(Graphics g, Cell c, float width, Font f)
    {
        var need = c.Values.Sum(v => Measure(g, v.Value!, f)) + (c.Values.Count - 1) * S(9);
        return new Font(f.FontFamily, Math.Max(S(10), f.Size * Math.Min(1, width / Math.Max(1, need))), GraphicsUnit.Pixel);
    }

    static bool FullscreenOn(Screen screen)
    {
        var w = GetForegroundWindow();
        if (w == 0 || !GetWindowRect(w, out var r)) return false;
        var name = new StringBuilder(64);
        GetClassNameW(w, name, 64);
        if (name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd") return false; // masaüstü
        var b = screen.Bounds;
        return r.Left <= b.Left && r.Top <= b.Top && r.Right >= b.Right && r.Bottom >= b.Bottom;
    }

    protected override void Dispose(bool disposing) { if (disposing) _timer.Dispose(); base.Dispose(disposing); }

    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint w, out Rect r);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(nint w, StringBuilder name, int size);
}
