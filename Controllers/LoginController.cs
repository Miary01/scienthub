using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using scienthub.Models;
using YourProject.Models;
using AppUser = scienthub.Models.User; // avoids clashing with Controller.User

namespace YourProject.Controllers
{
    public class LoginController : Controller
    {
        // Salted, iterated password hashing from the ASP.NET Core shared framework (no extra package).
        private static readonly PasswordHasher<AppUser> Hasher = new();

        private readonly ApplicationDbContext _db;

        public LoginController(ApplicationDbContext db)
        {
            _db = db;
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

            // Post/Redirect/Get so a refresh doesn't resubmit the form.
            TempData["SignupSuccess"] = username;
            return RedirectToAction(nameof(Signup));
        }
    }
}