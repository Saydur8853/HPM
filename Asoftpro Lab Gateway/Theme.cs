using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Interop;
using Button = System.Windows.Controls.Button;
using Control = System.Windows.Controls.Control;
using TextBox = System.Windows.Controls.TextBox;

namespace Asoftpro.LabGateway;

internal static class Theme
{
    public static void Apply(Window window)
    {
        window.FontFamily = new FontFamily("Segoe UI"); window.FontSize = 14;
        window.Background = Brush("#F3F6FA"); window.Foreground = Brush("#14283F");
        window.Loaded += (_, _) => FitToWorkArea(window);
        var button = new Style(typeof(Button));
        button.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(16, 10, 16, 10)));
        button.Setters.Add(new Setter(Control.BackgroundProperty, Brush("#087F8C")));
        button.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
        button.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        button.Setters.Add(new Setter(Control.CursorProperty, System.Windows.Input.Cursors.Hand));
        window.Resources[typeof(Button)] = button;
        var text = new Style(typeof(TextBox));
        text.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 8, 10, 8)));
        text.Setters.Add(new Setter(Control.BorderBrushProperty, Brush("#CCD6E0")));
        text.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
        window.Resources[typeof(TextBox)] = text;
        var password = new Style(typeof(PasswordBox));
        password.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 8, 10, 8)));
        password.Setters.Add(new Setter(Control.BorderBrushProperty, Brush("#CCD6E0")));
        window.Resources[typeof(PasswordBox)] = password;
        var grid = new Style(typeof(DataGrid));
        grid.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.White));
        grid.Setters.Add(new Setter(DataGrid.HorizontalGridLinesBrushProperty, Brush("#E7EDF3")));
        grid.Setters.Add(new Setter(DataGrid.RowBackgroundProperty, Brushes.White));
        grid.Setters.Add(new Setter(DataGrid.AlternatingRowBackgroundProperty, Brush("#F7F9FC")));
        grid.Setters.Add(new Setter(DataGrid.ColumnHeaderHeightProperty, 34.0));
        grid.Setters.Add(new Setter(DataGrid.RowHeaderWidthProperty, 0.0));
        window.Resources[typeof(DataGrid)] = grid;
    }
    private static void FitToWorkArea(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var pixels = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
        var transform = PresentationSource.FromVisual(window)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var area = Rect.Transform(new Rect(pixels.X, pixels.Y, pixels.Width, pixels.Height), transform);
        window.MinWidth = Math.Min(window.MinWidth, area.Width);
        window.MinHeight = Math.Min(window.MinHeight, area.Height);
        if (window.WindowState != WindowState.Normal) return;
        window.Width = Math.Min(window.Width, area.Width);
        window.Height = Math.Min(window.Height, area.Height);
        window.Left = Math.Clamp(window.Left, area.Left, Math.Max(area.Left, area.Right - window.Width));
        window.Top = Math.Clamp(window.Top, area.Top, Math.Max(area.Top, area.Bottom - window.Height));
    }
    public static SolidColorBrush Brush(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
}
