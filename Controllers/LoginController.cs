using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using scienthub.Models;
using scienthub.Services;
using YourProject.Models;
using AppUser = scienthub.Models.User; // avoids clashing with Controller.User

namespace YourProject.Controllers
{
    public class LoginController : Controller
    {
        // Salted, iterated password hashing from the ASP.NET Core shared framework (no extra package).
        private static readonly PasswordHasher<AppUser> Hasher = new();

        private readonly ApplicationDbContext _db;
        private readonly IUserGraphService _graph;
        private readonly ISessionService _sessions;
        private readonly IProjectStorage _storage;
        private readonly ILogger<LoginController> _logger;

        public LoginController(
            ApplicationDbContext db,
            IUserGraphService graph,
            ISessionService sessions,
            IProjectStorage storage,
            ILogger<LoginController> logger)
        {
            _db = db;
            _graph = graph;
            _sessions = sessions;
            _storage = storage;
            _logger = logger;
        }

        // GET: /Login
        [HttpGet]
        public IActionResult Index()
        {
            // Already signed in: nothing to do here, go to the home page.
            if (User.Identity?.IsAuthenticated == true)
            {
                return RedirectToAction("Index", "Home");
            }

            return View(new LoginViewModel());
        }

        // POST: /Login
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Index(LoginViewModel model)
        {
            if (!ModelState.IsValid)
            {
                return View(model);
            }

            // The table's utf8mb4_0900_ai_ci collation makes the username match case-insensitive,
            // the same rule Signup uses to keep usernames unique.
            var user = await _db.Users.FirstOrDefaultAsync(u => u.UsernameUser == model.Username);

            var verified = false;
            if (user?.PasswordUser is not null)
            {
                verified = Hasher.VerifyHashedPassword(user, user.PasswordUser, model.Password)
                    != PasswordVerificationResult.Failed;
            }
            else
            {
                // Unknown username: hash anyway so the response time doesn't reveal which usernames exist.
                Hasher.HashPassword(new AppUser(), model.Password);
            }

            if (!verified || user is null)
            {
                // Same message for "no such user" and "wrong password" on purpose.
                ModelState.AddModelError(string.Empty, "Invalid username or password.");
                return View(model);
            }

            await _sessions.StartAsync(HttpContext, user.IdUser, HttpContext.RequestAborted);
            return RedirectToAction("Index", "Home");
        }

        // POST: /Login/Logout
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Logout()
        {
            await _sessions.EndAsync(HttpContext, HttpContext.RequestAborted);
            return RedirectToAction(nameof(Index));
        }

        // GET: /Login/Signup
        [HttpGet]
        public IActionResult Signup()
        {
            return View(new SignupViewModel());
        }

        // POST: /Login/Signup
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Signup(SignupViewModel model)
        {
            if (!ModelState.IsValid)
            {
                return View(model);
            }

            var username = model.Username;

            // The username becomes a folder name on the Windows file server. Windows drops trailing dots and
            // reserves names like CON/NUL, so refuse the few usernames that cannot be a safe folder.
            if (!SmbPaths.IsSafeFolderName(username))
            {
                ModelState.AddModelError(nameof(model.Username),
                    "That username can't be used: it can't end with a dot or be a reserved name such as CON or NUL.");
                return View(model);
            }

            // The table's utf8mb4_0900_ai_ci collation makes this comparison case-insensitive.
            if (await _db.Users.AnyAsync(u => u.UsernameUser == username))
            {
                ModelState.AddModelError(nameof(model.Username), "That username is already taken.");
                return View(model);
            }

            var user = new AppUser { UsernameUser = username };
            user.PasswordUser = Hasher.HashPassword(user, model.Password);

            _db.Users.Add(user);
            await _db.SaveChangesAsync();

            // Mirror the new account into Neo4j as a (:User) node. MySQL is the source of truth,
            // so a graph failure must not undo or block the signup: log it and carry on.
            // The node is a MERGE on the MySQL id, so it can be safely re-created later.
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted);
                cts.CancelAfter(TimeSpan.FromSeconds(5)); // don't hang the signup if Neo4j is unreachable

                await _graph.CreateUserNodeAsync(user.IdUser, username, cts.Token);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "User {UserId} ({Username}) was saved to MySQL but the Neo4j node could not be created.",
                    user.IdUser, username);
            }

            // Create the user's folder on the SMB file server. Same rule as Neo4j: MySQL is the source of truth,
            // so a file-server problem must not undo the signup. The folder is created again (it is idempotent)
            // the first time the user saves a project.
            if (_storage.IsConfigured)
            {
                try
                {
                    using var smbCts = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted);
                    smbCts.CancelAfter(TimeSpan.FromSeconds(25));

                    await _storage.EnsureUserFolderAsync(username, smbCts.Token);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex,
                        "User {UserId} ({Username}) was saved to MySQL but the SMB folder could not be created.",
                        user.IdUser, username);
                }
            }
            else
            {
                _logger.LogWarning("Smb settings are missing: no folder was created for user {Username}.", username);
            }

            // Post/Redirect/Get so a refresh doesn't resubmit the form.
            TempData["SignupSuccess"] = username;
            return RedirectToAction(nameof(Signup));
        }
    }
}