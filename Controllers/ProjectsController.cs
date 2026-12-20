using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using scienthub.Models;
using scienthub.Services;

namespace scienthub.Controllers;

/// <summary>
/// A project is an `article` row (name, topic, description, published flag) linked to its author through
/// `written`, plus a folder on the SMB server holding main.tex, the compiled main.pdf, the cover and uploads.
/// </summary>
[Authorize]
public class ProjectsController : Controller
{
    private const string MainTex = "main.tex";
    private const string MainPdf = "main.pdf";
    private const int MaxFiles = 60;
    private const int MaxEntriesPerFolder = 100;
    private const int MaxTexChars = 1_000_000;
    private const long MaxUploadBytes = 10L * 1024 * 1024;
    private const long MaxCoverBytes = 3L * 1024 * 1024;
    private const long MaxCompileBytes = 40L * 1024 * 1024;

    private static readonly HashSet<string> CoverExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp"
    };

    // Shown inside the page; everything else is sent as a download.
    private static readonly Dictionary<string, string> InlineTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".webp"] = "image/webp",
        [".gif"] = "image/gif"
    };

    private readonly ApplicationDbContext _db;
    private readonly IProjectStorage _storage;
    private readonly ILatexCompiler _latex;
    private readonly ILogger<ProjectsController> _logger;

    public ProjectsController(
        ApplicationDbContext db,
        IProjectStorage storage,
        ILatexCompiler latex,
        ILogger<ProjectsController> logger)
    {
        _db = db;
        _storage = storage;
        _latex = latex;
        _logger = logger;
    }

    private int Me => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!, CultureInfo.InvariantCulture);

    // ---------- pages ----------

    // GET /Projects/Editor        -> a new, unsaved project
    // GET /Projects/Editor/5      -> modify project 5 (must be yours)
    [HttpGet]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> Editor(int? id, CancellationToken cancellationToken)
    {
        if (id is null)
        {
            return View(new EditorViewModel());
        }

        var project = await OwnedAsync(id.Value, cancellationToken);
        if (project is null)
        {
            return NotFound();
        }

        var a = project.Article;
        return View(new EditorViewModel
        {
            Id = a.IdArticle,
            Name = a.NameArticle ?? string.Empty,
            Description = a.DescriptionArticle ?? string.Empty,
            Topic = a.TopicArticle ?? string.Empty,
            Picture = a.PictureArticle,
            Folder = a.FolderNameArticle,
            Published = a.IsPublishedArticle
        });
    }

    // GET /Projects/Modify -> the project you touched last (or a new one when you have none)
    [HttpGet]
    public async Task<IActionResult> Modify(CancellationToken cancellationToken)
    {
        var me = Me;
        var recent = await (
            from w in _db.Writtens
            join a in _db.Articles on w.ArticleId equals (int?)a.IdArticle
            where w.UserId == me
            orderby a.UpdatedAtArticle descending
            select new { a.IdArticle, a.FolderNameArticle })
            .AsNoTracking()
            .Take(20)
            .ToListAsync(cancellationToken);

        var latest = recent.FirstOrDefault(r => SmbPaths.IsSafeFolderName(r.FolderNameArticle));
        return latest is null
            ? RedirectToAction(nameof(Editor))
            : RedirectToAction(nameof(Editor), new { id = latest.IdArticle });
    }

    // ---------- data for the editor page ----------

    // GET /Projects/Mine -> JSON, the project switcher
    [HttpGet]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> Mine(CancellationToken cancellationToken)
    {
        var me = Me;
        var rows = await (
            from w in _db.Writtens
            join a in _db.Articles on w.ArticleId equals (int?)a.IdArticle
            where w.UserId == me
            orderby a.UpdatedAtArticle descending
            select new { a.IdArticle, a.NameArticle, a.FolderNameArticle, a.IsPublishedArticle })
            .AsNoTracking()
            .Take(200)
            .ToListAsync(cancellationToken);

        return Json(rows
            .Where(r => SmbPaths.IsSafeFolderName(r.FolderNameArticle))
            .Select(r => new { id = r.IdArticle, name = r.NameArticle, published = r.IsPublishedArticle }));
    }

    // GET /Projects/Source/5 -> main.tex as text
    [HttpGet]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public Task<IActionResult> Source(int id, CancellationToken cancellationToken) => Run(async () =>
    {
        var project = await OwnedAsync(id, cancellationToken);
        if (project is null) return Fail(404, "Project not found.");

        var data = await _storage.ReadAsync(project.OwnerName, project.Article.FolderNameArticle!, MainTex, cancellationToken);
        return Content(data is null ? string.Empty : Encoding.UTF8.GetString(data), "text/plain; charset=utf-8");
    });

    // GET /Projects/Files/5?path=figures/plots -> JSON, one level of the online folder: its sub-folders and files.
    // No path = the project folder itself.
    [HttpGet]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public Task<IActionResult> Files(int id, string? path, CancellationToken cancellationToken) => Run(async () =>
    {
        var project = await OwnedAsync(id, cancellationToken);
        if (project is null) return Fail(404, "Project not found.");

        path ??= string.Empty;
        if (SmbPaths.ParseDirectory(path) is null) return Fail(400, "Invalid folder.");

        var entries = await _storage.ListDirectoryAsync(project.OwnerName, project.Article.FolderNameArticle!, path, cancellationToken);
        return Json(new
        {
            path,
            entries = entries.Select(f => new { name = f.Name, size = f.Size, modified = f.LastWriteUtc, isDirectory = f.IsDirectory })
        });
    });

    // GET /Projects/Asset/5?name=main.pdf -> a file of the project ("figures/plot.png" for one in a sub-folder).
    // The owner can open anything in the folder. Everyone else can only get the PDF and the cover of a published project.
    [HttpGet]
    public Task<IActionResult> Asset(int id, string? name, CancellationToken cancellationToken) => Run(async () =>
    {
        var project = await FindAsync(id, cancellationToken);
        if (project is null || !SmbPaths.IsSafeFolderName(project.Article.FolderNameArticle))
        {
            return Fail(404, "Not found.");
        }

        name ??= MainPdf;
        if (!SmbPaths.TryParseFile(name, out _, out var fileName)) return Fail(404, "Not found.");

        if (project.OwnerId != Me)
        {
            var a = project.Article;
            var isPublicFile = name.Equals(MainPdf, StringComparison.OrdinalIgnoreCase) ||
                               (a.PictureArticle is not null && name.Equals(a.PictureArticle, StringComparison.OrdinalIgnoreCase));
            if (!a.IsPublishedArticle || !isPublicFile) return Fail(404, "Not found.");
        }

        var data = await _storage.ReadAsync(project.OwnerName, project.Article.FolderNameArticle!, name, cancellationToken);
        if (data is null) return Fail(404, "Not found.");

        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["Cache-Control"] = "private, no-store";

        return InlineTypes.TryGetValue(Path.GetExtension(name), out var contentType)
            ? File(data, contentType)
            : File(data, "application/octet-stream", fileName);
    });

    // ---------- saving ----------

    // POST /Projects/Save  (JSON). Creates the project when Id is null, otherwise updates it.
    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Save([FromBody] SaveRequest request, CancellationToken cancellationToken) => Run(async () =>
    {
        var name = (request.Name ?? string.Empty).Trim();
        var description = (request.Description ?? string.Empty).Trim();
        var topic = (request.Topic ?? string.Empty).Trim();

        if (name.Length is < 1 or > 120) return Fail(400, "The project name must be 1-120 characters.");
        if (description.Length > 2000) return Fail(400, "The description is limited to 2000 characters.");
        if (topic.Length > 100) return Fail(400, "The topic is limited to 100 characters.");
        if (request.Tex is { Length: > MaxTexChars }) return Fail(400, "The LaTeX source is too large.");

        var now = DateTime.UtcNow;
        var me = Me;
        var username = User.Identity?.Name ?? string.Empty;

        if (request.Id is null)
        {
            if (!SmbPaths.IsSafeFolderName(username))
            {
                return Fail(400, "This account name cannot be used for a folder on the file server.");
            }

            // Folder first: if the file server is down nothing is left half-created in MySQL.
            var folder = NewFolderName(name);
            await _storage.EnsureProjectFolderAsync(username, folder, cancellationToken);

            var tex = string.IsNullOrWhiteSpace(request.Tex) ? DefaultTex(name, username) : request.Tex;
            await _storage.WriteAsync(username, folder, MainTex, Encoding.UTF8.GetBytes(tex), cancellationToken);

            var article = new Article
            {
                NameArticle = name,
                FolderNameArticle = folder,
                DescriptionArticle = description,
                TopicArticle = topic,
                IsPublishedArticle = false,
                CreatedAtArticle = now,
                UpdatedAtArticle = now
            };

            // `written` has no key in the EF model, so the link is a plain INSERT, in the same transaction.
            await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
            _db.Articles.Add(article);
            await _db.SaveChangesAsync(cancellationToken);
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO written (user_id, article_id) VALUES ({me}, {article.IdArticle})", cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return Json(new { id = article.IdArticle, folder, updated = now });
        }

        var project = await OwnedAsync(request.Id.Value, cancellationToken);
        if (project is null) return Fail(404, "Project not found.");

        if (request.Tex is not null)
        {
            await _storage.WriteAsync(project.OwnerName, project.Article.FolderNameArticle!, MainTex,
                Encoding.UTF8.GetBytes(request.Tex), cancellationToken);
        }

        project.Article.NameArticle = name;
        project.Article.DescriptionArticle = description;
        project.Article.TopicArticle = topic;
        project.Article.UpdatedAtArticle = now;
        await _db.SaveChangesAsync(cancellationToken);

        return Json(new { id = project.Article.IdArticle, folder = project.Article.FolderNameArticle, updated = now });
    });

    // POST /Projects/Compile/5 -> compiles the saved main.tex into main.pdf
    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Compile(int id, CancellationToken cancellationToken) => Run(async () =>
    {
        var project = await OwnedAsync(id, cancellationToken);
        if (project is null) return Fail(404, "Project not found.");

        var user = project.OwnerName;
        var folder = project.Article.FolderNameArticle!;

        // Every file of the project, sub-folders included: figures/plot.png and \input{sections/intro} need them.
        var files = await _storage.ListTreeAsync(user, folder, cancellationToken);
        if (!files.Any(f => f.Path.Equals(MainTex, StringComparison.OrdinalIgnoreCase)))
        {
            return Fail(400, "There is no main.tex in this project yet. Save it first.");
        }
        if (files.Count > MaxFiles || files.Sum(f => f.Size) > MaxCompileBytes)
        {
            return Fail(400, "The project folder is too big to compile. Remove some files.");
        }

        // The old PDF is the output, not an input.
        var wanted = files
            .Where(f => !f.Path.Equals(MainPdf, StringComparison.OrdinalIgnoreCase))
            .Select(f => f.Path)
            .ToList();
        var inputs = await _storage.ReadManyAsync(user, folder, wanted, cancellationToken);

        var result = await _latex.CompileAsync(inputs, cancellationToken);

        if (result.Ok && result.Pdf is not null)
        {
            await _storage.WriteAsync(user, folder, MainPdf, result.Pdf, cancellationToken);
            project.Article.UpdatedAtArticle = DateTime.UtcNow;
            await _db.SaveChangesAsync(cancellationToken);
        }

        // A LaTeX error is a normal outcome, not an HTTP error: the page shows the log.
        return Json(new { ok = result.Ok, log = result.Log });
    });

    // POST /Projects/Upload/5  (multipart, fields "file" and optionally "dir" = a sub-folder) -> into the online folder
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(MaxUploadBytes + 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxUploadBytes + 1024 * 1024)]
    public Task<IActionResult> Upload(int id, IFormFile? file, string? dir, CancellationToken cancellationToken) => Run(async () =>
    {
        var project = await OwnedAsync(id, cancellationToken);
        if (project is null) return Fail(404, "Project not found.");

        dir ??= string.Empty;
        if (SmbPaths.ParseDirectory(dir) is null) return Fail(400, "Invalid folder.");

        if (file is null || file.Length == 0) return Fail(400, "Choose a file first.");
        if (file.Length > MaxUploadBytes) return Fail(400, "Files are limited to 10 MB.");

        var name = SmbPaths.Sanitize(file.FileName);
        if (name is null) return Fail(400, "That file name cannot be used.");
        if (!SmbPaths.AllowedExtensions.Contains(Path.GetExtension(name)))
        {
            return Fail(400, "That file type is not allowed. Allowed: " + string.Join(" ", SmbPaths.AllowedExtensions.Order()) + ".");
        }

        var bytes = await ReadAllAsync(file, cancellationToken);
        if (!MatchesExtension(name, bytes)) return Fail(400, "The file content does not match its extension.");

        var user = project.OwnerName;
        var folder = project.Article.FolderNameArticle!;

        var target = dir.Length == 0 ? name : dir + "/" + name;

        var existing = await _storage.ListTreeAsync(user, folder, cancellationToken);
        var isReplace = existing.Any(f => f.Path.Equals(target, StringComparison.OrdinalIgnoreCase));
        if (!isReplace && existing.Count >= MaxFiles) return Fail(400, "This project is full (" + MaxFiles + " files).");

        await _storage.WriteAsync(user, folder, target, bytes, cancellationToken);
        return Json(new { name = target });
    });

    // POST /Projects/NewFolder/5?path=figures/plots -> creates a sub-folder
    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> NewFolder(int id, string? path, CancellationToken cancellationToken) => Run(async () =>
    {
        var project = await OwnedAsync(id, cancellationToken);
        if (project is null) return Fail(404, "Project not found.");

        var parts = SmbPaths.ParseDirectory(path);
        if (parts is null || parts.Length == 0)
        {
            return Fail(400, "Folder names may only use letters, digits, '.', '_' and '-', and go at most " +
                             SmbPaths.MaxDepth + " levels deep.");
        }

        var user = project.OwnerName;
        var folder = project.Article.FolderNameArticle!;
        var parent = string.Join('/', parts[..^1]);

        var siblings = await _storage.ListDirectoryAsync(user, folder, parent, cancellationToken);
        if (siblings.Any(f => f.Name.Equals(parts[^1], StringComparison.OrdinalIgnoreCase)))
        {
            return Fail(409, "There is already a file or folder called '" + parts[^1] + "' here.");
        }
        if (siblings.Count >= MaxEntriesPerFolder) return Fail(400, "This folder is full (" + MaxEntriesPerFolder + " items).");

        await _storage.EnsureDirectoryAsync(user, folder, path!, cancellationToken);
        return Json(new { path });
    });

    // POST /Projects/Cover/5  (multipart, field "file") -> the project picture
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(MaxCoverBytes + 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxCoverBytes + 1024 * 1024)]
    public Task<IActionResult> Cover(int id, IFormFile? file, CancellationToken cancellationToken) => Run(async () =>
    {
        var project = await OwnedAsync(id, cancellationToken);
        if (project is null) return Fail(404, "Project not found.");

        if (file is null || file.Length == 0) return Fail(400, "Choose a picture first.");
        if (file.Length > MaxCoverBytes) return Fail(400, "Pictures are limited to 3 MB.");

        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!CoverExtensions.Contains(extension)) return Fail(400, "Use a PNG, JPG or WEBP picture.");

        var bytes = await ReadAllAsync(file, cancellationToken);
        if (!MatchesExtension("cover" + extension, bytes)) return Fail(400, "That file is not a valid picture.");

        var user = project.OwnerName;
        var folder = project.Article.FolderNameArticle!;
        var coverName = "cover" + extension;

        await _storage.WriteAsync(user, folder, coverName, bytes, cancellationToken);

        var previous = project.Article.PictureArticle;
        if (previous is not null && !previous.Equals(coverName, StringComparison.OrdinalIgnoreCase) &&
            SmbPaths.IsSafeFileName(previous))
        {
            await _storage.DeleteAsync(user, folder, previous, cancellationToken);
        }

        project.Article.PictureArticle = coverName;
        project.Article.UpdatedAtArticle = DateTime.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);

        return Json(new { picture = coverName });
    });

    // POST /Projects/DeleteFile/5?name=figure.png
    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> DeleteFile(int id, string? name, CancellationToken cancellationToken) => Run(async () =>
    {
        var project = await OwnedAsync(id, cancellationToken);
        if (project is null) return Fail(404, "Project not found.");

        if (!SmbPaths.TryParseFile(name, out _, out _)) return Fail(400, "Invalid file name.");
        if (name!.Equals(MainTex, StringComparison.OrdinalIgnoreCase)) return Fail(400, "main.tex is the project source and cannot be deleted.");

        await _storage.DeleteAsync(project.OwnerName, project.Article.FolderNameArticle!, name, cancellationToken);

        if (name.Equals(project.Article.PictureArticle, StringComparison.OrdinalIgnoreCase))
        {
            project.Article.PictureArticle = null;
            await _db.SaveChangesAsync(cancellationToken);
        }
        return Json(new { deleted = name });
    });

    // POST /Projects/DeleteFolder/5?path=figures -> deletes a sub-folder, only when it is empty
    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> DeleteFolder(int id, string? path, CancellationToken cancellationToken) => Run(async () =>
    {
        var project = await OwnedAsync(id, cancellationToken);
        if (project is null) return Fail(404, "Project not found.");

        var parts = SmbPaths.ParseDirectory(path);
        if (parts is null || parts.Length == 0) return Fail(400, "Invalid folder.");

        var user = project.OwnerName;
        var folder = project.Article.FolderNameArticle!;

        var inside = await _storage.ListDirectoryAsync(user, folder, path!, cancellationToken);
        if (inside.Count > 0) return Fail(409, "The folder is not empty. Delete the files inside it first.");

        await _storage.DeleteDirectoryAsync(user, folder, path!, cancellationToken);
        return Json(new { deleted = path });
    });

    // POST /Projects/Publish/5?publish=true|false -> shows or hides the project in browse
    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Publish(int id, bool publish, CancellationToken cancellationToken) => Run(async () =>
    {
        var project = await OwnedAsync(id, cancellationToken);
        if (project is null) return Fail(404, "Project not found.");

        if (publish)
        {
            var files = await _storage.ListAsync(project.OwnerName, project.Article.FolderNameArticle!, cancellationToken);
            if (!files.Any(f => f.Name.Equals(MainPdf, StringComparison.OrdinalIgnoreCase)))
            {
                return Fail(409, "Compile the project first: there is no PDF to publish yet.");
            }
        }

        project.Article.IsPublishedArticle = publish;
        project.Article.UpdatedAtArticle = DateTime.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);

        return Json(new { published = publish });
    });

    // ---------- helpers ----------

    public sealed record SaveRequest(int? Id, string? Name, string? Description, string? Topic, string? Tex);

    private sealed record Project(Article Article, int OwnerId, string OwnerName);

    /// <summary>The project and its author, whoever is asking. Tracked, so callers can edit and save it.</summary>
    private async Task<Project?> FindAsync(int id, CancellationToken cancellationToken)
    {
        var row = await (
            from w in _db.Writtens
            join a in _db.Articles on w.ArticleId equals (int?)a.IdArticle
            join u in _db.Users on w.UserId equals (int?)u.IdUser
            where a.IdArticle == id
            select new { Article = a, u.IdUser, u.UsernameUser })
            .FirstOrDefaultAsync(cancellationToken);

        return row is null ? null : new Project(row.Article, row.IdUser, row.UsernameUser ?? string.Empty);
    }

    /// <summary>The project only if it is the signed-in user's and has a real folder on the file server.</summary>
    private async Task<Project?> OwnedAsync(int id, CancellationToken cancellationToken)
    {
        var project = await FindAsync(id, cancellationToken);
        if (project is null || project.OwnerId != Me) return null;
        if (!SmbPaths.IsSafeFolderName(project.OwnerName)) return null;

        // Articles created before this feature hold a URL or nothing in the folder column.
        return SmbPaths.IsSafeFolderName(project.Article.FolderNameArticle) ? project : null;
    }

    private IActionResult Fail(int status, string message) => StatusCode(status, new { error = message });

    /// <summary>Turns file-server trouble into a clear 503 instead of a crash page.</summary>
    private async Task<IActionResult> Run(Func<Task<IActionResult>> action)
    {
        try
        {
            return await action();
        }
        catch (StorageException ex)
        {
            _logger.LogError(ex, "File server problem on {Path}.", Request.Path);
            return Fail(503, ex.Message);
        }
    }

    private static async Task<byte[]> ReadAllAsync(IFormFile file, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }

    /// <summary>Cheap content check so a renamed file cannot pose as a PDF or picture.</summary>
    private static bool MatchesExtension(string name, byte[] data)
    {
        static bool StartsWith(byte[] d, params byte[] sig) => d.Length >= sig.Length && d.AsSpan(0, sig.Length).SequenceEqual(sig);

        switch (Path.GetExtension(name).ToLowerInvariant())
        {
            case ".pdf": return StartsWith(data, 0x25, 0x50, 0x44, 0x46); // %PDF
            case ".png": return StartsWith(data, 0x89, 0x50, 0x4E, 0x47);
            case ".jpg":
            case ".jpeg": return StartsWith(data, 0xFF, 0xD8, 0xFF);
            case ".gif": return StartsWith(data, 0x47, 0x49, 0x46, 0x38);
            case ".webp": return data.Length > 12 && StartsWith(data, 0x52, 0x49, 0x46, 0x46) && data[8] == 0x57 && data[9] == 0x45;
            default: return true;
        }
    }

    private static string NewFolderName(string name)
    {
        var slug = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (slug.Length > 40) slug = slug[..40].Trim('-');
        if (slug.Length == 0) slug = "project";
        return slug + "-" + Guid.NewGuid().ToString("N")[..6];
    }

    private static string EscapeLatex(string text)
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

    private static string DefaultTex(string title, string author) =>
        "\\documentclass[11pt]{article}\n" +
        "\\usepackage[utf8]{inputenc}\n" +
        "\\usepackage[T1]{fontenc}\n" +
        "\\usepackage{amsmath, graphicx}\n\n" +
        "\\title{" + EscapeLatex(title) + "}\n" +
        "\\author{" + EscapeLatex(author) + "}\n" +
        "\\date{\\today}\n\n" +
        "\\begin{document}\n" +
        "\\maketitle\n\n" +
        "\\begin{abstract}\nA short summary of the work.\n\\end{abstract}\n\n" +
        "\\section{Introduction}\nStart writing here.\n\n" +
        "\\end{document}\n";
}
