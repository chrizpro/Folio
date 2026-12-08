using System.Diagnostics;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Assistant;
using Folio.Services;
using Folio.Settings;

namespace Folio.ViewModels;

/// <summary>A theme swatch in the settings flyout.</summary>
public sealed record AccentSwatch(string Name, string Hex)
{
    public IBrush Brush { get; } = new SolidColorBrush(Color.Parse(Hex));
}

/// <summary>Folio's handful of settings, edited in the title bar's settings flyout and saved as they change.</summary>
public sealed partial class MainWindowViewModel
{
    private FolioSettings _settings = new();
    private bool _loadingSettings;

    public IReadOnlyList<AccentSwatch> AccentSwatches { get; } =
        FolioSettings.AccentPresets.Select(p => new AccentSwatch(p.Name, p.Hex)).ToList();

    /// <summary>The accent as typed (#RRGGBB); applied when it's a valid colour.</summary>
    [ObservableProperty] private string _accentColor = FolioSettings.DefaultAccent;

    /// <summary>Dark, Light or System.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDarkTheme), nameof(IsLightTheme), nameof(IsSystemTheme))]
    private string _appTheme = ThemeModes.Dark;

    public bool IsDarkTheme => AppTheme == ThemeModes.Dark;
    public bool IsLightTheme => AppTheme == ThemeModes.Light;
    public bool IsSystemTheme => AppTheme == ThemeModes.System;

    [ObservableProperty] private string _codexPath = "";
    [ObservableProperty] private string _assistantModel = "";
    [ObservableProperty] private bool _codexUseUserConfig;
    [ObservableProperty] private string _codexStatus = "";
    [ObservableProperty] private bool _isTestingCodex;

    public FolioSettings CurrentSettings => _settings;

    /// <summary>Where Codex was found, for the settings flyout.</summary>
    public string CodexFoundText => _services.Assistant is CodexCliAssistant codex
        ? codex.ResolveExecutable() is { } exe ? $"Using {exe}" : "Codex CLI not found — install it, or point to codex.exe above."
        : $"Assistant: {_services.Assistant.Name}";

    private void LoadSettings()
    {
        _settings = _services.Settings?.Load() ?? new FolioSettings();
        _loadingSettings = true;
        AccentColor = _settings.AccentColor;
        AppTheme = ThemeModes.Normalize(_settings.Theme);
        CodexPath = _settings.CodexPath;
        AssistantModel = _settings.CodexModel;
        CodexUseUserConfig = _settings.CodexUseUserConfig;
        LoadSpeechSettings(_settings);
        _loadingSettings = false;
        ApplyCodexSettings();
        ThemeService.ApplyAccent(_settings.AccentColor);
        ThemeService.ApplyTheme(AppTheme);
    }

    [RelayCommand]
    private void SetTheme(string? mode) => AppTheme = ThemeModes.Normalize(mode);

    partial void OnAppThemeChanged(string value)
    {
        if (_loadingSettings) return;
        ThemeService.ApplyTheme(value);
        UpdateSettings(s => s with { Theme = value });
    }

    private void UpdateSettings(Func<FolioSettings, FolioSettings> change)
    {
        _settings = change(_settings);
        if (!_loadingSettings) _services.Settings?.Save(_settings);
    }

    partial void OnAccentColorChanged(string value)
    {
        if (_loadingSettings || AccentColors.Normalize(value) is not { } hex) return;
        ThemeService.ApplyAccent(hex);
        UpdateSettings(s => s with { AccentColor = hex });
    }

    [RelayCommand]
    private void SetAccent(string? hex)
    {
        if (AccentColors.Normalize(hex) is { } h) AccentColor = h;
    }

    partial void OnCodexPathChanged(string value)
    {
        ApplyCodexSettings();
        UpdateSettings(s => s with { CodexPath = value.Trim().Trim('"') });
    }

    partial void OnAssistantModelChanged(string value)
    {
        ApplyCodexSettings();
        UpdateSettings(s => s with { CodexModel = value.Trim() });
    }

    partial void OnCodexUseUserConfigChanged(bool value)
    {
        ApplyCodexSettings();
        UpdateSettings(s => s with { CodexUseUserConfig = value });
    }

    private void ApplyCodexSettings()
    {
        if (_services.Assistant is CodexCliAssistant codex)
        {
            codex.ExecutablePath = string.IsNullOrWhiteSpace(CodexPath) ? null : CodexPath.Trim().Trim('"');
            codex.Model = string.IsNullOrWhiteSpace(AssistantModel) ? null : AssistantModel.Trim();
            codex.UseUserConfig = CodexUseUserConfig;
        }
        OnPropertyChanged(nameof(CodexFoundText));
    }

    /// <summary>Opens a console running "codex login" so the user can sign in with their ChatGPT account or API key.</summary>
    [RelayCommand]
    private async Task SignInToCodexAsync()
    {
        if (_services.Assistant is not CodexCliAssistant codex || codex.ResolveExecutable() is not { } exe)
        {
            await _dialogs.ShowMessageAsync("Codex CLI not found",
                "Install the Codex CLI (https://developers.openai.com/codex/cli), or set the path to codex.exe in settings, then try again.");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(exe, "login") { UseShellExecute = true });
            CodexStatus = "Finish signing in in the window that opened, then press Test.";
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            CodexStatus = $"Couldn't start Codex: {e.Message}";
        }
    }

    /// <summary>Sends a one-word question to check that Codex is installed, signed in and the model works.</summary>
    [RelayCommand]
    private async Task TestCodexAsync()
    {
        if (IsTestingCodex) return;
        IsTestingCodex = true;
        CodexStatus = "Testing…";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var reply = await _services.Assistant.AskAsync("Reply with exactly the word OK and nothing else.", null, cts.Token);
            CodexStatus = reply.Contains("OK", StringComparison.OrdinalIgnoreCase)
                ? "✓ Codex is working."
                : $"Codex answered, but oddly: {reply.Trim()[..Math.Min(80, reply.Trim().Length)]}";
        }
        catch (AssistantException e)
        {
            CodexStatus = "✗ " + e.Message;
        }
        catch (OperationCanceledException)
        {
            CodexStatus = "✗ Codex didn't answer within 2 minutes.";
        }
        finally
        {
            IsTestingCodex = false;
        }
    }
}
