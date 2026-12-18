using Microsoft.AspNetCore.Mvc;
using YourProject.Models;

namespace YourProject.Controllers
{
    public class LoginController : Controller
    {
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
            return View(); // create Views/Login/Signup.cshtml
        }
    }
}