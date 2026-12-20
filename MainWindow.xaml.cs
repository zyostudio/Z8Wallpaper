using System.ComponentModel;
using System.Windows;
using System.Windows.Input;

namespace Z8Wall;

public partial class MainWindow : Window
{
    private bool _forceClose;

    public MainWindow()
    {
        InitializeComponent();

        // Fit the initial window to the current display's work area (e.g. 1080p laptops at 150% scaling).
        var area = SystemParameters.WorkArea;
        if (area.Width > 0 && area.Height > 0)
        {
            MinWidth = Math.Min(MinWidth, area.Width);
            MinHeight = Math.Min(MinHeight, area.Height);
            Width = Math.Min(Width, area.Width);
            Height = Math.Min(Height, area.Height);
        }

        Loaded += (_, _) => UpdateMaximizeVisual();
    }

    /// <summary>Closes the window for a real application exit, bypassing hide-to-tray.</summary>
    public void CloseForExit()
    {
        _forceClose = true;
        Close();
    }

    private void TopBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
            }
            catch
            {
                // DragMove can throw if the mouse button was released in the meantime.
            }
        }
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeButton_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_StateChanged(object sender, EventArgs e)
    {
        UpdateMaximizeVisual();
        (Application.Current as App)?.OnMainWindowStateChanged(WindowState);
    }

    private void UpdateMaximizeVisual()
    {
        if (MaxGlyph is null) return;
        MaxGlyph.Text = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_forceClose || (Application.Current is App { IsExiting: true }))
        {
            return;
        }

        // Closing the window keeps Z8Wall (and the live wallpaper) running in the tray.
        e.Cancel = true;
        Hide();
        var app = Application.Current as App;
        app?.NotifyHiddenToTray();
        app?.OnMainWindowHidden(this);
    }
}
