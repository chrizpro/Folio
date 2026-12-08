using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Folio.Creation;
using Folio.Documents;
using Folio.Pdf.Pdfium;
using Folio.Pdf.Signing;
using Folio.PdfTests;
using Folio.Services;
using Folio.ViewModels;
using Folio.Views;

namespace Folio.UITests;

public sealed class CreateAndSignTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeCertificates _certificates = new();
    private readonly MainWindowViewModel _vm;
    private readonly MainWindow _window;

    public CreateAndSignTests()
    {
        _vm = new MainWindowViewModel(FolioServices.CreateDefault() with { Certificates = _certificates }, _dialogs);
        _window = new MainWindow { DataContext = _vm, Width = 1360, Height = 880 };
        _window.Show();
    }

    public void Dispose()
    {
        _window.Close();
        _vm.Dispose();
        _dir.Dispose();
    }

    private async Task Settle(Func<bool>? done = null)
    {
        for (var i = 0; i < 300; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            _window.UpdateLayout();
            if (done is null ? i >= 5 : done()) return;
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

    private void AddCertificate(string name = "DOE.JANE.A.1234567890") =>
        _certificates.Available.Add(SystemCertificateStore.Describe(TestAssets.Certificate(name)));

    [AvaloniaFact]
    public async Task New_blank_document_is_untitled_until_saved_as()
    {
        _vm.SelectedPaper = PaperFormat.A4;
        _vm.SelectedOrientation = PageOrientation.Landscape;
        await _vm.NewBlankCommand.ExecuteAsync(null);
        await Settle();

        var doc = _vm.ActiveDocument!;
        Assert.True(doc.IsUntitled);
        Assert.True(doc.IsModified);
        Assert.Equal("Untitled 1.pdf", doc.FileName);
        Assert.Equal(new PageSize(842, 595), doc.Pages[0].DisplaySizePoints);
        Assert.Equal("Not saved yet", _vm.SaveStateText);
        var working = doc.WorkingPath;
        Assert.True(File.Exists(working));

        var target = _dir.File("fresh.pdf");
        _dialogs.SaveAnswers.Enqueue(target);
        await _vm.SaveCommand.ExecuteAsync(null);   // Save on an untitled document asks where
        await Settle();

        Assert.False(doc.IsUntitled);
        Assert.False(doc.IsModified);
        Assert.Equal(target, doc.FilePath);
        Assert.False(File.Exists(working));          // the working copy is cleaned up
        using var saved = new PdfiumEngine().Open(target);
        Assert.Equal("Untitled 1", saved.GetInfo().Title);
    }

    [AvaloniaFact]
    public async Task Closing_an_unsaved_new_document_asks_first()
    {
        await _vm.NewBlankCommand.ExecuteAsync(null);
        _dialogs.ConfirmAnswer = false;
        await _vm.CloseCommand.ExecuteAsync(null);
        Assert.Single(_vm.Documents);
        Assert.Contains(_dialogs.Messages, m => m.Contains("never been saved"));
    }

    [AvaloniaFact]
    public async Task Text_and_pictures_become_new_documents()
    {
        var md = _dir.File("notes.md");
        File.WriteAllText(md, "# Notes\n\n- one\n- two\n");
        _dialogs.OpenAnswers.Enqueue([md]);
        await _vm.CreateFromTextCommand.ExecuteAsync(null);
        Assert.Equal("notes.pdf", _vm.ActiveDocument!.FileName);
        Assert.Equal("notes", _vm.ActiveDocument.Title);

        _dialogs.OpenAnswers.Enqueue([TestAssets.Png(_dir.File("b.png"), 50, 20), TestAssets.Png(_dir.File("a.png"), 20, 50)]);
        await _vm.CreateFromImagesCommand.ExecuteAsync(null);
        var pictures = _vm.ActiveDocument!;
        Assert.Equal(2, pictures.Pages.Count);
        Assert.Equal(2, _vm.Documents.Count);
    }

    [AvaloniaFact]
    public async Task Inserted_pages_and_stamps_wait_for_save()
    {
        var doc = await OpenAsync("Alpha", "Beta");
        var original = doc.FilePath!;
        doc.GoToPage(0);
        await _vm.InsertBlankPageCommand.ExecuteAsync(null);
        await Settle();
        Assert.Equal(3, doc.Pages.Count);
        Assert.Equal(1, doc.CurrentPageIndex);
        Assert.True(doc.IsModified);
        Assert.Equal(original, doc.FilePath);
        using (var untouched = new PdfiumEngine().Open(original)) Assert.Equal(2, untouched.PageCount);

        await _vm.AddPageNumbersCommand.ExecuteAsync(null);
        _vm.WatermarkText = "CONFIDENTIAL";
        await _vm.AddWatermarkCommand.ExecuteAsync(null);
        await _vm.SaveCommand.ExecuteAsync(null);
        await Settle();

        Assert.False(doc.IsModified);
        using var saved = new PdfiumEngine().Open(original);
        Assert.Equal(3, saved.PageCount);
        Assert.Single(saved.Search("Page 3 of 3", true));
        Assert.Equal(3, saved.Search("CONFIDENTIAL", true).Count);
    }

    [AvaloniaFact]
    public async Task Editing_properties_marks_the_document_and_saves_them()
    {
        var doc = await OpenAsync("Alpha");
        doc.Title = "Quarterly memo";
        doc.Author = "J. Doe";
        Assert.True(doc.IsModified);
        doc.Title = "Test document";
        doc.Author = "Folio tests";
        Assert.False(doc.IsModified);

        doc.Title = "Quarterly memo";
        await _vm.SaveCommand.ExecuteAsync(null);
        using var saved = new PdfiumEngine().Open(doc.FilePath!);
        Assert.Equal("Quarterly memo", saved.GetInfo().Title);
    }

    [AvaloniaFact]
    public async Task Placing_a_signature_signs_a_copy_and_lists_it()
    {
        AddCertificate();
        var doc = await OpenAsync("Contract", "Signature page");
        _vm.IsSignTab = true;
        await Settle(() => _vm.SelectedCertificate is not null);
        Assert.Equal("DOE.JANE.A.1234567890", _vm.SelectedCertificate!.Name);

        await _vm.PlaceSignatureCommand.ExecuteAsync(null);
        Assert.True(_vm.IsPlacingSignature);

        var output = _dir.File("doc (signed).pdf");
        _dialogs.SaveAnswers.Enqueue(output);
        _vm.SignReason = "Approved";
        await _vm.SignAtAsync(doc.Pages[1], new PageRect(330, 650, 220, 70));
        await Settle(() => !doc.IsCheckingSignatures && doc.HasSignatures);

        Assert.False(_vm.IsPlacingSignature);
        Assert.Equal(output, doc.FilePath);
        Assert.False(doc.IsModified);
        Assert.True(_vm.IsSignaturesPanel);
        var signature = Assert.Single(doc.Signatures);
        Assert.Equal("DOE.JANE.A.1234567890", signature.Signer);
        Assert.Equal(SignatureStatus.ValidUntrusted, signature.Info.Status);
        Assert.Equal("Reason: Approved", signature.Reason);
        Assert.Null(doc.Pages[1].PlacementRect);
        Assert.Contains("not trusted", _vm.SignatureStatusText);
    }

    [AvaloniaFact]
    public async Task Editing_a_signed_document_warns_first()
    {
        AddCertificate();
        var doc = await OpenAsync("Contract");
        _dialogs.SaveAnswers.Enqueue(_dir.File("signed.pdf"));
        await _vm.SignInvisiblyCommand.ExecuteAsync(null);
        await Settle(() => doc.HasSignatures);

        _dialogs.ConfirmAnswer = false;
        await _vm.AddPageNumbersCommand.ExecuteAsync(null);
        Assert.Contains(_dialogs.Messages, m => m.StartsWith("Break the signatures?"));
        Assert.False(doc.IsModified);
    }

    [AvaloniaFact]
    public async Task Signing_without_a_certificate_explains_how_to_get_one()
    {
        await OpenAsync("Contract");
        await _vm.PlaceSignatureCommand.ExecuteAsync(null);
        Assert.False(_vm.IsPlacingSignature);
        Assert.Contains(_dialogs.Messages, m => m.StartsWith("No signing certificate") && m.Contains("CAC"));
    }

    [AvaloniaFact]
    public async Task Escape_cancels_placement()
    {
        AddCertificate();
        await OpenAsync("Contract");
        await _vm.PlaceSignatureCommand.ExecuteAsync(null);
        _vm.CancelPlacementCommand.Execute(null);
        Assert.False(_vm.IsPlacingSignature);
    }

    [AvaloniaTheory]
    [InlineData(100, 100, 300, 180, 100, 100, 200, 80)]   // a dragged box is kept
    [InlineData(300, 400, 302, 401, 192, 364, 216, 72)]   // a click gets a standard box centred on it
    [InlineData(600, 780, 601, 781, 396, 720, 216, 72)]   // ... kept on the page
    public void Placement_box(double x0, double y0, double x1, double y1, double x, double y, double w, double h) =>
        Assert.Equal(new PageRect(x, y, w, h), MainWindowViewModel.PlacementBox(new PageSize(612, 792), x0, y0, x1, y1));

    [AvaloniaFact]
    public async Task A_signature_field_can_be_added_saved_and_signed_later()
    {
        var doc = await OpenAsync("Contract", "Signature page");
        var path = doc.FilePath!;
        _vm.AddSignatureFieldCommand.Execute(null);
        Assert.True(_vm.IsPlacingSignature);
        Assert.True(_vm.IsPlacingField);

        _dialogs.PromptAnswers.Enqueue("Approving official");
        await _vm.SignAtAsync(doc.Pages[1], new PageRect(330, 650, 220, 70));
        await Settle(() => !doc.IsCheckingSignatures && doc.HasEmptySignatureFields);
        Assert.False(_vm.IsPlacingSignature);
        Assert.True(doc.IsModified);
        Assert.False(doc.HasSignatures);
        var field = Assert.Single(doc.EmptySignatureFields);
        Assert.Equal("Approving official", field.Title);
        Assert.Equal(1, field.Position);
        Assert.Equal(1, doc.CurrentPageIndex);

        await _vm.SaveCommand.ExecuteAsync(null);
        await Settle(() => !doc.IsCheckingSignatures && doc.HasEmptySignatureFields);
        Assert.False(doc.IsModified);
        Assert.Single(new PdfSharpSignatureFields().FindEmpty(path));

        // Later: sign into it.
        AddCertificate();
        await _vm.RefreshCertificatesCommand.ExecuteAsync(null);
        var output = _dir.File("doc (signed).pdf");
        _dialogs.SaveAnswers.Enqueue(output);
        await _vm.SignFieldCommand.ExecuteAsync(doc.EmptySignatureFields[0]);
        await Settle(() => !doc.IsCheckingSignatures && doc.HasSignatures);
        Assert.Equal(output, doc.FilePath);
        Assert.Equal(SignatureStatus.ValidUntrusted, Assert.Single(doc.Signatures).Info.Status);
        Assert.False(doc.HasEmptySignatureFields);
    }
}
