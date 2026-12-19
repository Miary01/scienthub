using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using scienthub.Models;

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
    public IActionResult Index()
    {
        return View();
    }

    // GET /Home/Feed -> JSON. Publications as stored: article (name + folder) joined to its
    // author through `written`, newest first.
    [Authorize]
    [HttpGet]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> Feed(CancellationToken cancellationToken)
    {
        var publications = await (
            from w in _db.Writtens
            join a in _db.Articles on w.ArticleId equals (int?)a.IdArticle
            join u in _db.Users on w.UserId equals (int?)u.IdUser
            orderby a.IdArticle descending
            select new PublicationItem(a.IdArticle, u.UsernameUser, a.NameArticle, a.FolderNameArticle))
            .AsNoTracking()
            .Take(MaxPublications)
            .ToListAsync(cancellationToken);

        return Json(publications);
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
            .Select(u => new PersonItem(u.IdUser, u.UsernameUser!))
            .ToListAsync(cancellationToken);

        return Json(found);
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
public sealed record PublicationItem(int Id, string? Author, string? Title, string? Folder)
{
    /// <summary>The folder as a clickable address, only when it really is an http(s) URL.</summary>
    public string? FolderUrl =>
        Uri.TryCreate(Folder, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? uri.AbsoluteUri
            : null;
}

/// <summary>Another account, as listed under "Add friend".</summary>
public sealed record PersonItem(int Id, string Username);
