using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Folio.PdfTests;
using Folio.Services;
using Folio.Settings;
using Folio.ViewModels;
using Folio.Views;

namespace Folio.UITests;

public sealed class RecentFilesTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly SettingsStore _settings;
    private readonly MainWindowViewModel _vm;
    private readonly MainWindow _window;

    public RecentFilesTests()
    {
        _settings = new SettingsStore(_dir.File("settings.json"));
        _vm = new MainWindowViewModel(FolioServices.CreateDefault() with { Settings = _settings }, _dialogs);
        _window = new MainWindow { DataContext = _vm, Width = 1360, Height = 880 };
        _window.Show();
    }

    public void Dispose()
    {
        _window.Close();
        _vm.Dispose();
        _dir.Dispose();
    }

    private string Sample(string name) => MiniPdf.Write(_dir.File(name), [new("Alpha page"), new("Beta page")]);

    private async Task Settle()
    {
        for (var i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            _window.UpdateLayout();
            await Task.Delay(10);
        }
    }

    private IEnumerable<string?> Paths() => _vm.RecentFiles.Select(r => r.Path);

    [AvaloniaFact]
    public async Task Opening_and_saving_as_put_files_at_the_top_and_persist()
    {
        var a = Sample("a.pdf");
        var b = Sample("b.pdf");
        await _vm.OpenFilesAsync([a]);
        await _vm.OpenFilesAsync([b]);
        Assert.Equal([b, a], Paths());

        var copy = _dir.File("copy.pdf");
        _vm.ActiveDocument = _vm.Documents[0];
        _dialogs.SaveAnswers.Enqueue(copy);
        await _vm.SaveAsCommand.ExecuteAsync(null);
        Assert.Equal([copy, b, a], Paths());
        Assert.Equal([copy, b, a], _settings.Load().RecentFiles);

        // The menu numbers the files and ends with "Clear recent files".
        Assert.Equal(["_1  copy.pdf", "_2  b.pdf", "_3  a.pdf", "-", "_Clear recent files"], _vm.RecentFileMenu.Select(m => m.Label));

        using var again = new MainWindowViewModel(FolioServices.CreateDefault() with { Settings = _settings }, _dialogs);
        Assert.Equal([copy, b, a], again.RecentFiles.Select(r => r.Path));
    }

    [AvaloniaFact]
    public async Task Start_screen_lists_recent_files_and_reopens_one()
    {
        var a = Sample("a.pdf");
        await _vm.OpenFilesAsync([a]);
        await _vm.CloseCommand.ExecuteAsync(null);
        await Settle();
        Assert.True(_window.FindControl<StackPanel>("RecentStartList")!.IsEffectivelyVisible);
        Assert.True(_window.FindControl<MenuItem>("RecentMenu")!.IsEnabled);

        await _vm.OpenRecentCommand.ExecuteAsync(a);
        Assert.Equal(a, _vm.ActiveDocument?.FilePath);
    }

    [AvaloniaFact]
    public async Task A_missing_file_is_dropped_with_a_message_and_the_list_can_be_cleared()
    {
        var a = Sample("a.pdf");
        var gone = Sample("gone.pdf");
        await _vm.OpenFilesAsync([gone]);
        await _vm.OpenFilesAsync([a]);
        await _vm.CloseCommand.ExecuteAsync(_vm.Documents[0]);
        File.Delete(gone);

        await _vm.OpenRecentCommand.ExecuteAsync(gone);
        Assert.Single(_dialogs.Messages, m => m.StartsWith("File not found"));
        Assert.Equal([a], Paths());

        _vm.ClearRecentCommand.Execute(null);
        Assert.Empty(_vm.RecentFiles);
        Assert.Empty(_vm.RecentFileMenu);
        Assert.False(_vm.HasRecentFiles);
        Assert.Empty(_settings.Load().RecentFiles);
    }
}
