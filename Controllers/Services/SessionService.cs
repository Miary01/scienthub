using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using scienthub.Models;

namespace scienthub.Services;

/// <summary>
/// Starts and ends sign-in sessions. The browser keeps a random token in an HttpOnly cookie;
/// the MySQL `session` table keeps only the token's hash, plus the user and the expiry.
/// Reading the session back on each request is done by <see cref="SessionAuthenticationHandler"/>.
/// </summary>
public interface ISessionService
{
    /// <summary>Creates a session for the user and sets the cookie on the response.</summary>
    Task StartAsync(HttpContext http, int userId, CancellationToken cancellationToken = default);

    /// <summary>Deletes the caller's session row (if any) and clears the cookie. Safe to call when signed out.</summary>
    Task EndAsync(HttpContext http, CancellationToken cancellationToken = default);
}

public sealed class SessionService : ISessionService
{
    public const string CookieName = "scienthub.session";

    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    private readonly ApplicationDbContext _db;

    public SessionService(ApplicationDbContext db)
    {
        _db = db;
    }

    public async Task StartAsync(HttpContext http, int userId, CancellationToken cancellationToken = default)
    {
        // Never reuse a session across logins: drop whatever this browser already holds.
        await EndAsync(http, cancellationToken);

        var now = DateTime.UtcNow;
        var expires = now + Lifetime;

        // Housekeeping: sweep sessions that have already expired (indexed on expires_at_session).
        await _db.Sessions
            .Where(s => s.ExpiresAtSession <= now)
            .ExecuteDeleteAsync(cancellationToken);

        var token = SessionTokens.NewToken();

        _db.Sessions.Add(new UserSession
        {
            IdSession = SessionTokens.Hash(token),
            UserId = userId,
            CreatedAtSession = now,
            ExpiresAtSession = expires
        });
        await _db.SaveChangesAsync(cancellationToken);

        http.Response.Cookies.Append(CookieName, token, new CookieOptions
        {
            HttpOnly = true,                     // not readable from JavaScript
            Secure = http.Request.IsHttps,       // HTTPS-only whenever the site is served over HTTPS
            SameSite = SameSiteMode.Lax,
            IsEssential = true,
            Path = "/",
            Expires = new DateTimeOffset(expires, TimeSpan.Zero)
        });
    }

    public async Task EndAsync(HttpContext http, CancellationToken cancellationToken = default)
    {
        if (http.Request.Cookies.TryGetValue(CookieName, out var token) && !string.IsNullOrEmpty(token))
        {
            var id = SessionTokens.Hash(token);
            await _db.Sessions
                .Where(s => s.IdSession == id)
                .ExecuteDeleteAsync(cancellationToken);
        }

        http.Response.Cookies.Delete(CookieName, new CookieOptions { Path = "/" });
    }
}

internal static class SessionTokens
{
    /// <summary>256 bits from the OS random number generator, URL-safe.</summary>
    public static string NewToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    /// <summary>Lower-case hex SHA-256: always 64 characters, matching CHAR(64).</summary>
    public static string Hash(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
