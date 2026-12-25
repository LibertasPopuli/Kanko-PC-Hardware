using ImageMagick;

namespace Kanko.Documents;

/// <summary>Resim okuma, çevirme ve küçültme.</summary>
static class Images
{
    static Images()
    {
        ResourceLimits.Memory = 1UL << 30;
        ResourceLimits.Width = ResourceLimits.Height = 40_000;
    }

    /// <summary>Türü uzantıdan değil içerikten anlar; tanımadığı hiçbir şeyi ImageMagick'e vermez.</summary>
    static MagickFormat? Sniff(ReadOnlySpan<byte> b)
    {
        if (b.Length < 16) return null;
        if (b.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return MagickFormat.Jpeg;
        if (b.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47])) return MagickFormat.Png;
        if (b.StartsWith("GIF8"u8)) return MagickFormat.Gif;
        if (b.StartsWith("BM"u8)) return MagickFormat.Bmp;
        if (b.StartsWith("II*\0"u8) || b.StartsWith("MM\0*"u8)) return MagickFormat.Tiff;
        if (b.StartsWith("RIFF"u8) && b[8..].StartsWith("WEBP"u8)) return MagickFormat.WebP;
        if (b[4..].StartsWith("ftyp"u8)) return b[8..].StartsWith("avif"u8) || b[8..].StartsWith("avis"u8) ? MagickFormat.Avif : b[8..].StartsWith("hei"u8) || b[8..].StartsWith("hev"u8) || b[8..].StartsWith("mif1"u8) || b[8..].StartsWith("msf1"u8) ? MagickFormat.Heic : null;
        return null;
    }

    static ConvertException Broken => new("Resim açılamadı, dosya bozuk ya da desteklenmiyor.");

    /// <summary>Bütün sayfalar (çok sayfalı TIFF); hareketli resimlerin ilk karesi. Fotoğrafın yönü düzeltilir.</summary>
    static MagickImageCollection Open(byte[] data)
    {
        var format = Sniff(data) ?? throw Broken;
        var all = new MagickImageCollection();
        try
        {
            all.Read(data, new MagickReadSettings { Format = format, FrameIndex = 0, FrameCount = format == MagickFormat.Tiff ? 500u : 1u });
            foreach (var i in all) { i.AutoOrient(); i.ResetPage(); if (i.ColorSpace == ColorSpace.CMYK) i.TransformColorSpace(ColorProfiles.USWebCoatedSWOP, ColorProfiles.SRGB); }
            return all;
        }
        catch (MagickException) { all.Dispose(); throw Broken; }
    }

    static byte[] Jpeg(IMagickImage<byte> i, uint quality)
    {
        using var c = i.Clone();
        if (c.HasAlpha) { c.BackgroundColor = MagickColors.White; c.Alpha(AlphaAction.Remove); }
        c.Quality = quality;
        return c.ToByteArray(MagickFormat.Jpeg);
    }

    public static List<byte[]> To(byte[] data, string target)
    {
        using var all = Open(data);
        if (target == "tiff") { foreach (var i in all) i.Settings.Compression = CompressionMethod.LZW; return [all.ToByteArray(MagickFormat.Tiff)]; }
        return [.. all.Select(i =>
        {
            if (target == "jpg") return Jpeg(i, 92);
            if (target == "webp") i.Quality = 90;
            return i.ToByteArray(target == "png" ? MagickFormat.Png : MagickFormat.WebP);
        })];
    }

    /// <summary>PDF'e gömülecek sayfalar. Düz JPEG'e dokunulmaz, kalite kaybı olmaz.</summary>
    public static List<(byte[] Data, int Width, int Height)> ForPdf(byte[] data)
    {
        using var all = Open(data);
        if (Sniff(data) == MagickFormat.Jpeg && new MagickImageInfo(data) is { ColorSpace: ColorSpace.sRGB or ColorSpace.Gray, Orientation: ImageMagick.Orientation.Undefined or ImageMagick.Orientation.TopLeft })
            return [(data, (int)all[0].Width, (int)all[0].Height)];
        return [.. all.Select(i => (Jpeg(i, 92), (int)i.Width, (int)i.Height))];
    }

    /// <summary>Belgelerin taşıyabildiği tür: JPEG, PNG, GIF, BMP aynen; diğerleri PNG'ye çevrilir. Olmazsa null.</summary>
    public static byte[]? ForDocument(byte[] data)
    {
        var format = Sniff(data);
        if (format is MagickFormat.Jpeg or MagickFormat.Png or MagickFormat.Gif or MagickFormat.Bmp) return data;
        if (format is null) return null;
        try { using var all = Open(data); return all[0].ToByteArray(MagickFormat.Png); }
        catch (ConvertException) { return null; }
    }

    /// <summary>Verilen boyutun altına inen en iyi JPEG. Olmazsa null.</summary>
    public static byte[]? Shrink(byte[] data, long max)
    {
        using var all = Open(data);
        if (all.Count > 1) throw new ConvertException("Bu resim çok sayfalı. Önce PDF yap, sonra PDF'i küçült.");
        using var i = (MagickImage)all[0].Clone();
        i.Strip();
        for (var round = 0; round < 10; round++)
        {
            byte[]? best = null;
            for (uint low = 45, high = 92; low <= high;)
            {
                var q = (low + high) / 2;
                var jpg = Jpeg(i, q);
                if (jpg.Length <= max) { best = jpg; low = q + 1; } else high = q - 1;
            }
            if (best is not null) return best;
            i.Resize(new Percentage(75));
        }
        return null;
    }

    /// <summary>PDF içindeki bir JPEG'i küçültür. Kazanç yoksa ya da renk düzeni sıradan değilse null.</summary>
    public static (byte[] Data, int Width, int Height, bool Gray)? Smaller(IMagickImage<byte> i, int longSide, uint quality, long now)
    {
        if (Math.Max(i.Width, i.Height) > longSide) i.Resize(new MagickGeometry((uint)longSide, (uint)longSide));
        var gray = i.ColorSpace == ColorSpace.Gray;
        i.Strip();
        i.Quality = quality;
        var jpg = i.ToByteArray(MagickFormat.Jpeg);
        return jpg.Length < now * 9 / 10 ? (jpg, (int)i.Width, (int)i.Height, gray) : null;
    }
}
