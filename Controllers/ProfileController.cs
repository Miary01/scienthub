using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using scienthub.Models;
using scienthub.Services;

namespace scienthub.Controllers;

/// <summary>
/// Behind Settings > Profile: the text fields of the signed-in user and their profile picture.
/// The text lives in the MySQL `user` row. The picture lives on the SMB share, next to the projects:
/// \\host\share\{username}\profile\avatar.png (or .jpg / .webp). Everybody who is signed in can see
/// every picture (they show next to names in publications and friend lists); only the owner can change theirs.
/// </summary>
[Authorize]
public class ProfileController : Controller
{
    /// <summary>Folder inside the user's folder on the share. Project folders always end in "-xxxxxx", so no clash.</summary>
    private const string PictureFolder = "profile";

    private const long MaxPictureBytes = 3L * 1024 * 1024;

    public const int MaxFullName = 100;
    public const int MaxInstitution = 150;
    public const int MaxResearchField = 100;
    public const int MaxWebsite = 255;
    public const int MaxBio = 500;

    private static readonly Dictionary<string, string> PictureTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".webp"] = "image/webp"
    };

    private readonly ApplicationDbContext _db;
    private readonly IProjectStorage _storage;
    private readonly ILogger<ProfileController> _logger;

    public ProfileController(ApplicationDbContext db, IProjectStorage storage, ILogger<ProfileController> logger)
    {
        _db = db;
        _storage = storage;
        _logger = logger;
    }

    private int Me => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!, CultureInfo.InvariantCulture);

    /// <summary>
    /// The address of a user's picture, or null when they have none. The "v" part changes whenever the picture
    /// changes, so the browser can keep a picture for a long time and still show a new one right away.
    /// </summary>
    public static string? AvatarUrl(IUrlHelper url, int userId, string? picture, DateTime? updated) =>
        string.IsNullOrEmpty(picture)
            ? null
            : url.Action("Avatar", "Profile", new { id = userId, v = (updated ?? DateTime.UnixEpoch).Ticks });

    // GET /Profile/Details -> JSON, my profile for the form
    [HttpGet]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> Details(CancellationToken cancellationToken)
    {
        var me = Me;
        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.IdUser == me, cancellationToken);
        if (user is null) return Fail(404, "Account not found.");

        return Json(new
        {
            username = user.UsernameUser,
            fullName = user.FullNameUser,
            institution = user.InstitutionUser,
            researchField = user.ResearchFieldUser,
            website = user.WebsiteUser,
            bio = user.BioUser,
            pictureUrl = AvatarUrl(Url, user.IdUser, user.PictureUser, user.PictureUpdatedAtUser)
        });
    }

    // POST /Profile/Save  (JSON) -> the text fields. Empty fields are cleared.
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save([FromBody] ProfileRequest? body, CancellationToken cancellationToken)
    {
        if (body is null) return Fail(400, "Nothing to save.");

        var fullName = Clean(body.FullName);
        var institution = Clean(body.Institution);
        var field = Clean(body.ResearchField);
        var bio = CleanMultiline(body.Bio);
        var website = Clean(body.Website);

        if (fullName?.Length > MaxFullName) return Invalid("fullName", $"Full name is limited to {MaxFullName} characters.");
        if (institution?.Length > MaxInstitution) return Invalid("institution", $"Institution is limited to {MaxInstitution} characters.");
        if (field?.Length > MaxResearchField) return Invalid("researchField", $"Research field is limited to {MaxResearchField} characters.");
        if (bio?.Length > MaxBio) return Invalid("bio", $"About you is limited to {MaxBio} characters.");

        if (website is not null)
        {
            website = NormalizeWebsite(website);
            if (website is null) return Invalid("website", "Enter a web address such as https://example.org.");
            if (website.Length > MaxWebsite) return Invalid("website", "That web address is too long.");
        }

        var me = Me;
        var user = await _db.Users.FirstOrDefaultAsync(u => u.IdUser == me, cancellationToken);
        if (user is null) return Fail(404, "Account not found.");

        user.FullNameUser = fullName;
        user.InstitutionUser = institution;
        user.ResearchFieldUser = field;
        user.WebsiteUser = website;
        user.BioUser = bio;
        await _db.SaveChangesAsync(cancellationToken);

        return Json(new
        {
            fullName,
            institution,
            researchField = field,
            website,
            bio,
            pictureUrl = AvatarUrl(Url, user.IdUser, user.PictureUser, user.PictureUpdatedAtUser)
        });
    }

    // POST /Profile/UploadAvatar  (multipart, field "file") -> my profile picture
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(MaxPictureBytes + 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxPictureBytes + 1024 * 1024)]
    public Task<IActionResult> UploadAvatar(IFormFile? file, CancellationToken cancellationToken) => Run(async () =>
    {
        if (file is null || file.Length == 0) return Fail(400, "Choose a picture first.");
        if (file.Length > MaxPictureBytes) return Fail(400, "Pictures are limited to 3 MB.");

        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!PictureTypes.ContainsKey(extension)) return Fail(400, "Use a PNG, JPG or WEBP picture.");

        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, cancellationToken);
        var bytes = buffer.ToArray();
        if (!MatchesExtension(extension, bytes)) return Fail(400, "That file is not a valid picture.");

        var me = Me;
        var user = await _db.Users.FirstOrDefaultAsync(u => u.IdUser == me, cancellationToken);
        if (user is null || !SmbPaths.IsSafeFolderName(user.UsernameUser)) return Fail(404, "Account not found.");

        // .jpeg and .jpg are the same thing: keep one name so a replacement overwrites the old file.
        var name = "avatar" + (extension == ".jpeg" ? ".jpg" : extension);
        var previous = user.PictureUser;

        await _storage.EnsureProjectFolderAsync(user.UsernameUser!, PictureFolder, cancellationToken);
        await _storage.WriteAsync(user.UsernameUser!, PictureFolder, name, bytes, cancellationToken);

        user.PictureUser = name;
        user.PictureUpdatedAtUser = DateTime.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);

        if (previous is not null && !previous.Equals(name, StringComparison.OrdinalIgnoreCase))
        {
            await TryDeleteAsync(user.UsernameUser!, previous, cancellationToken);
        }

        return Json(new { pictureUrl = AvatarUrl(Url, user.IdUser, user.PictureUser, user.PictureUpdatedAtUser) });
    });

    // POST /Profile/RemoveAvatar -> back to the initial letter
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RemoveAvatar(CancellationToken cancellationToken)
    {
        var me = Me;
        var user = await _db.Users.FirstOrDefaultAsync(u => u.IdUser == me, cancellationToken);
        if (user is null) return Fail(404, "Account not found.");

        var previous = user.PictureUser;
        user.PictureUser = null;
        user.PictureUpdatedAtUser = DateTime.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);

        // The picture is gone for the app as soon as the row says so. A file that cannot be deleted right now
        // (file server down) is only wasted space, so it is logged and not reported to the user.
        if (previous is not null && SmbPaths.IsSafeFolderName(user.UsernameUser))
        {
            await TryDeleteAsync(user.UsernameUser!, previous, cancellationToken);
        }

        return Json(new { pictureUrl = (string?)null });
    }

    // GET /Profile/Avatar/5?v=... -> the picture of user 5 (404 when they have none)
    [HttpGet]
    public Task<IActionResult> Avatar(int id, CancellationToken cancellationToken) => Run(async () =>
    {
        var owner = await _db.Users
            .AsNoTracking()
            .Where(u => u.IdUser == id)
            .Select(u => new { u.UsernameUser, u.PictureUser })
            .FirstOrDefaultAsync(cancellationToken);

        if (owner?.PictureUser is null ||
            !SmbPaths.IsSafeFolderName(owner.UsernameUser) ||
            !SmbPaths.IsSafeFileName(owner.PictureUser) ||
            !PictureTypes.TryGetValue(Path.GetExtension(owner.PictureUser), out var contentType))
        {
            return NotFound();
        }

        var data = await _storage.ReadAsync(owner.UsernameUser!, PictureFolder, owner.PictureUser, cancellationToken);
        if (data is null) return NotFound();

        Response.Headers["X-Content-Type-Options"] = "nosniff";

        // With "v" in the address the content of that exact address never changes, so it can be kept for a day.
        // Without it (someone typed the address by hand), always ask again.
        Response.Headers["Cache-Control"] = Request.Query.ContainsKey("v")
            ? "private, max-age=86400"
            : "private, no-cache";

        return File(data, contentType);
    });

    // ---------- helpers ----------

    public sealed record ProfileRequest(string? FullName, string? Institution, string? ResearchField, string? Website, string? Bio);

    private async Task TryDeleteAsync(string username, string name, CancellationToken cancellationToken)
    {
        if (!SmbPaths.IsSafeFileName(name)) return;

        try
        {
            await _storage.DeleteAsync(username, PictureFolder, name, cancellationToken);
        }
        catch (StorageException ex)
        {
            _logger.LogWarning(ex, "Old profile picture {Name} of {Username} could not be deleted.", name, username);
        }
    }

    /// <summary>Trimmed, without control characters, and null when nothing is left.</summary>
    private static string? Clean(string? value)
    {
        if (value is null) return null;
        var text = new string(value.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>Like <see cref="Clean"/> but keeps line breaks (as \n) for the "about you" text.</summary>
    private static string? CleanMultiline(string? value)
    {
        if (value is null) return null;
        var text = value.Replace("\r\n", "\n").Replace('\r', '\n');
        text = new string(text.Where(c => c == '\n' || !char.IsControl(c)).ToArray()).Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>"example.org" becomes "https://example.org/". Only http and https addresses are accepted.</summary>
    private static string? NormalizeWebsite(string value)
    {
        var text = value.Contains("://", StringComparison.Ordinal) ? value : "https://" + value;

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        if (string.IsNullOrEmpty(uri.Host) || !uri.Host.Contains('.')) return null;

        return uri.AbsoluteUri;
    }

    /// <summary>Cheap content check so a renamed file cannot pose as a picture.</summary>
    private static bool MatchesExtension(string extension, byte[] data)
    {
        static bool StartsWith(byte[] d, params byte[] sig) => d.Length >= sig.Length && d.AsSpan(0, sig.Length).SequenceEqual(sig);

        return extension switch
        {
            ".png" => StartsWith(data, 0x89, 0x50, 0x4E, 0x47),
            ".jpg" or ".jpeg" => StartsWith(data, 0xFF, 0xD8, 0xFF),
            ".webp" => data.Length > 12 && StartsWith(data, 0x52, 0x49, 0x46, 0x46) && data[8] == 0x57 && data[9] == 0x45,
            _ => false
        };
    }

    private IActionResult Fail(int status, string message) => StatusCode(status, new { error = message });

    private IActionResult Invalid(string field, string message) => StatusCode(400, new { error = message, field });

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
}
