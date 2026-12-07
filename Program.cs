using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole();
var directory = Path.GetFullPath(builder.Configuration["Cms:DataDirectory"] ??
    Path.Combine(builder.Environment.ContentRootPath, "App_Data"));
var store = new JsonStore(directory);
Directory.CreateDirectory(Path.Combine(directory, "keys"));
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(directory, "keys")));
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
{
    options.Cookie.Name = "Walter.Session";
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.Events.OnValidatePrincipal = context =>
    {
        var id = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        var version = context.Principal?.FindFirstValue("version");
        if (!store.Read(s => s.Users.Any(u => u.Id.ToString() == id && u.Version.ToString() == version)))
            context.RejectPrincipal();
        return Task.CompletedTask;
    };
});
builder.Services.AddAuthorizationBuilder().AddPolicy("Admin", policy => policy.RequireRole("Admin"));
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = 429;
    options.AddFixedWindowLimiter("signin", limiter =>
    {
        limiter.PermitLimit = 12;
        limiter.Window = TimeSpan.FromMinutes(1);
    });
});
var app = builder.Build();
var hasher = new PasswordHasher<CmsUser>();
var setupKey = builder.Configuration["Cms:SetupKey"] ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
if (store.Read(s => s.Users.Count == 0) && builder.Configuration["Cms:SetupKey"] is null)
    app.Logger.LogInformation("First-run setup key: {SetupKey}", setupKey);

app.Use(async (context, next) =>
{
    context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
    context.Response.Headers.XContentTypeOptions = "nosniff";
    if (context.Request.Path.StartsWithSegments("/api"))
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!HttpMethods.IsGet(context.Request.Method) && context.Request.Headers["X-Walter-Request"] != "1")
        {
            context.Response.StatusCode = 400;
            return;
        }
    }
    await next();
});
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.MapGet("/", () => Results.Redirect("/studio"));
app.MapGet("/studio", () => Results.File(Path.Combine(app.Environment.WebRootPath, "index.html"), "text/html"));

var api = app.MapGroup("/api");
api.MapGet("/session", (HttpContext context) => new
{
    setup = store.Read(s => s.Users.Count == 0),
    name = context.User.Identity?.Name,
    admin = context.User.IsInRole("Admin")
});
api.MapPost("/setup", async (Credentials input, HttpContext context) =>
{
    if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(input.Key ?? ""), Encoding.UTF8.GetBytes(setupKey)))
        return Error("The setup key is invalid.", 403);
    if (!ValidName(input.Name) || !ValidPassword(input.Password))
        return Error("Enter a username and a password of 12 to 128 characters.");
    CmsUser? user = null;
    var result = store.Change(s =>
    {
        if (s.Users.Count > 0) return Error("Setup is already complete.", 409);
        user = WithPassword(new CmsUser(Guid.NewGuid(), input.Name!.Trim(), "Admin", "", Guid.NewGuid()), input.Password!);
        s.Users.Add(user);
        return Results.NoContent();
    });
    if (user is not null) await SignIn(context, user);
    return result;
}).RequireRateLimiting("signin");
api.MapPost("/login", async (Credentials input, HttpContext context) =>
{
    var user = store.Read(s => s.Users.FirstOrDefault(u => Same(u.Name, input.Name?.Trim())));
    if (user is null || input.Password is not { Length: <= 128 } ||
        hasher.VerifyHashedPassword(user, user.PasswordHash, input.Password) == PasswordVerificationResult.Failed)
        return Error("Invalid username or password.", 401);
    await SignIn(context, user);
    return Results.NoContent();
}).RequireRateLimiting("signin");
api.MapPost("/logout", async (HttpContext context) =>
{
    await context.SignOutAsync();
    return Results.NoContent();
}).RequireAuthorization();

var studio = api.MapGroup("").RequireAuthorization();
studio.MapGet("/content", (HttpContext context) => store.Read(s => new
{
    s.Pages, s.Templates, s.Colors,
    users = context.User.IsInRole("Admin") ? s.Users.Select(u => new { u.Id, u.Name, u.Role }).ToArray() : null
}));
studio.MapPost("/pages", (Page input) => store.Change(s =>
{
    if (!ValidName(input.Title) || !Regex.IsMatch(input.Slug ?? "", "^[a-z0-9]+(?:-[a-z0-9]+)*$") || input.Slug!.Length > 120)
        return Error("Enter a title and a slug containing lowercase letters, digits, or single hyphens.");
    if (s.Pages.Any(p => p.Slug == input.Slug && p.Id != input.Id)) return Error("That slug already exists.", 409);
    if (!s.Templates.Any(t => t.Id == input.TemplateId)) return Error("Choose an existing template.");
    if (!Markup.TryClean(input.Content, out var content)) return Error("The editor content is invalid or too large.");
    return Save(s.Pages, input with { Title = input.Title.Trim(), Content = content });
}));
studio.MapDelete("/pages/{id:guid}", (Guid id) => store.Change(s => Remove(s.Pages, id)));

var admin = studio.MapGroup("").RequireAuthorization("Admin");
admin.MapPost("/templates", (Template input) => store.Change(s =>
{
    if (!ValidName(input.Name) || input.Layout is not ("article" or "wide" or "centered"))
        return Error("Enter a name and choose a layout.");
    if (!s.Colors.Any(c => c.Id == input.ColorId)) return Error("Choose an existing palette.");
    return Save(s.Templates, input with { Name = input.Name.Trim() });
}));
admin.MapDelete("/templates/{id:guid}", (Guid id) => store.Change(s =>
{
    if (s.Pages.Any(p => p.TemplateId == id)) return Error("Choose a different template for pages using this template first.", 409);
    return Remove(s.Templates, id);
}));
admin.MapPost("/colors", (Palette input) => store.Change(s =>
{
    if (!ValidName(input.Name) || !new[] { input.Background, input.Surface, input.Text, input.Accent }
        .All(c => c is not null && Regex.IsMatch(c, "^#[0-9a-fA-F]{6}$")))
        return Error("Enter a name and four six-digit hex colors.");
    return Save(s.Colors, input with { Name = input.Name.Trim() });
}));
admin.MapDelete("/colors/{id:guid}", (Guid id) => store.Change(s =>
{
    if (s.Templates.Any(t => t.ColorId == id)) return Error("Choose a different palette for templates using this palette first.", 409);
    return Remove(s.Colors, id);
}));
admin.MapPost("/users", (UserInput input) => store.Change(s =>
{
    if (!ValidName(input.Name) || input.Role is not ("Admin" or "Editor")) return Error("Enter a username and choose a role.");
    var name = input.Name!.Trim();
    if (s.Users.Any(u => Same(u.Name, name) && u.Id != input.Id)) return Error("That username already exists.", 409);
    var old = s.Users.Find(u => u.Id == input.Id);
    if (input.Id != Guid.Empty && old is null) return Error("User no longer exists.", 404);
    if ((old is null || !string.IsNullOrEmpty(input.Password)) && !ValidPassword(input.Password))
        return Error("Use a password of 12 to 128 characters.");
    if (old?.Role == "Admin" && input.Role != "Admin" && s.Users.Count(u => u.Role == "Admin") == 1)
        return Error("Keep at least one administrator.", 409);
    var user = new CmsUser(old?.Id ?? Guid.Empty, name, input.Role, old?.PasswordHash ?? "", Guid.NewGuid());
    if (!string.IsNullOrEmpty(input.Password)) user = WithPassword(user, input.Password);
    return Save(s.Users, user);
}));
admin.MapDelete("/users/{id:guid}", (Guid id) => store.Change(s =>
{
    if (s.Users.Any(u => u.Id == id && u.Role == "Admin") && s.Users.Count(u => u.Role == "Admin") == 1)
        return Error("Keep at least one administrator.", 409);
    return Remove(s.Users, id);
}));

app.MapGet("/p/{slug}", (string slug) => Render(slug, false));
app.MapGet("/preview/{slug}", (string slug, HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return Render(slug, true);
}).RequireAuthorization();
app.Run();

IResult Render(string slug, bool preview) => store.Read(s =>
{
    var page = s.Pages.Find(p => p.Slug == slug && (preview || p.Published));
    if (page is null) return Results.NotFound();
    var template = s.Templates.Single(t => t.Id == page.TemplateId);
    var palette = s.Colors.Single(c => c.Id == template.ColorId);
    var title = HtmlEncoder.Default.Encode(page.Title);
    return Results.Content($"""
        <!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <title>{title}</title><link rel="stylesheet" href="/public.css"></head>
        <body style="--background:{palette.Background};--surface:{palette.Surface};--text:{palette.Text};--accent:{palette.Accent}">
        <main class="{template.Layout}"><h1>{title}</h1>{page.Content}</main></body></html>
        """, "text/html; charset=utf-8");
});

CmsUser WithPassword(CmsUser user, string password) => user with { PasswordHash = hasher.HashPassword(user, password) };
Task SignIn(HttpContext context, CmsUser user) => context.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity(
    [new(ClaimTypes.NameIdentifier, user.Id.ToString()), new(ClaimTypes.Name, user.Name),
     new(ClaimTypes.Role, user.Role), new("version", user.Version.ToString())],
    CookieAuthenticationDefaults.AuthenticationScheme)));
static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
static bool ValidName(string? value) => value?.Trim() is { Length: > 0 and <= 100 };
static bool ValidPassword(string? value) => value is { Length: >= 12 and <= 128 };
static IResult Error(string error, int status = 400) => Results.Json(new { error }, statusCode: status);
static IResult Remove<T>(List<T> items, Guid id) where T : IEntity =>
    items.RemoveAll(item => item.Id == id) == 1 ? Results.NoContent() : Error("Item no longer exists.", 404);
static IResult Save<T>(List<T> items, T item) where T : IEntity
{
    if (item.Id == Guid.Empty)
    {
        item.Id = Guid.NewGuid();
        items.Add(item);
    }
    else
    {
        var index = items.FindIndex(existing => existing.Id == item.Id);
        if (index < 0) return Error("Item no longer exists.", 404);
        items[index] = item;
    }
    return Results.Json(new { item.Id });
}
