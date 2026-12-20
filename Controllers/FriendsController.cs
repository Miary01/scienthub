using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using scienthub.Models;
using scienthub.Services;

namespace scienthub.Controllers;

/// <summary>
/// JSON endpoints behind the Friends and Notifications views of the home page.
/// Accounts live in MySQL; friendships, requests and removal requests live in Neo4j
/// (see <see cref="IFriendGraphService"/>).
/// </summary>
[Authorize]
public class FriendsController : Controller
{
    // Don't leave the page hanging if Neo4j is unreachable.
    private static readonly TimeSpan GraphTimeout = TimeSpan.FromSeconds(8);

    private static readonly HashSet<string> KnownActions = new(StringComparer.Ordinal)
    {
        "send", "accept", "decline", "cancel",
        "remove", "confirm-remove", "refuse-remove", "cancel-remove"
    };

    private readonly ApplicationDbContext _db;
    private readonly IUserGraphService _users;
    private readonly IFriendGraphService _friends;
    private readonly ILogger<FriendsController> _logger;

    public FriendsController(
        ApplicationDbContext db,
        IUserGraphService users,
        IFriendGraphService friends,
        ILogger<FriendsController> logger)
    {
        _db = db;
        _users = users;
        _friends = friends;
        _logger = logger;
    }

    // GET /Friends/Relations -> JSON. Everyone I am linked to (friends, requests in both directions,
    // removal requests in both directions). The page derives friends, requests, notifications and the
    // state of each "Add friend" button from this one list.
    [HttpGet]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> Relations(CancellationToken cancellationToken)
    {
        var me = CurrentUserId();

        try
        {
            using var cts = GraphTokenSource(cancellationToken);
            var relations = await _friends.GetRelationsAsync(me, cts.Token);

            var avatars = await AvatarsAsync(relations.Select(p => p.Id).ToList(), cancellationToken);

            return Json(relations.Select(p => new RelationItem(p.Id, p.Username, p.Relation.ToWire())
            {
                AvatarUrl = avatars.GetValueOrDefault(p.Id)
            }));
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Could not read the friend relations of user {UserId} from Neo4j.", me);
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { error = "Friends are unavailable right now." });
        }
    }

    // POST /Friends/Act {action, userId} -> 200 {}, or 409 when the situation changed in the meantime.
    //   send            ask a user to be friends
    //   accept/decline  answer a friend request I received
    //   cancel          withdraw a friend request I sent
    //   remove          ask a friend to end the friendship (they must confirm)
    //   confirm-remove/refuse-remove  answer a removal request I received
    //   cancel-remove   withdraw a removal request I sent
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Act([FromBody] FriendActionRequest? body, CancellationToken cancellationToken)
    {
        if (body is null || body.Action is null || !KnownActions.Contains(body.Action))
        {
            return BadRequest(new { error = "Unknown action." });
        }

        var me = CurrentUserId();
        if (body.UserId == me)
        {
            return BadRequest(new { error = "You cannot do that with your own account." });
        }

        var other = await _db.Users
            .AsNoTracking()
            .Where(u => u.IdUser == body.UserId && u.UsernameUser != null)
            .Select(u => new { u.IdUser, Username = u.UsernameUser! })
            .FirstOrDefaultAsync(cancellationToken);

        if (other is null)
        {
            return NotFound(new { error = "That user does not exist." });
        }

        try
        {
            using var cts = GraphTokenSource(cancellationToken);
            var token = cts.Token;

            // MySQL is the source of truth: make sure both accounts exist as (:User) nodes
            // (an account whose node could not be created at signup gets it here).
            await _users.CreateUserNodeAsync(me, User.Identity?.Name ?? string.Empty, token);
            await _users.CreateUserNodeAsync(other.IdUser, other.Username, token);

            var done = body.Action switch
            {
                "send" => await _friends.SendRequestAsync(me, other.IdUser, token),
                "accept" => await _friends.AcceptRequestAsync(me, other.IdUser, token),
                "decline" => await _friends.DeclineRequestAsync(me, other.IdUser, token),
                "cancel" => await _friends.CancelRequestAsync(me, other.IdUser, token),
                "remove" => await _friends.RequestRemovalAsync(me, other.IdUser, token),
                "confirm-remove" => await _friends.ConfirmRemovalAsync(me, other.IdUser, token),
                "refuse-remove" => await _friends.RefuseRemovalAsync(me, other.IdUser, token),
                _ => await _friends.CancelRemovalAsync(me, other.IdUser, token) // "cancel-remove"
            };

            return done
                ? Ok(new { ok = true })
                : Conflict(new { error = "That is no longer possible: the request changed in the meantime." });
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Friend action {Action} by user {UserId} on user {OtherId} failed.",
                body.Action, me, other.IdUser);
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { error = "Friends are unavailable right now. Please try again." });
        }
    }

    /// <summary>
    /// Profile picture addresses of these accounts (from MySQL). A picture is only decoration, so when this
    /// lookup fails the lists still load and simply show the initial letters.
    /// </summary>
    private async Task<Dictionary<int, string?>> AvatarsAsync(List<int> ids, CancellationToken cancellationToken)
    {
        try
        {
            var rows = await _db.Users
                .AsNoTracking()
                .Where(u => ids.Contains(u.IdUser) && u.PictureUser != null)
                .Select(u => new { u.IdUser, u.PictureUser, u.PictureUpdatedAtUser })
                .ToListAsync(cancellationToken);

            return rows.ToDictionary(
                u => u.IdUser,
                u => ProfileController.AvatarUrl(Url, u.IdUser, u.PictureUser, u.PictureUpdatedAtUser));
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Could not read profile pictures for the friend lists.");
            return new Dictionary<int, string?>();
        }
    }

    private int CurrentUserId() =>
        int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!, CultureInfo.InvariantCulture);

    private static CancellationTokenSource GraphTokenSource(CancellationToken requestAborted)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
        cts.CancelAfter(GraphTimeout);
        return cts;
    }
}

/// <summary>Body of POST /Friends/Act.</summary>
public sealed record FriendActionRequest(string? Action, int UserId);

/// <summary>One account I am linked to, with the relation as the page names it.</summary>
public sealed record RelationItem(int Id, string Username, string Relation)
{
    /// <summary>The account's profile picture, when it has one.</summary>
    public string? AvatarUrl { get; init; }
}
