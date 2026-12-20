using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace scienthub.Services;

public sealed record LatexResult(bool Ok, byte[]? Pdf, string Log);

public interface ILatexCompiler
{
    /// <summary>
    /// Compiles main.tex into main.pdf. The keys are paths relative to the project folder with '/' as separator
    /// ("main.tex", "figures/plot.png"); the dictionary must contain main.tex.
    /// </summary>
    Task<LatexResult> CompileAsync(IReadOnlyDictionary<string, byte[]> files, CancellationToken cancellationToken = default);
}

/// <summary>
/// Runs pdflatex (or whatever Latex:Command is) in a throw-away temp folder.
/// LaTeX is a programming language and the source is written by users, so the run is locked down:
/// no shell escape, reads and writes limited to the working folder, a time limit, and at most two compiles at once.
/// This is hardening, not a sandbox. For strong isolation run the app (or just the compiler) in a container.
///
/// When main.tex uses classic BibTeX (\bibliography{...}) the compiler also runs bibtex and one extra pdflatex pass,
/// otherwise every citation would stay "[?]".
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
                var target = TargetPath(dir, name);
                if (target is null)
                {
                    return new LatexResult(false, null, "The file name '" + name + "' cannot be used in a LaTeX project.");
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await File.WriteAllBytesAsync(target, data, cancellationToken);
            }

            var notes = new StringBuilder();
            var output = string.Empty;
            var passes = Math.Max(1, _options.Passes);
            var bibtexDone = false;

            for (var pass = 1; pass <= passes; pass++)
            {
                var run = await RunAsync(_options.Command, TexArguments(), dir, cancellationToken);
                output = run.Output;

                if (run.TimedOut)
                {
                    return new LatexResult(false, null, "Compilation took too long and was stopped.\n\n" + Tail(output));
                }
                if (run.ExitCode != 0)
                {
                    return new LatexResult(false, null, Tail(output));
                }

                // After the first pass main.aux lists the bibliography files. bibtex turns them into main.bbl,
                // and two more pdflatex runs are needed to number the citations.
                if (pass == 1 && !bibtexDone && UsesBibtex(dir))
                {
                    bibtexDone = true;
                    passes++;
                    await RunBibtexAsync(dir, notes, cancellationToken);
                }
            }

            var pdfPath = Path.Combine(dir, "main.pdf");
            if (!File.Exists(pdfPath))
            {
                return new LatexResult(false, null, "The compiler finished but produced no PDF.\n\n" + Tail(output));
            }

            var log = notes.Length == 0 ? Tail(output) : notes.ToString().TrimEnd() + "\n\n" + Tail(output);
            return new LatexResult(true, await File.ReadAllBytesAsync(pdfPath, cancellationToken), log);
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

    /// <summary>
    /// Where a project file goes inside the working folder, or null when the name would escape it.
    /// The storage layer already refuses such names; this is the second lock on the door.
    /// </summary>
    private static string? TargetPath(string root, string name)
    {
        // ':' covers "C:\x" on Windows and NTFS alternate data streams ("main.tex:stream").
        if (string.IsNullOrWhiteSpace(name) || name.Contains('\\') || name.Contains(':') || Path.IsPathRooted(name)) return null;

        var baseDir = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(baseDir, name.Replace('/', Path.DirectorySeparatorChar)));
        return full.StartsWith(baseDir, StringComparison.Ordinal) ? full : null;
    }

    private IEnumerable<string> TexArguments()
    {
        yield return "-interaction=nonstopmode";
        yield return "-halt-on-error";
        yield return "-file-line-error";
        yield return "-no-shell-escape";
        foreach (var extra in _options.ExtraArguments ?? Array.Empty<string>())
        {
            if (!string.IsNullOrWhiteSpace(extra)) yield return extra;
        }
        yield return "main.tex";
    }

    private static bool UsesBibtex(string dir)
    {
        var aux = Path.Combine(dir, "main.aux");
        return File.Exists(aux) && File.ReadAllText(aux).Contains("\\bibdata{", StringComparison.Ordinal);
    }

    /// <summary>
    /// A bibliography problem should not stop the PDF: the citations just stay "[?]". So whatever goes wrong here
    /// is written to the notes at the top of the compiler log instead of failing the compile.
    /// </summary>
    private async Task RunBibtexAsync(string dir, StringBuilder notes, CancellationToken cancellationToken)
    {
        try
        {
            var run = await RunAsync(_options.BibtexCommand, new[] { "main" }, dir, cancellationToken);
            if (run.TimedOut)
            {
                notes.AppendLine("bibtex took too long and was stopped, so citations may show as [?].");
            }
            else if (run.ExitCode > 1) // 0 = clean, 1 = warnings only
            {
                notes.AppendLine("bibtex reported problems, so citations may show as [?]:");
                notes.AppendLine(Tail(run.Output));
            }
        }
        catch (Win32Exception)
        {
            notes.AppendLine("Could not start '" + _options.BibtexCommand +
                             "', so citations show as [?]. Install BibTeX or set Latex:BibtexCommand.");
        }
    }

    private async Task<(int ExitCode, string Output, bool TimedOut)> RunAsync(
        string command, IEnumerable<string> arguments, string dir, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo
        {
            FileName = command,
            WorkingDirectory = dir,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);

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
