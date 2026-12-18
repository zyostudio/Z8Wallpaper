using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using System.Windows.Media;

namespace Z8Wall.ViewModels;

public sealed class FilterChip : INotifyPropertyChanged
{
    private int _count;
    private bool _isSelected;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Key { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string Symbol { get; init; } = string.Empty;

    public int Count
    {
        get => _count;
        set
        {
            if (_count == value) return;
            _count = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CountText));
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            OnPropertyChanged();
        }
    }

    public string CountText => _count.ToString(CultureInfo.InvariantCulture);

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class PresetOption : INotifyPropertyChanged
{
    private bool _isSelected;

    public event PropertyChangedEventHandler? PropertyChanged;

    public Models.PerformancePreset Preset { get; init; }
    public string Title { get; init; } = string.Empty;
    public string ShortDescription { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string Glyph { get; init; } = string.Empty;
    public string AccentHex { get; init; } = "#45C8FF";
    public Brush AccentBrush { get; init; } = Brushes.DeepSkyBlue;
    public Brush AccentSoftBrush { get; init; } = Brushes.Transparent;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }
}

public sealed record SortChoice(string Key, string Label)
{
    public override string ToString() => Label;
}

public sealed record MonitorChoice(string DeviceName, string Label);

/// <summary>Converts true to Collapsed and false to Visible (for empty-state overlays).</summary>
public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is System.Windows.Visibility.Collapsed;
}

/// <summary>Visible when the bound string has non-whitespace content.</summary>
public sealed class StringToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string s && !string.IsNullOrWhiteSpace(s) ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
