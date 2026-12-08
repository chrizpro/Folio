using System.Diagnostics;
using System.Text;
using Folio.Assistant;

namespace Folio.Services;

/// <summary>
/// Asks OpenAI's Codex CLI (<c>codex exec</c>), using whatever account Codex is signed in with. Each question runs
/// a fresh, ephemeral Codex session in an empty scratch folder; the document text travels in the prompt, so Codex
/// needs no file or shell access. The user's Codex config is skipped by default so a model or MCP server set up for
/// coding can't get in the way; set <see cref="UseUserConfig"/> to use it.
/// </summary>
public sealed class CodexCliAssistant : IAssistantBackend
{
    public string Name => "Codex CLI";

    /// <summary>A model name for <c>-m</c>, or null/empty for Codex's default.</summary>
    public string? Model { get; set; }

    public bool UseUserConfig { get; set; }

    /// <summary>A specific codex executable; null/empty finds one.</summary>
    public string? ExecutablePath { get; set; }

    /// <summary>The executable that will run: <see cref="ExecutablePath"/> if it exists, else a found one.</summary>
    public string? ResolveExecutable() =>
        !string.IsNullOrWhiteSpace(ExecutablePath) && File.Exists(ExecutablePath.Trim('"')) ? ExecutablePath.Trim('"') : FindExecutable();

    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(4);

    /// <summary>codex.exe on PATH, or where the Windows installer puts it; null if not found.</summary>
    public static string? FindExecutable()
    {
        var names = OperatingSystem.IsWindows() ? new[] { "codex.exe", "codex.cmd" } : ["codex"];
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in names)
            {
                try
                {
                    var candidate = Path.Combine(dir.Trim('"'), name);
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException)
                {
                }
            }
        }
        if (OperatingSystem.IsWindows())
        {
            var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "OpenAI", "Codex", "bin", "codex.exe");
            if (File.Exists(local)) return local;
        }
        return null;
    }

    internal IReadOnlyList<string> Arguments(string workingDirectory)
    {
        var args = new List<string> { "exec", "--skip-git-repo-check", "--ephemeral", "--sandbox", "read-only", "--json", "--color", "never" };
        if (!UseUserConfig) args.Add("--ignore-user-config");
        if (!string.IsNullOrWhiteSpace(Model)) { args.Add("-m"); args.Add(Model.Trim()); }
        args.Add("-C");
        args.Add(workingDirectory);
        args.Add("-"); // the prompt comes on stdin
        return args;
    }

    public async Task<string> AskAsync(string prompt, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        var exe = ResolveExecutable() ?? throw new AssistantException(
            "Codex CLI isn't installed (or isn't on PATH). Install it from https://developers.openai.com/codex/cli, run \"codex login\" once, then try again.");

        var scratch = Path.Combine(Path.GetTempPath(), "Folio", "assistant");
        Directory.CreateDirectory(scratch);

        var start = new ProcessStartInfo(exe)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = scratch,
        };
        foreach (var a in Arguments(scratch)) start.ArgumentList.Add(a);

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new AssistantException($"Couldn't start Codex: {e.Message}", e);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        await using var kill = timeout.Token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        });

        var stderr = new StringBuilder();
        var stderrTask = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync() is { } line)
                if (stderr.Length < 8000) stderr.AppendLine(line);
        }, CancellationToken.None);

        try
        {
            await process.StandardInput.WriteAsync(prompt);
            await process.StandardInput.FlushAsync();
        }
        catch (IOException)
        {
            // Codex exited early; its output says why.
        }
        finally
        {
            process.StandardInput.Close();
        }

        string? last = null;
        string? error = null;
        while (await process.StandardOutput.ReadLineAsync() is { } line)
        {
            var (kind, text) = CodexEvents.Read(line);
            switch (kind)
            {
                case CodexEvents.Kind.Message:
                    if (last is not null) progress?.Report(last);
                    last = text;
                    break;
                case CodexEvents.Kind.Error:
                    error ??= text;
                    break;
            }
        }
        await process.WaitForExitAsync(CancellationToken.None);
        await stderrTask;

        if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException(cancellationToken);
        if (timeout.IsCancellationRequested) throw new AssistantException($"Codex didn't answer within {Timeout.TotalMinutes:0} minutes.");
        if (error is not null) throw new AssistantException(Explain(error));
        if (last is null)
        {
            var detail = stderr.ToString().Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0 && !l.Contains("rmcp::")) ?? "";
            throw new AssistantException(
                $"Codex finished without answering (exit code {process.ExitCode}). " +
                (detail.Contains("login", StringComparison.OrdinalIgnoreCase) || detail.Contains("auth", StringComparison.OrdinalIgnoreCase)
                    ? "Run \"codex login\" in a terminal, then try again."
                    : detail));
        }
        return last;
    }

    private static string Explain(string error)
    {
        if (error.Contains("not supported", StringComparison.OrdinalIgnoreCase) && error.Contains("model", StringComparison.OrdinalIgnoreCase))
            return error + " Pick another model in the assistant's settings, or leave it blank for Codex's default.";
        if (error.Contains("401") || error.Contains("unauthorized", StringComparison.OrdinalIgnoreCase) || error.Contains("login", StringComparison.OrdinalIgnoreCase))
            return error + " Run \"codex login\" in a terminal, then try again.";
        return error;
    }
}
