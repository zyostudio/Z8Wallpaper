using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Z8Wall.Models;

namespace Z8Wall.Services;

/// <summary>Gets cached video thumbnails (Explorer frame or original procedural tile).</summary>
public static class ThumbnailService
{
    public const int ThumbWidth = 640;
    public const int ThumbHeight = 360;
    private const string CacheVersion = "v3";

    public static string CacheKey(WallpaperItem item)
    {
        var raw = $"{item.Id.ToLowerInvariant()}|{item.FileModifiedUtc.Ticks}|{CacheVersion}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash, 0, 10).ToLowerInvariant();
    }

    public static void Invalidate(WallpaperItem item)
    {
        try
        {
            var path = Path.Combine(AppPaths.ThumbnailCacheRoot, CacheKey(item) + ".png");
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Could not delete thumbnail cache entry: " + ex.Message);
        }
    }

    /// <summary>Blocking; call from a background STA worker.</summary>
    public static ImageSource GetOrCreate(WallpaperItem item)
    {
        var path = Path.Combine(AppPaths.ThumbnailCacheRoot, CacheKey(item) + ".png");
        try
        {
            var cached = TryLoadBitmap(path);
            if (cached is not null) return cached;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Cached thumbnail unreadable: " + ex.Message);
        }

        ImageSource image = ShellInterop.TryGetThumbnail(item.FilePath, ThumbWidth, ThumbHeight) ?? CreateFallback(item);
        try
        {
            Directory.CreateDirectory(AppPaths.ThumbnailCacheRoot);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create((BitmapSource)image));
            var temp = path + ".tmp";
            using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                encoder.Save(fs);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Could not save thumbnail cache entry: " + ex.Message);
        }
        return image;
    }

    private static BitmapSource? TryLoadBitmap(string path)
    {
        if (!File.Exists(path)) return null;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var frame = BitmapFrame.Create(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        frame.Freeze();
        return frame;
    }

    /// <summary>Creates an original on-brand gradient card used when Explorer has no thumbnail.</summary>
    public static BitmapSource CreateFallback(WallpaperItem item)
    {
        const int w = ThumbWidth, h = ThumbHeight;
        var info = CategoryCatalog.Find(item.Category) ?? CategoryCatalog.Minimal;
        var c0 = UiBrushes.HexColor(info.CoverHexes[0]);
        var c1 = UiBrushes.HexColor(info.CoverHexes[1 % info.CoverHexes.Length]);
        var c2 = UiBrushes.HexColor(info.CoverHexes[2 % info.CoverHexes.Length]);

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var bg = new LinearGradientBrush(c0, c2, new Point(0, 0), new Point(1, 1));
            bg.GradientStops.Insert(1, new GradientStop(c1, 0.55));
            bg.Freeze();
            dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));

            // Soft light pools.
            var glowA = new RadialGradientBrush(Color.FromArgb(130, c2.R, c2.G, c2.B), Color.FromArgb(0, c2.R, c2.G, c2.B));
            dc.DrawEllipse(glowA, null, new Point(w * 0.78, h * 0.22), w * 0.45, h * 0.6);
            var glowB = new RadialGradientBrush(Color.FromArgb(70, 255, 255, 255), Color.FromArgb(0, 255, 255, 255));
            dc.DrawEllipse(glowB, null, new Point(w * 0.18, h * 0.85), w * 0.4, h * 0.45);

            // Fine diagonal light lines.
            var linePen = new Pen(new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)), 1.2);
            linePen.Freeze();
            for (var i = -2; i < 9; i++)
            {
                dc.DrawLine(linePen, new Point(i * 96, h), new Point(i * 96 + 210, 0));
            }

            // Large category glyph watermark.
            var glyphBrush = new SolidColorBrush(Color.FromArgb(58, 255, 255, 255));
            glyphBrush.Freeze();
            var glyph = new FormattedText(
                info.Symbol,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI Symbol"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                190,
                glyphBrush,
                1.0);
            dc.DrawText(glyph, new Point(w - glyph.Width - 22, h - glyph.Height - 26));

            // Category tag.
            var tagBg = new SolidColorBrush(Color.FromArgb(110, 4, 10, 22));
            tagBg.Freeze();
            var tagText = new FormattedText(
                info.DisplayName.ToUpperInvariant(),
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                16,
                new SolidColorBrush(Color.FromArgb(235, 232, 250, 255)),
                1.0);
            var tagRect = new Rect(28, 28, tagText.Width + 34, 36);
            dc.DrawRoundedRectangle(tagBg, null, tagRect, 18, 18);
            dc.DrawText(tagText, new Point(45, 37));

            // Title.
            var titleText = new FormattedText(
                item.Name,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                40,
                Brushes.White,
                1.0)
            {
                MaxTextWidth = w - 70,
                MaxLineCount = 2,
                Trimming = TextTrimming.CharacterEllipsis
            };
            dc.DrawText(titleText, new Point(32, h - titleText.Height - 28));
        }

        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }
}
