using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using scienthub.Models;

namespace scienthub.Services;

/// <summary>
/// Turns the session cookie into a signed-in user: the cookie's token is hashed and looked up
/// in the MySQL `session` table. An unknown or expired token simply means "not signed in".
/// With this in place, [Authorize] and User.Identity work like in any other ASP.NET Core app.
/// </summary>
public sealed class SessionAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "ScientHubSession";

    private readonly ApplicationDbContext _db;

    public SessionAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        ApplicationDbContext db)
        : base(options, logger, encoder)
    {
        _db = db;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        // No cookie: answer without touching the database.
        if (!Request.Cookies.TryGetValue(SessionService.CookieName, out var token) ||
            string.IsNullOrEmpty(token))
        {
            return AuthenticateResult.NoResult();
        }

        var id = SessionTokens.Hash(token);
        var now = DateTime.UtcNow;

        var owner = await _db.Sessions
            .AsNoTracking()
            .Where(s => s.IdSession == id && s.ExpiresAtSession > now)
            .Select(s => new { s.UserId, s.User!.UsernameUser })
            .FirstOrDefaultAsync(Context.RequestAborted);

        if (owner is null)
        {
            return AuthenticateResult.NoResult();
        }

        var identity = new ClaimsIdentity(
            new[]
            {
                new Claim(ClaimTypes.NameIdentifier, owner.UserId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new Claim(ClaimTypes.Name, owner.UsernameUser ?? string.Empty)
            },
            Scheme.Name);

        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name);
        return AuthenticateResult.Success(ticket);
    }

    // Anonymous visitor hitting something that needs a session.
    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        // Calls made by the page's JavaScript (fetch) get a plain 401, so the script can send the
        // user to the login page itself instead of trying to read a login page as JSON.
        if (Request.Headers.ContainsKey("X-Requested-With"))
        {
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        }

        // A normal page request: go to the login page.
        Response.Redirect($"{Request.PathBase}/Login");
        return Task.CompletedTask;
    }
}
