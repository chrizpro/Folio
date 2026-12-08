using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Folio.PdfTests;
using Folio.Services;
using Folio.ViewModels;
using Folio.Views;

namespace Folio.UITests;

/// <summary>The typed zoom, the any-angle page turn and moving pages in the viewer.</summary>
public sealed class PageToolsTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly MainWindowViewModel _vm;
    private readonly MainWindow _window;

    public PageToolsTests()
    {
        _vm = new MainWindowViewModel(FolioServices.CreateDefault(), _dialogs);
        _window = new MainWindow { DataContext = _vm, Width = 1360, Height = 880 };
        _window.Show();
    }

    public void Dispose()
    {
        _window.Close();
        _vm.Dispose();
        _dir.Dispose();
    }

    private async Task Settle(Func<bool>? done = null, int minimum = 5)
    {
        for (var i = 0; i < 300; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            _window.UpdateLayout();
            if (i >= minimum && (done is null || done())) return;
            await Task.Delay(10);
        }
        Assert.Fail("Timed out waiting for the UI.");
    }

    private async Task<DocumentViewModel> OpenAsync(params string[] pages)
    {
        await _vm.OpenFilesAsync([MiniPdf.Write(_dir.File("doc.pdf"), pages)]);
        await Settle();
        return _vm.ActiveDocument!;
    }

    [AvaloniaTheory]
    [InlineData("150", 1.5)]
    [InlineData("150%", 1.5)]
    [InlineData("2.5x", 2.5)]
    [InlineData(" 75 % ", 0.75)]
    [InlineData("5000", 8.0)]
    public async Task Typed_zoom_applies(string typed, double expected)
    {
        var d = await OpenAsync("One");
        _vm.ZoomEntry = typed;
        _vm.ApplyZoomEntryCommand.Execute(null);
        Assert.Equal(expected, d.Zoom, 3);
        Assert.Equal(_vm.ZoomText, _vm.ZoomEntry);
    }

    [AvaloniaFact]
    public async Task Typed_zoom_rejects_nonsense_and_keeps_the_zoom()
    {
        var d = await OpenAsync("One");
        var before = d.Zoom;
        _vm.ZoomEntry = "huge";
        _vm.ApplyZoomEntryCommand.Execute(null);
        Assert.Equal(before, d.Zoom);
        Assert.Contains("150", _vm.StatusMessage);
        Assert.Equal(_vm.ZoomText, _vm.ZoomEntry);
    }

    [AvaloniaFact]
    public async Task Zoom_box_follows_other_zoom_changes()
    {
        var d = await OpenAsync("One");
        d.SetZoom(2.0);
        Assert.Equal("200%", _vm.ZoomEntry);
    }

    [AvaloniaFact]
    public async Task A_quarter_angle_turns_only_the_current_page_losslessly()
    {
        var d = await OpenAsync("One", "Two", "Three");
        d.SetSelection([d.Pages[0], d.Pages[2]]);
        d.GoToPage(1);
        _vm.PageAngle = "-90";
        await _vm.RotateCurrentPageCommand.ExecuteAsync(null);
        Assert.Equal([0, 3, 0], d.Pages.Select(p => p.QuarterTurns));
        Assert.True(d.IsModified);
        Assert.Contains("page 2", _vm.StatusMessage);
    }

    [AvaloniaFact]
    public async Task An_odd_angle_redraws_just_that_page_in_the_working_copy()
    {
        var d = await OpenAsync("One", "Two", "Three");
        var original = File.ReadAllBytes(d.FilePath!);
        d.GoToPage(1);
        _vm.PageAngle = "30";
        await _vm.RotateCurrentPageCommand.ExecuteAsync(null);
        await Settle(() => !_vm.IsBusy);
        d = _vm.ActiveDocument!;
        Assert.Equal(3, d.Pages.Count);
        Assert.Equal(1, d.CurrentPageIndex);
        Assert.True(d.IsModified);
        Assert.NotEqual(d.FilePath, d.WorkingPath);
        Assert.Equal(original, File.ReadAllBytes(d.FilePath!)); // nothing touches the file until Save
        Assert.Contains("30°", _vm.StatusMessage);
    }

    [AvaloniaTheory]
    [InlineData("abc")]
    [InlineData("400")]
    [InlineData("-361")]
    public async Task Bad_angles_are_refused(string typed)
    {
        var d = await OpenAsync("One");
        _vm.PageAngle = typed;
        await _vm.RotateCurrentPageCommand.ExecuteAsync(null);
        Assert.Equal(0, d.Pages[0].QuarterTurns);
        Assert.False(d.IsModified);
        Assert.Contains(_dialogs.Messages, m => m.StartsWith("Enter an angle"));
    }

    [AvaloniaFact]
    public async Task Moving_a_page_reorders_the_viewer_and_follows_the_page()
    {
        var d = await OpenAsync("One", "Two", "Three", "Four", "Five");
        d.SetZoom(3.5);
        await Settle();
        d.GoToPage(0);
        await Settle();
        _vm.MoveDownCommand.Execute(null);
        var scroller = _window.FindControl<ScrollViewer>("PageScroller")!;
        // The glide ends on the moved page's new place.
        await Settle(() => Math.Abs(scroller.Offset.Y - d.ScrollOffsetY) < 1, minimum: 10);
        Assert.Equal([1, 0, 2, 3, 4], d.Pages.Select(p => p.SourceIndex));
        Assert.Equal(1, d.CurrentPageIndex);
        Assert.True(scroller.Offset.Y > 1000, $"offset {scroller.Offset.Y}");
    }
}
