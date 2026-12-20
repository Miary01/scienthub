using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Neo4j.Driver;
using scienthub.Models;
using scienthub.Services;

var builder = WebApplication.CreateBuilder(args);

// MVC
builder.Services.AddControllersWithViews();

// Database connection
var connectionString = builder.Configuration
    .GetConnectionString("DefaultConnection");

if (string.IsNullOrEmpty(connectionString))
{
    throw new InvalidOperationException(
        "Connection string DefaultConnection was not found.");
}

// Entity Framework + MySQL
builder.Services.AddDbContext<ApplicationDbContext>(options =>
{
    options.UseMySql(
        connectionString,
        ServerVersion.AutoDetect(connectionString)
    );
});

// Neo4j (graph database). Uri/Username/Database come from appsettings.json,
// the password from user secrets or the Neo4j__Password environment variable.
var neo4j = builder.Configuration.GetSection("Neo4j").Get<Neo4jOptions>() ?? new Neo4jOptions();

if (string.IsNullOrWhiteSpace(neo4j.Uri) ||
    string.IsNullOrWhiteSpace(neo4j.Username) ||
    string.IsNullOrWhiteSpace(neo4j.Password))
{
    throw new InvalidOperationException(
        "Neo4j settings were not found. Set Neo4j:Uri, Neo4j:Username and Neo4j:Password " +
        "(for example: dotnet user-secrets set \"Neo4j:Password\" \"<your password>\").");
}

builder.Services.AddSingleton(neo4j);

// IDriver is thread-safe and expensive to build, so the whole app shares one instance.
// Creating it does not open a connection, so the site still starts if Neo4j is down.
builder.Services.AddSingleton<IDriver>(_ =>
    GraphDatabase.Driver(neo4j.Uri, AuthTokens.Basic(neo4j.Username, neo4j.Password)));

builder.Services.AddSingleton<IUserGraphService, UserGraphService>();

// Friend requests, friendships (FRIEND_WITH edges) and removal confirmations, all in Neo4j.
builder.Services.AddSingleton<IFriendGraphService, FriendGraphService>();

// Sign-in state: a random token in an HttpOnly cookie, matched against the MySQL `session` table
// (see Database/session.sql). [Authorize] sends anonymous visitors to /Login.
builder.Services
    .AddAuthentication(SessionAuthenticationHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, SessionAuthenticationHandler>(
        SessionAuthenticationHandler.SchemeName, _ => { });

builder.Services.AddScoped<ISessionService, SessionService>();

// Project files live on a Windows (SMB) share: \\{Smb:Host}\{Smb:ShareName}\{username}\{project}\...
// Host/Username/Password come from user secrets (or the Smb__Host, Smb__Username, Smb__Password environment
// variables). Nothing is contacted at startup, so the site still boots when the file server is down.
var smb = builder.Configuration.GetSection("Smb").Get<SmbOptions>() ?? new SmbOptions();
builder.Services.AddSingleton(smb);
builder.Services.AddSingleton<IProjectStorage, SmbProjectStorage>();

// pdflatex (or Latex:Command) must be installed on the machine that runs the app.
var latex = builder.Configuration.GetSection("Latex").Get<LatexOptions>() ?? new LatexOptions();
builder.Services.AddSingleton(latex);
builder.Services.AddSingleton<ILatexCompiler, LatexCompiler>();

var app = builder.Build();

// HTTP pipeline
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();

app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

// Serves wwwroot straight from disk. MapStaticAssets below only knows the files that existed at build
// time, so without this a CSS/JS file added while the app is running (hot reload) would answer 404.
app.UseStaticFiles();

app.MapStaticAssets();   // fingerprinted/compressed assets from the build manifest

// Default MVC route
app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();  // required for scoped CSS / collocated JS

app.Run();