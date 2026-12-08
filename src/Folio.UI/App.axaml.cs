using System.Diagnostics;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Folio.Services;
using Folio.ViewModels;
using Folio.Views;

namespace Folio;

public partial class App : Application
{
    /// <summary>The splash stays at least this long so it reads as intentional rather than a flicker.</summary>
    private static readonly TimeSpan MinimumSplash = TimeSpan.FromMilliseconds(900);

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    private static async Task StartAsync(IClassicDesktopStyleApplicationLifetime desktop, SplashWindow splash)
    {
        var clock = Stopwatch.StartNew();
        splash.Status = "Loading the PDF engine…";
        await Task.Run(Pdf.Pdfium.PdfiumEngine.Warmup);

        splash.Status = "Opening the workspace…";
        var window = new MainWindow();
        var viewModel = new MainWindowViewModel(
            FolioServices.CreateDefault() with { Settings = new Settings.SettingsStore(Settings.SettingsStore.DefaultPath) },
            new DialogService(() => window));
        window.DataContext = viewModel;
        desktop.Exit += (_, _) => viewModel.Dispose();

        var wait = MinimumSplash - clock.Elapsed;
        if (wait > TimeSpan.Zero) await Task.Delay(wait);

        desktop.MainWindow = window;
        window.Show();
        splash.Close();

        // Files passed on the command line ("Open with Folio") open once the window is up.
        var files = (desktop.Args ?? []).Where(File.Exists).ToArray();
        if (files.Length > 0) await viewModel.OpenFilesAsync(files);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Theme first so the splash already matches; then a splash shows at once and the main window
            // follows once the PDF engine has loaded.
            var saved = new Settings.SettingsStore(Settings.SettingsStore.DefaultPath).Load();
            ThemeService.ApplyTheme(saved.Theme);
            ThemeService.ApplyAccent(saved.AccentColor);
            var splash = new SplashWindow();
            desktop.MainWindow = splash;
            splash.Show();
            Dispatcher.UIThread.Post(() => _ = StartAsync(desktop, splash), DispatcherPriority.Background);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
