using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Folio.Services;
using Folio.ViewModels;
using Folio.Views;

namespace Folio;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            var viewModel = new MainWindowViewModel(
                FolioServices.CreateDefault() with { Settings = new Settings.SettingsStore(Settings.SettingsStore.DefaultPath) },
                new DialogService(() => window));
            window.DataContext = viewModel;
            desktop.MainWindow = window;
            desktop.Exit += (_, _) => viewModel.Dispose();

            // Files passed on the command line ("Open with Folio") open once the window is up.
            var files = (desktop.Args ?? []).Where(File.Exists).ToArray();
            if (files.Length > 0) window.Opened += async (_, _) => await viewModel.OpenFilesAsync(files);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
