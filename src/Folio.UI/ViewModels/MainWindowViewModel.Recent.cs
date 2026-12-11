using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Folio.Settings;

namespace Folio.ViewModels;

/// <summary>
/// An entry in File → Open recent and on the start screen. A null <see cref="Path"/> is the menu's
/// "Clear recent files" item; "-" as <see cref="Label"/> is a menu separator.
/// </summary>
public sealed record RecentFileItem(string Label, string? Path, ICommand Command)
{
    public string FileName => Path is null ? Label : System.IO.Path.GetFileName(Path);
    public string Folder => Path is null ? "" : System.IO.Path.GetDirectoryName(Path) ?? "";
    public string? ToolTip => Path;
}

/// <summary>Remembers files as they are opened and saved, and reopens them from the list.</summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>Recent files, newest first.</summary>
    public ObservableCollection<RecentFileItem> RecentFiles { get; } = [];

    /// <summary>The File → Open recent submenu: the files (numbered), a separator, then "Clear recent files".</summary>
    public ObservableCollection<RecentFileItem> RecentFileMenu { get; } = [];

    public bool HasRecentFiles => RecentFiles.Count > 0;

    /// <summary>Puts <paramref name="path"/> at the top of the list and saves it.</summary>
    public void RememberRecent(string path)
    {
        if (_settings.RecentFiles.Count > 0 && string.Equals(_settings.RecentFiles[0], Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            return;
        UpdateSettings(s => s with { RecentFiles = Settings.RecentFiles.Add(s.RecentFiles, path) });
        RefreshRecentFiles();
    }

    [RelayCommand]
    private async Task OpenRecentAsync(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        if (!File.Exists(path))
        {
            UpdateSettings(s => s with { RecentFiles = Settings.RecentFiles.Remove(s.RecentFiles, path) });
            RefreshRecentFiles();
            await _dialogs.ShowMessageAsync("File not found",
                $"\"{path}\" has been moved or deleted, so it was taken off the recent files list.");
            return;
        }
        await OpenFilesAsync([path]);
    }

    [RelayCommand]
    private void ClearRecent()
    {
        UpdateSettings(s => s with { RecentFiles = [] });
        RefreshRecentFiles();
    }

    private void RefreshRecentFiles()
    {
        RecentFiles.Clear();
        RecentFileMenu.Clear();
        var paths = Settings.RecentFiles.Clean(_settings.RecentFiles);
        for (var i = 0; i < paths.Count; i++)
        {
            var name = Path.GetFileName(paths[i]).Replace("_", "__");
            RecentFiles.Add(new RecentFileItem(name, paths[i], OpenRecentCommand));
            RecentFileMenu.Add(new RecentFileItem(i < 9 ? $"_{i + 1}  {name}" : $"1_0  {name}", paths[i], OpenRecentCommand));
        }
        if (paths.Count > 0)
        {
            RecentFileMenu.Add(new RecentFileItem("-", null, ClearRecentCommand));
            RecentFileMenu.Add(new RecentFileItem("_Clear recent files", null, ClearRecentCommand));
        }
        OnPropertyChanged(nameof(HasRecentFiles));
    }

    /// <summary>Remembers a document's file now and whenever it changes (Save as, signing into a new copy).</summary>
    private void TrackRecent(DocumentViewModel document)
    {
        if (document.FilePath is { } path) RememberRecent(path);
        document.PropertyChanged += OnDocumentFilePathChanged;
    }

    private void OnDocumentFilePathChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DocumentViewModel.FilePath) && sender is DocumentViewModel { FilePath: { } path })
            RememberRecent(path);
    }
}
