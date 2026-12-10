using Microsoft.AspNetCore.DataProtection;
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
// Sign-in and form keys live in the database, so logins and open forms survive a redeploy
builder.Services.AddDataProtection().SetApplicationName("nordic-events-razor");
builder.Services.Configure<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>(o =>
    o.XmlRepository = new NordicEvents.Web.Security.DbKeyRepository(DotEnv.ToNpgsql(databaseUrl)));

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
    o.Events.OnValidatePrincipal = NordicEvents.Web.Security.SessionCheck.ValidateAsync;
    // Signing in always lands on the Dashboard, so the login link carries no "return to" page
    o.Events.OnRedirectToLogin = ctx =>
    {
        var url = ctx.Request.PathBase + "/login";
        if (ctx.Request.Headers.XRequestedWith == "XMLHttpRequest") { ctx.Response.Headers.Location = url; ctx.Response.StatusCode = 401; }
        else ctx.Response.Redirect(url);
        return Task.CompletedTask;
    };
});
// Login is required on every page unless the page says [AllowAnonymous]
builder.Services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
builder.Services.AddScoped<NordicEvents.Web.Services.EventWriter>();
builder.Services.AddScoped<NordicEvents.Web.Services.AccessWriter>();
builder.Services.AddScoped<NordicEvents.Web.Services.TaskService>();
builder.Services.AddScoped<NordicEvents.Web.Services.MaterialsService>();
builder.Services.AddScoped<NordicEvents.Web.Records.RecordService>();
builder.Services.AddScoped<NordicEvents.Web.Services.Guides.GuideService>();
// Catalogue items, pictures and stock counts come from the Design & Marketing Hub (DESIGN_HUB_URL; Services/DesignHub)
builder.Services.AddSingleton<NordicEvents.Web.Services.DesignHub.HubPullStatus>();
builder.Services.AddSingleton<NordicEvents.Web.Services.DesignHub.HubPictures>();
builder.Services.AddScoped<NordicEvents.Web.Services.DesignHub.HubCatalogueSync>();
builder.Services.AddHostedService<NordicEvents.Web.Services.DesignHub.HubCataloguePuller>();
builder.Services.AddRazorPages(o => { o.Conventions.AddPageRoute("/Events/Edit", "/events/new"); o.Conventions.AddPageRoute("/Speakers/Edit", "/speakers/new");
    o.Conventions.AddPageRoute("/Suppliers/Edit", "/suppliers/new");
    o.Conventions.AddPageRoute("/Suppliers/Edit", "/venues/new");
    o.Conventions.AddPageRoute("/Suppliers/Edit", "/venues/{id}/edit");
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
if (builder.Configuration["NORDIC_EVENTS_DOCUMENT_SCHEMA"] is { Length: > 0 } documentSchemaPath)
{
    await using var releaseScope = app.Services.CreateAsyncScope();
    var db = releaseScope.ServiceProvider.GetRequiredService<AppDb>();
    await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(documentSchemaPath));
    app.Logger.LogInformation("Event document schema verified.");
}
if (builder.Configuration["NORDIC_EVENTS_GUIDE_SCHEMA"] is { Length: > 0 } guideSchemaPath)
{
    await using var releaseScope = app.Services.CreateAsyncScope();
    var db = releaseScope.ServiceProvider.GetRequiredService<AppDb>();
    await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(guideSchemaPath));
    app.Logger.LogInformation("Event guide schema verified.");
}
if (builder.Configuration["NORDIC_EVENTS_OFFER_SCHEMA"] is { Length: > 0 } offerSchemaPath)
{
    await using var releaseScope = app.Services.CreateAsyncScope();
    var db = releaseScope.ServiceProvider.GetRequiredService<AppDb>();
    await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(offerSchemaPath));
    app.Logger.LogInformation("Offer sheet schema verified.");
}

if (builder.Configuration["NORDIC_EVENTS_BOX_SCHEMA"] is { Length: > 0 } boxSchemaPath)
{
    await using var releaseScope = app.Services.CreateAsyncScope();
    var db = releaseScope.ServiceProvider.GetRequiredService<AppDb>();
    await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(boxSchemaPath));
    app.Logger.LogInformation("Box contents schema verified.");
}

app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment()) app.UseExceptionHandler("/Error");
app.UseStatusCodePagesWithReExecute("/status/{0}");
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.MapStaticAssets().AllowAnonymous(); // styles, logos and scripts load on the sign-in page too
app.MapGet("/health", () => Results.Json(new { ok = true, service = "nordic-events-razor", time = DateTime.UtcNow })).AllowAnonymous();
app.MapRazorPages().WithStaticAssets();
// Catalogue pictures the Design & Marketing Hub keeps inside its files (login required, like every page)
app.MapGet(NordicEvents.Web.Services.DesignHub.HubPictures.Prefix + "{sku}/{side:int}", async (string sku, int side, NordicEvents.Web.Services.DesignHub.HubPictures pictures, HttpContext http) =>
{
    try { await pictures.FillAsync(NordicEvents.Web.Services.DesignHub.HubSettings.FromEnvironment(), http.RequestAborted); }
    catch (Exception e) when (e is NordicEvents.Web.Services.DesignHub.HubUnavailable or HttpRequestException or TaskCanceledException) { }
    if (pictures.Get(sku, side) is not { } p) return Results.NotFound();
    http.Response.Headers.CacheControl = "private, max-age=86400"; // the link changes when the picture does
    return Results.Bytes(p.Bytes, p.ContentType);
});

app.Run();

// Lets the integration tests start the app (WebApplicationFactory<Program>)
public partial class Program;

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
