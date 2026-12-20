using System.Text;

namespace scienthub.Services;

/// <summary>A starting point offered on the "new project" page.</summary>
/// <param name="Key">What the page sends back (article, report, minimal).</param>
/// <param name="FiguresFolder">Create an empty figures/ folder next to main.tex, ready for pictures.</param>
/// <param name="Build">(title, author) -> the contents of main.tex.</param>
public sealed record ProjectTemplate(string Key, string Title, string Blurb, bool FiguresFolder, Func<string, string, string> Build);

/// <summary>
/// The LaTeX starters. They only use packages every TeX distribution ships and no BibTeX, because the
/// compiler runs plain pdflatex: a fresh project must compile on the first press of "compile".
/// </summary>
public static class ProjectTemplates
{
    public static readonly IReadOnlyList<ProjectTemplate> All = new[]
    {
        new ProjectTemplate("article", "Research article",
            "Abstract, introduction, methods, results, discussion and a reference list.",
            FiguresFolder: true, Build: Article),

        new ProjectTemplate("report", "Report",
            "Title page, table of contents and chapters. For longer work such as a thesis or lab report.",
            FiguresFolder: true, Build: Report),

        new ProjectTemplate("minimal", "Blank page",
            "Just a title and an empty body. Start from nothing.",
            FiguresFolder: false, Build: Minimal)
    };

    /// <summary>The template with this key, or the first one (the research article) when the key is missing or unknown.</summary>
    public static ProjectTemplate Find(string? key) =>
        All.FirstOrDefault(t => t.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) ?? All[0];

    public static string EscapeLatex(string text)
    {
        var sb = new StringBuilder();
        foreach (var c in text)
        {
            switch (c)
            {
                case '\\': sb.Append(@"\textbackslash{}"); break;
                case '~': sb.Append(@"\textasciitilde{}"); break;
                case '^': sb.Append(@"\textasciicircum{}"); break;
                case '&': case '%': case '$': case '#': case '_': case '{': case '}':
                    sb.Append('\\').Append(c);
                    break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    private static string Header(string documentClass, string title, string author) =>
        "\\documentclass[11pt]{" + documentClass + "}\n" +
        "\\usepackage[utf8]{inputenc}\n" +
        "\\usepackage[T1]{fontenc}\n" +
        "\\usepackage{amsmath, amssymb, graphicx}\n\n" +
        "\\title{" + EscapeLatex(title) + "}\n" +
        "\\author{" + EscapeLatex(author) + "}\n" +
        "\\date{\\today}\n\n";

    private const string FigureHint =
        "% To add a picture: upload it into the figures folder (online folder panel), then use\n" +
        "% \\begin{figure}[h]\n" +
        "%   \\centering\n" +
        "%   \\includegraphics[width=0.8\\linewidth]{figures/your-image.png}\n" +
        "%   \\caption{What the picture shows.}\n" +
        "% \\end{figure}\n";

    private static string Article(string title, string author) =>
        Header("article", title, author) +
        "\\begin{document}\n" +
        "\\maketitle\n\n" +
        "\\begin{abstract}\n" +
        "A short summary of the work: the question, the method and the main result.\n" +
        "\\end{abstract}\n\n" +
        "\\section{Introduction}\n" +
        "Say what the problem is and why it matters.\n\n" +
        "\\section{Methods}\n" +
        "Describe what you did, so that someone else could repeat it.\n\n" +
        "\\section{Results}\n" +
        "Present what you found.\n\n" +
        FigureHint + "\n" +
        "\\section{Discussion}\n" +
        "What do the results mean, and what are their limits?\n\n" +
        "\\begin{thebibliography}{9}\n" +
        "\\bibitem{example} A.~Author, \\emph{Title of the work}, Journal, 2024.\n" +
        "\\end{thebibliography}\n\n" +
        "\\end{document}\n";

    private static string Report(string title, string author) =>
        Header("report", title, author) +
        "\\begin{document}\n" +
        "\\maketitle\n" +
        "\\tableofcontents\n\n" +
        "\\chapter{Introduction}\n" +
        "Say what the work is about.\n\n" +
        "\\chapter{Background}\n" +
        "What the reader needs to know first.\n\n" +
        "\\chapter{Work and results}\n" +
        "\\section{What was done}\n" +
        "Describe the work.\n\n" +
        "\\section{What was found}\n" +
        "Present the results.\n\n" +
        FigureHint + "\n" +
        "\\chapter{Conclusion}\n" +
        "Sum up and point to what comes next.\n\n" +
        "\\end{document}\n";

    private static string Minimal(string title, string author) =>
        Header("article", title, author) +
        "\\begin{document}\n" +
        "\\maketitle\n\n" +
        "Start writing here.\n\n" +
        "\\end{document}\n";
}
