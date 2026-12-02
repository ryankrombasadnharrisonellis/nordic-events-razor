using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NordicEvents.Web.Data;

// Local development reads DATABASE_URL from a .env file at the solution root (never committed)
DotEnv.Load(Path.Combine(Directory.GetCurrentDirectory(), ".env"), Path.Combine(Directory.GetCurrentDirectory(), "..", "..", ".env"));

var builder = WebApplication.CreateBuilder(args);

var databaseUrl = Environment.GetEnvironmentVariable("DATABASE_URL") ?? builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException("Set DATABASE_URL (see .env.example)");
builder.Services.AddHttpContextAccessor();
builder.Services.AddDbContext<AppDb>(o => o.UseNpgsql(DotEnv.ToNpgsql(databaseUrl), AppDb.MapEnums));

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.Name = "nge_razor_session";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Lax;
    o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    o.ExpireTimeSpan = TimeSpan.FromDays(7);
    o.SlidingExpiration = true;
    o.LoginPath = "/login";
    o.LogoutPath = "/logout";
    o.AccessDeniedPath = "/login";
});
// Login is required on every page unless the page says [AllowAnonymous]
builder.Services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
builder.Services.AddScoped<NordicEvents.Web.Services.EventWriter>();
builder.Services.AddScoped<NordicEvents.Web.Services.AccessWriter>();
builder.Services.AddScoped<NordicEvents.Web.Services.TaskService>();
builder.Services.AddScoped<NordicEvents.Web.Services.MaterialsService>();
builder.Services.AddScoped<NordicEvents.Web.Services.DeskService>();
builder.Services.AddScoped<NordicEvents.Web.Records.RecordService>();
builder.Services.AddRazorPages(o => { o.Conventions.AddPageRoute("/Events/Edit", "/events/new"); o.Conventions.AddPageRoute("/Speakers/Edit", "/speakers/new");
    o.Conventions.AddPageRoute("/Suppliers/Edit", "/suppliers/new");
    o.Conventions.AddPageRoute("/Suppliers/Edit", "/venues/new");
    o.Conventions.AddPageRoute("/Suppliers/Edit", "/venues/{id}/edit");
    o.Conventions.AddPageRoute("/Catalogue/Edit", "/catalogue/new");
    o.Conventions.AddPageRoute("/Catalogue/ListEdit", "/catalogue/lists/new");
});

// Behind Railway's proxy: trust X-Forwarded-Proto so the app knows the page is https (secure cookies)
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

var app = builder.Build();

// Existing Railway databases get these additive fields before this release starts serving requests.
if (builder.Configuration["NORDIC_EVENTS_PROFILE_SCHEMA"] is { Length: > 0 } schemaPath)
{
    await using var releaseScope = app.Services.CreateAsyncScope();
    var db = releaseScope.ServiceProvider.GetRequiredService<AppDb>();
    var sql = await File.ReadAllTextAsync(schemaPath);
    await db.Database.ExecuteSqlRawAsync(sql);
    app.Logger.LogInformation("Staff and speaker profile schema verified.");
}
if (builder.Configuration["NORDIC_EVENTS_ATTENDEE_SCHEMA"] is { Length: > 0 } attendeeSchemaPath)
{
    await using var releaseScope = app.Services.CreateAsyncScope();
    var db = releaseScope.ServiceProvider.GetRequiredService<AppDb>();
    await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(attendeeSchemaPath));
    app.Logger.LogInformation("Attendee hub schema verified.");
}

if (builder.Configuration["NORDIC_EVENTS_DOCUMENT_SCHEMA"] is { Length: > 0 } documentSchemaPath)
{
    await using var releaseScope = app.Services.CreateAsyncScope();
    var db = releaseScope.ServiceProvider.GetRequiredService<AppDb>();
    await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(documentSchemaPath));
    app.Logger.LogInformation("Event document schema verified.");
}

app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment()) app.UseExceptionHandler("/Error");
app.UseStatusCodePagesWithReExecute("/status/{0}");
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.MapStaticAssets().AllowAnonymous(); // styles, logos and scripts load on the sign-in page too
app.MapGet("/health", () => Results.Json(new { ok = true, service = "nordic-events-razor", time = DateTime.UtcNow })).AllowAnonymous();
// Old attendee links may still be in event communications.
app.MapGet("/attendee", () => Results.Text(
    "Use your event's existing delegates website. Ask the event team for the link.",
    statusCode: StatusCodes.Status410Gone)).AllowAnonymous();
app.MapRazorPages().WithStaticAssets();

// Event desk (JSON, sent by the desk page's offline queue). Login required like every page; the anti-forgery token
// comes in the RequestVerificationToken header.
var desk = app.MapGroup("/events/{id}/desk").AddEndpointFilter(async (ctx, next) =>
{
    try { await ctx.HttpContext.RequestServices.GetRequiredService<Microsoft.AspNetCore.Antiforgery.IAntiforgery>().ValidateRequestAsync(ctx.HttpContext); }
    catch (Microsoft.AspNetCore.Antiforgery.AntiforgeryValidationException) { return Results.Json(new { error = "The page is out of date - reload the Event desk" }, statusCode: 400); }
    return await next(ctx);
});
desk.MapPost("", async (string id, NordicEvents.Web.Services.DeskService.DeskRequest body, HttpContext http, NordicEvents.Web.Services.DeskService service) =>
{
    var (status, answer) = await service.HandleAsync(id, body, NordicEvents.Web.Security.CurrentUser.From(http.User));
    return Results.Json(answer, NordicEvents.Web.Lib.Json.Options, statusCode: status);
});
desk.MapDelete("/sessions/{sessionId}/attendees/{attendeeId}", async (string id, string sessionId, string attendeeId, HttpContext http, NordicEvents.Web.Services.DeskService service) =>
{
    var (status, answer) = await service.RemoveFromSessionAsync(id, sessionId, attendeeId, NordicEvents.Web.Security.CurrentUser.From(http.User));
    return Results.Json(answer, NordicEvents.Web.Lib.Json.Options, statusCode: status);
});
desk.MapPost("/badges-printed", async (string id, BadgeIds body, HttpContext http, NordicEvents.Web.Services.DeskService service) =>
{
    var (status, answer) = await service.BadgesPrintedAsync(id, body.Ids ?? [], NordicEvents.Web.Security.CurrentUser.From(http.User));
    return Results.Json(answer, NordicEvents.Web.Lib.Json.Options, statusCode: status);
});
app.Run();

// Lets the integration tests start the app (WebApplicationFactory<Program>)
public partial class Program;

record BadgeIds(List<string>? Ids);

static class DotEnv
{
    public static void Load(params string[] paths)
    {
        foreach (var path in paths.Where(File.Exists).Take(1))
            foreach (var line in File.ReadAllLines(path))
            {
                var t = line.Trim();
                if (t.Length == 0 || t.StartsWith('#') || !t.Contains('=')) continue;
                var key = t[..t.IndexOf('=')].Trim();
                var value = t[(t.IndexOf('=') + 1)..].Trim().Trim('"');
                if (Environment.GetEnvironmentVariable(key) is null) Environment.SetEnvironmentVariable(key, value);
            }
    }

    // postgresql://user:pass@host:port/db → an Npgsql connection string (a plain connection string passes through)
    public static string ToNpgsql(string url)
    {
        if (!url.StartsWith("postgres", StringComparison.OrdinalIgnoreCase)) return url;
        var uri = new Uri(url);
        var userInfo = uri.UserInfo.Split(':', 2);
        return new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.Port > 0 ? uri.Port : 5432,
            Username = Uri.UnescapeDataString(userInfo[0]),
            Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : null,
            Database = uri.AbsolutePath.TrimStart('/'),
            SslMode = SslMode.Prefer,
            KeepAlive = 30, // Railway's public proxy drops idle connections
        }.ConnectionString;
    }
}
