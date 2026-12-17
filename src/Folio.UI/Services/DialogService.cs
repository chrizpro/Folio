using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Folio.Printing;
using Folio.ViewModels;
using Folio.Views;

namespace Folio.Services;

/// <summary>File pickers and simple message boxes, behind an interface so view models stay testable.</summary>
public enum FileKind
{
    Pdf,
    Image,
    Text,
    Certificate,
}

public interface IDialogService
{
    Task<IReadOnlyList<string>> PickFilesAsync(string title, FileKind kind, bool allowMultiple);

    Task<IReadOnlyList<string>> PickPdfFilesAsync(string title, bool allowMultiple) => PickFilesAsync(title, FileKind.Pdf, allowMultiple);
    Task<string?> PickSaveFileAsync(string title, string suggestedName);
    Task<string?> PickFolderAsync(string title);
    Task ShowMessageAsync(string title, string message);
    Task<bool> ConfirmAsync(string title, string message, string confirmText);

    /// <summary>Asks for one line of text (masked when <paramref name="isPassword"/>); null when cancelled.</summary>
    Task<string?> PromptAsync(string title, string message, string initial = "", bool isPassword = false);

    /// <summary>Shows the Print dialog and returns the chosen options, or null when cancelled.</summary>
    Task<PrintOptions?> ShowPrintDialogAsync(PrintDialogContext context);
}

public sealed class DialogService(Func<TopLevel?> topLevel) : IDialogService
{
    private static readonly FilePickerFileType PdfType = new("PDF documents")
    {
        Patterns = ["*.pdf"],
        MimeTypes = ["application/pdf"],
        AppleUniformTypeIdentifiers = ["com.adobe.pdf"],
    };

    private static readonly FilePickerFileType ImageType = new("Pictures")
    {
        Patterns = ["*.jpg", "*.jpeg", "*.png", "*.bmp", "*.gif", "*.tif", "*.tiff"],
        MimeTypes = ["image/jpeg", "image/png", "image/bmp", "image/gif", "image/tiff"],
        AppleUniformTypeIdentifiers = ["public.image"],
    };

    private static readonly FilePickerFileType TextType = new("Text and Markdown")
    {
        Patterns = ["*.txt", "*.md", "*.markdown", "*.log", "*.csv"],
        MimeTypes = ["text/plain", "text/markdown"],
        AppleUniformTypeIdentifiers = ["public.plain-text"],
    };

    private static readonly FilePickerFileType CertificateType = new("Certificate files")
    {
        Patterns = ["*.pfx", "*.p12"],
        MimeTypes = ["application/x-pkcs12"],
        AppleUniformTypeIdentifiers = ["com.rsa.pkcs-12"],
    };

    public async Task<IReadOnlyList<string>> PickFilesAsync(string title, FileKind kind, bool allowMultiple)
    {
        if (topLevel()?.StorageProvider is not { } storage) return [];
        var type = kind switch
        {
            FileKind.Image => ImageType,
            FileKind.Text => TextType,
            FileKind.Certificate => CertificateType,
            _ => PdfType,
        };
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = allowMultiple,
            FileTypeFilter = [type, FilePickerFileTypes.All],
        });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }

    public async Task<string?> PickSaveFileAsync(string title, string suggestedName)
    {
        if (topLevel()?.StorageProvider is not { } storage) return null;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = "pdf",
            FileTypeChoices = [PdfType],
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> PickFolderAsync(string title)
    {
        if (topLevel()?.StorageProvider is not { } storage) return null;
        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    public async Task ShowMessageAsync(string title, string message) => await ShowAsync(title, message, null, "OK");

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText) =>
        await ShowAsync(title, message, confirmText, "Cancel");

    public async Task<string?> PromptAsync(string title, string message, string initial = "", bool isPassword = false)
    {
        if (topLevel() is not Window owner) return null;
        var dialog = NewDialog(title);
        var box = new TextBox { Text = initial, PasswordChar = isPassword ? '•' : default, RevealPassword = false };
        var ok = new Button { Content = "OK", IsDefault = true, Classes = { "primary" } };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        string? result = null;
        ok.Click += (_, _) =>
        {
            result = box.Text ?? "";
            dialog.Close();
        };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(20),
            Spacing = 14,
            Children =
            {
                new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                box,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { ok, cancel },
                },
            },
        };
        dialog.Opened += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        await dialog.ShowDialog(owner);
        return result;
    }

    public async Task<PrintOptions?> ShowPrintDialogAsync(PrintDialogContext context)
    {
        if (topLevel() is not Window owner) return null;
        var dialog = new PrintDialog(new PrintDialogViewModel(context));
        return await dialog.ShowDialog<PrintOptions?>(owner);
    }

    private static Window NewDialog(string title) => new()
    {
        Title = title,
        Width = 440,
        SizeToContent = SizeToContent.Height,
        CanResize = false,
        ShowInTaskbar = false,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
    };

    private async Task<bool> ShowAsync(string title, string message, string? confirmText, string dismissText)
    {
        if (topLevel() is not Window owner) return false;

        var dialog = NewDialog(title);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var dismiss = new Button { Content = dismissText, IsCancel = true, IsDefault = confirmText is null };
        dismiss.Click += (_, _) => dialog.Close(false);
        if (confirmText is not null)
        {
            var confirm = new Button { Content = confirmText, IsDefault = true, Classes = { "primary" } };
            confirm.Click += (_, _) => dialog.Close(true);
            buttons.Children.Add(confirm);
        }
        buttons.Children.Add(dismiss);

        dialog.Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(20),
            Spacing = 18,
            Children =
            {
                new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                buttons,
            },
        };
        return await dialog.ShowDialog<bool>(owner);
    }
}
