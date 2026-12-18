using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace Z8Wall.Models;

/// <summary>A single video wallpaper discovered in the Z8Wall library.</summary>
public sealed class WallpaperItem : INotifyPropertyChanged
{
    private bool _isFavorite;
    private ImageSource? _thumbnail;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id { get; init; } = string.Empty;
    public string RelativePath { get; init; } = string.Empty;
    public string FilePath { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public int Width { get; init; }
    public int Height { get; init; }
    public double DurationSeconds { get; init; }
    public long FileSizeBytes { get; init; }
    public DateTime AddedUtc { get; init; }
    public DateTime FileModifiedUtc { get; init; }

    public bool IsImported => string.Equals(Category, CategoryCatalog.Imported, StringComparison.OrdinalIgnoreCase);
    public Brush CoverBrush => UiBrushes.GetCoverBrush(Category);
    public Brush AccentBrush => UiBrushes.GetAccentBrush(Category);
    public string CategorySymbol => CategoryCatalog.SymbolFor(Category);
    public string CategoryDisplay => CategoryCatalog.DisplayNameFor(Category);
    public string CategoryInitial => IsImported ? "＋" : string.IsNullOrEmpty(Category) ? "?" : Category[..1];
    public string TypeBadge => IsImported ? "IMPORTED" : Category.ToUpperInvariant();

    public string ResolutionText => Width > 0 && Height > 0 ? $"{Width} × {Height}" : "Video";
    public string DurationText => DurationSeconds > 0 ? FormatDuration(DurationSeconds) : "--:--";
    public string MetaLine => $"{ResolutionText}  ·  {DurationText}";
    public string SizeText => FormatBytes(FileSizeBytes);

    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (_isFavorite == value) return;
            _isFavorite = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(FavoriteGlyph));
            OnPropertyChanged(nameof(FavoriteToolTip));
        }
    }

    public string FavoriteGlyph => _isFavorite ? "\uE735" : "\uE734";
    public string FavoriteToolTip => _isFavorite ? "Remove from favorites" : "Add to favorites";

    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            if (ReferenceEquals(_thumbnail, value)) return;
            _thumbnail = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasThumbnail));
        }
    }

    public bool HasThumbnail => _thumbnail is not null;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public static string FormatDuration(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds <= 0) return "--:--";
        var ts = TimeSpan.FromSeconds(seconds);
        if (ts.TotalHours >= 1) return $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}";
        return $"{(int)ts.TotalMinutes:00}:{ts.Seconds:00}";
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):0.0} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):0.00} GB";
    }
}

/// <summary>Grouped category section used by the library page.</summary>
public sealed class CategorySection
{
    public string Category { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string Symbol { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string CountText { get; init; } = string.Empty;
    public IReadOnlyList<WallpaperItem> Items { get; init; } = Array.Empty<WallpaperItem>();
    public Brush AccentBrush => UiBrushes.GetAccentBrush(Category);
}

/// <summary>Category tile shown on the Home dashboard.</summary>
public sealed class CategoryTile : INotifyPropertyChanged
{
    private int _count;
    private ImageSource? _cover;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Category { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string Symbol { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public Brush FallbackBrush => UiBrushes.GetCoverBrush(Category);
    public string CountText => _count switch
    {
        0 => "Empty",
        1 => "1 Wallpaper",
        _ => $"{_count} Wallpapers"
    };

    public ImageSource? Cover
    {
        get => _cover;
        set
        {
            if (ReferenceEquals(_cover, value)) return;
            _cover = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasCover));
        }
    }

    public bool HasCover => _cover is not null;

    public void Update(int count, ImageSource? cover)
    {
        _count = count;
        Cover = cover;
        OnPropertyChanged(nameof(CountText));
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
