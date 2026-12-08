using Avalonia.Controls;

namespace Folio.Views;

/// <summary>Shown while Folio starts: the PDF engine loads and the main window is built.</summary>
public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
        VersionText.Text = $"Version {typeof(SplashWindow).Assembly.GetName().Version?.ToString(3)}";
    }

    public string Status
    {
        get => StatusText.Text ?? "";
        set => StatusText.Text = value;
    }
}
