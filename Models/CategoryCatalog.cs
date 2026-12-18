using System.Windows;
using System.Windows.Media;

namespace Z8Wall.Models;

public sealed record CategoryInfo(
    string Key,
    string DisplayName,
    string Symbol,
    string Description,
    string AccentHex,
    string[] CoverHexes);

/// <summary>Canonical wallpaper categories and their visual identity.</summary>
public static class CategoryCatalog
{
    public const string All = "All";
    public const string Imported = "Imported";

    public static readonly CategoryInfo Anime = new("Anime", "Anime", "✦", "Neon nights, illustrated worlds and cinematic characters.", "#FF7FC8", new[] { "#2A165C", "#3A2A9E", "#C94B9D" });
    public static readonly CategoryInfo Nature = new("Nature", "Nature", "❖", "Mountains, water and quiet places to breathe.", "#4FD1A5", new[] { "#0C2B24", "#14584F", "#3BA58D" });
    public static readonly CategoryInfo Space = new("Space", "Space", "✧", "Planets, nebulae and horizons beyond the map.", "#6AA9FF", new[] { "#060B24", "#16276A", "#3D7BE0" });
    public static readonly CategoryInfo Abstract = new("Abstract", "Abstract", "◈", "Liquid light, geometry and flowing color.", "#B07CFF", new[] { "#170E38", "#41267A", "#A24DE0" });
    public static readonly CategoryInfo Gaming = new("Gaming", "Gaming", "◆", "Neon grids, retro futures and after-hours energy.", "#45D8FF", new[] { "#070A20", "#231957", "#B238A0" });
    public static readonly CategoryInfo Minimal = new("Minimal", "Minimal", "△", "Calm silhouettes and clean negative space.", "#9CC7DB", new[] { "#081624", "#143348", "#4D879C" });
    public static readonly CategoryInfo ImportedInfo = new(Imported, "Imported", "＋", "Wallpapers you imported from your PC.", "#FFB454", new[] { "#171C2A", "#2F3650", "#9B6B2F" });

    public static readonly CategoryInfo[] Categories = { Anime, Nature, Space, Abstract, Gaming, Minimal };
    public static readonly CategoryInfo[] AllInfos = { Anime, Nature, Space, Abstract, Gaming, Minimal, ImportedInfo };

    /// <summary>Folders the library creates and scans, in display order.</summary>
    public static readonly string[] AllFolderNames = { "Anime", "Nature", "Space", "Abstract", "Gaming", "Minimal", Imported };

    public static readonly string[] FilterNames = { All, "Anime", "Nature", "Space", "Abstract", "Gaming", "Minimal", Imported };

    public static CategoryInfo? Find(string? key) =>
        AllInfos.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase));

    public static Color AccentColor(string? key)
    {
        var info = Find(key);
        return (Color)ColorConverter.ConvertFromString(info?.AccentHex ?? "#45C8FF")!;
    }

    public static string SymbolFor(string? key) => Find(key)?.Symbol ?? "•";
    public static string DisplayNameFor(string? key) => Find(key)?.DisplayName ?? key ?? "";

    public static int OrderOf(string? key)
    {
        if (string.Equals(key, All, StringComparison.OrdinalIgnoreCase)) return -1;
        for (var i = 0; i < AllInfos.Length; i++)
        {
            if (string.Equals(AllInfos[i].Key, key, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return 99;
    }

    public static bool IsCategory(string? key) =>
        AllFolderNames.Any(c => string.Equals(c, key, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Creates frozen brushes that can safely be created on background threads.</summary>
public static class UiBrushes
{
    private static readonly Dictionary<string, Brush> CoverBrushes = BuildCoverBrushes();
    private static readonly Dictionary<string, Brush> AccentBrushes = BuildAccentBrushes();

    private static Dictionary<string, Brush> BuildCoverBrushes()
    {
        var result = new Dictionary<string, Brush>(StringComparer.OrdinalIgnoreCase);
        foreach (var info in CategoryCatalog.AllInfos)
        {
            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1)
            };
            var count = info.CoverHexes.Length;
            for (var i = 0; i < count; i++)
            {
                brush.GradientStops.Add(new GradientStop(
                    (Color)ColorConverter.ConvertFromString(info.CoverHexes[i])!,
                    count == 1 ? 0 : (double)i / (count - 1)));
            }
            brush.Freeze();
            result[info.Key] = brush;
        }
        return result;
    }

    private static Dictionary<string, Brush> BuildAccentBrushes()
    {
        var result = new Dictionary<string, Brush>(StringComparer.OrdinalIgnoreCase);
        foreach (var info in CategoryCatalog.AllInfos)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(info.AccentHex)!);
            brush.Freeze();
            result[info.Key] = brush;
        }
        return result;
    }

    public static Brush GetCoverBrush(string? category) =>
        CoverBrushes.TryGetValue(category ?? "", out var brush) ? brush : CoverBrushes[CategoryCatalog.Minimal.Key];

    public static Brush GetAccentBrush(string? category) =>
        AccentBrushes.TryGetValue(category ?? "", out var brush) ? brush : AccentBrushes[CategoryCatalog.Minimal.Key];

    public static Color HexColor(string hex) => (Color)ColorConverter.ConvertFromString(hex)!;
}
