using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace scienthub.Services;

public sealed record LatexResult(bool Ok, byte[]? Pdf, string Log);

public interface ILatexCompiler
{
    /// <summary>Compiles main.tex from the given files (name -> bytes; must contain main.tex) into main.pdf.</summary>
    Task<LatexResult> CompileAsync(IReadOnlyDictionary<string, byte[]> files, CancellationToken cancellationToken = default);
}

/// <summary>
/// Runs pdflatex (or whatever Latex:Command is) in a throw-away temp folder.
/// LaTeX is a programming language and the source is written by users, so the run is locked down:
/// no shell escape, reads and writes limited to the working folder, a time limit, and at most two compiles at once.
/// This is hardening, not a sandbox. For strong isolation run the app (or just the compiler) in a container.
/// </summary>
public sealed class LatexCompiler : ILatexCompiler
{
    private static readonly SemaphoreSlim Gate = new(2, 2);
    private const int LogChars = 4000;

    private readonly LatexOptions _options;

    public LatexCompiler(LatexOptions options)
    {
        _options = options;
    }

    public async Task<LatexResult> CompileAsync(IReadOnlyDictionary<string, byte[]> files, CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken);
        var dir = Path.Combine(Path.GetTempPath(), "scienthub-latex", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            foreach (var (name, data) in files)
            {
                await File.WriteAllBytesAsync(Path.Combine(dir, name), data, cancellationToken);
            }

            var output = string.Empty;
            for (var pass = 1; pass <= Math.Max(1, _options.Passes); pass++)
            {
                var run = await RunAsync(dir, cancellationToken);
                output = run.Output;

                if (run.TimedOut)
                {
                    return new LatexResult(false, null, "Compilation took too long and was stopped.\n\n" + Tail(output));
                }
                if (run.ExitCode != 0)
                {
                    return new LatexResult(false, null, Tail(output));
                }
            }

            var pdfPath = Path.Combine(dir, "main.pdf");
            if (!File.Exists(pdfPath))
            {
                return new LatexResult(false, null, "The compiler finished but produced no PDF.\n\n" + Tail(output));
            }

            return new LatexResult(true, await File.ReadAllBytesAsync(pdfPath, cancellationToken), Tail(output));
        }
        catch (Win32Exception ex)
        {
            return new LatexResult(false, null,
                "Could not start '" + _options.Command + "': " + ex.Message +
                "\nInstall LaTeX (MiKTeX or TeX Live) on the machine that runs scienthub and make sure it is on the PATH.");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* temp folder, the OS will get it eventually */ }
            Gate.Release();
        }
    }

    private async Task<(int ExitCode, string Output, bool TimedOut)> RunAsync(string dir, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo
        {
            FileName = _options.Command,
            WorkingDirectory = dir,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        info.ArgumentList.Add("-interaction=nonstopmode");
        info.ArgumentList.Add("-halt-on-error");
        info.ArgumentList.Add("-file-line-error");
        info.ArgumentList.Add("-no-shell-escape");
        info.ArgumentList.Add("main.tex");

        // kpathsea (TeX Live) reads these from the environment: "p" = paranoid, only files under the
        // working folder may be opened or written. Without it \input{C:/secrets.txt} would work.
        info.Environment["openin_any"] = "p";
        info.Environment["openout_any"] = "p";
        info.Environment["shell_escape"] = "f";

        using var process = new Process { StartInfo = info };
        process.Start();
        process.StandardInput.Close(); // never wait for the keyboard

        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, _options.TimeoutSeconds)));

        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }

            if (cancellationToken.IsCancellationRequested) throw; // the visitor left

            return (-1, await stdout + await stderr, true);
        }

        return (process.ExitCode, await stdout + await stderr, false);
    }

    private static string Tail(string text)
    {
        text = text.Replace("\r\n", "\n").Trim();
        return text.Length <= LogChars ? text : "\u2026" + text[^LogChars..];
    }
}
