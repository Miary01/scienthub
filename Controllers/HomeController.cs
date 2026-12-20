using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using scienthub.Models;
using scienthub.Services;

namespace scienthub.Controllers;

public class HomeController : Controller
{
    private const int MaxPublications = 50;
    private const int MaxPeople = 50;
    private const int MaxQueryLength = 64;

    private readonly ApplicationDbContext _db;

    public HomeController(ApplicationDbContext db)
    {
        _db = db;
    }

    // The one page of the app. Home, friends and notifications are views inside it,
    // switched by Views/Home/Index.cshtml.js. Needs a session: anonymous visitors go to /Login.
    [Authorize]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        // My own picture for the top bar. Everyone else's arrives with the feed, people and friends lists.
        var me = int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!, CultureInfo.InvariantCulture);
        var picture = await _db.Users
            .AsNoTracking()
            .Where(u => u.IdUser == me)
            .Select(u => new { u.PictureUser, u.PictureUpdatedAtUser })
            .FirstOrDefaultAsync(cancellationToken);

        ViewData["AvatarUrl"] = picture is null
            ? null
            : ProfileController.AvatarUrl(Url, me, picture.PictureUser, picture.PictureUpdatedAtUser);

        return View();
    }

    // GET /Home/Feed -> JSON. Browse: published projects (article joined to its author through
    // `written`), newest first. Drafts never show up here.
    [Authorize]
    [HttpGet]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> Feed(CancellationToken cancellationToken)
    {
        var rows = await (
            from w in _db.Writtens
            join a in _db.Articles on w.ArticleId equals (int?)a.IdArticle
            join u in _db.Users on w.UserId equals (int?)u.IdUser
            where a.IsPublishedArticle
            orderby a.IdArticle descending
            select new
            {
                a.IdArticle,
                Author = u.UsernameUser,
                AuthorId = u.IdUser,
                u.PictureUser,
                u.PictureUpdatedAtUser,
                a.NameArticle,
                a.FolderNameArticle,
                a.DescriptionArticle,
                a.TopicArticle,
                a.PictureArticle
            })
            .AsNoTracking()
            .Take(MaxPublications)
            .ToListAsync(cancellationToken);

        var publications = rows.Select(r => new PublicationItem(r.IdArticle, r.Author, r.NameArticle, r.FolderNameArticle,
            r.DescriptionArticle, r.TopicArticle, r.PictureArticle)
        {
            AvatarUrl = ProfileController.AvatarUrl(Url, r.AuthorId, r.PictureUser, r.PictureUpdatedAtUser)
        }).ToList();

        // Projects made in the editor (their folder is a plain folder name, not a web address) get links to the
        // PDF and the picture. Both go through ProjectsController.Asset, which checks the project is published.
        var items = publications.Select(p => !SmbPaths.IsSafeFolderName(p.Folder)
            ? p
            : p with
            {
                PdfUrl = Url.Action("Asset", "Projects", new { id = p.Id, name = "main.pdf" }),
                CoverUrl = string.IsNullOrEmpty(p.Picture)
                    ? null
                    : Url.Action("Asset", "Projects", new { id = p.Id, name = p.Picture })
            }).ToList();

        return Json(items);
    }

    // GET /Home/People?q=... -> JSON. Other accounts whose username contains q (all of them when q is empty).
    [Authorize]
    [HttpGet]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> People(string? q, CancellationToken cancellationToken)
    {
        var query = (q ?? string.Empty).Trim();
        if (query.Length > MaxQueryLength)
        {
            query = query[..MaxQueryLength];
        }

        var me = int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!, CultureInfo.InvariantCulture);

        var people = _db.Users
            .AsNoTracking()
            .Where(u => u.IdUser != me && u.UsernameUser != null);

        if (query.Length > 0)
        {
            people = people.Where(u => u.UsernameUser!.Contains(query));
        }

        var found = await people
            .OrderBy(u => u.UsernameUser)
            .Take(MaxPeople)
            .Select(u => new { u.IdUser, Username = u.UsernameUser!, u.PictureUser, u.PictureUpdatedAtUser })
            .ToListAsync(cancellationToken);

        return Json(found.Select(u => new PersonItem(u.IdUser, u.Username)
        {
            AvatarUrl = ProfileController.AvatarUrl(Url, u.IdUser, u.PictureUser, u.PictureUpdatedAtUser)
        }));
    }

    public IActionResult Privacy()
    {
        return View();
    }

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error()
    {
        return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
    }
}

/// <summary>One publication in the home feed.</summary>
public sealed record PublicationItem(
    int Id, string? Author, string? Title, string? Folder,
    string? Description, string? Topic, string? Picture)
{
    /// <summary>Link to the compiled PDF of a project made in the editor.</summary>
    public string? PdfUrl { get; init; }

    /// <summary>Link to the project's cover picture, when it has one.</summary>
    public string? CoverUrl { get; init; }

    /// <summary>The author's profile picture, when they have one.</summary>
    public string? AvatarUrl { get; init; }

    /// <summary>The folder as a clickable address, only when it really is an http(s) URL.</summary>
    public string? FolderUrl =>
        Uri.TryCreate(Folder, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? uri.AbsoluteUri
            : null;
}

/// <summary>Another account, as listed under "Add friend".</summary>
public sealed record PersonItem(int Id, string Username)
{
    /// <summary>The person's profile picture, when they have one.</summary>
    public string? AvatarUrl { get; init; }
}
