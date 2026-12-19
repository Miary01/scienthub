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
        private readonly ILogger<LoginController> _logger;

        public LoginController(ApplicationDbContext db, IUserGraphService graph, ILogger<LoginController> logger)
        {
            _db = db;
            _graph = graph;
            _logger = logger;
        }

        // GET: /Login
        [HttpGet]
        public IActionResult Index()
        {
            return View(new LoginViewModel());
        }

        // POST: /Login
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Index(LoginViewModel model)
        {
            if (!ModelState.IsValid)
            {
                return View(model);
            }

            // TODO: replace with real authentication
            if (model.Username == "admin" && model.Password == "password")
            {
                return RedirectToAction("Index", "Home");
            }

            ModelState.AddModelError(string.Empty, "Invalid username or password.");
            return View(model);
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

            // Post/Redirect/Get so a refresh doesn't resubmit the form.
            TempData["SignupSuccess"] = username;
            return RedirectToAction(nameof(Signup));
        }
    }
}