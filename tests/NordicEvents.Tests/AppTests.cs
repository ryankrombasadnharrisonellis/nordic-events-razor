using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;

namespace NordicEvents.Tests;

// The app itself, without a database round trip: health, login required everywhere, safe logout
public class AppTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public AppTests(WebApplicationFactory<Program> factory)
    {
        // Startup needs a connection string, not a connection: these requests never reach the database
        Environment.SetEnvironmentVariable("DATABASE_URL", Environment.GetEnvironmentVariable("DATABASE_URL") ?? "Host=localhost;Database=unused");
        _factory = factory;
    }

    private HttpClient Client() => _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    [Fact] public async Task HealthIsOpen()
    {
        var r = await Client().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("nordic-events-razor", await r.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/events")]
    [InlineData("/events/anything?tab=attendees")]
    public async Task EveryPageNeedsALogin(string path)
    {
        var r = await Client().GetAsync(path);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        // Plain /login: signing in always lands on the Dashboard, so no "return to" page is carried
        Assert.Equal("/login", r.Headers.Location!.OriginalString);
    }

    [Fact] public async Task LoginPageIsOpenAndBranded()
    {
        var html = await (await Client().GetAsync("/login")).Content.ReadAsStringAsync();
        Assert.Contains("Sign in to", html);
        Assert.Contains("/brand/nordic-dnalife.png", html);
        Assert.Contains("__RequestVerificationToken", html);
    }

    // The sign-in page needs its styles and logo before anyone is logged in
    [Theory]
    [InlineData("/css/app.css", "text/css")]
    [InlineData("/css/tokens.css", "text/css")]
    [InlineData("/brand/nordic-dnalife.png", "image/png")]
    public async Task StylesAndLogosLoadWithoutLogin(string path, string type)
    {
        var r = await Client().GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(type, r.Content.Headers.ContentType?.MediaType);
    }

    [Fact] public async Task PostsWithoutTheFormTokenAreRefused()
    {
        // Not signed in: the login page comes back with a fresh form and says why, instead of a bare 400
        var r = await Client().PostAsync("/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["Username"] = "demo", ["Password"] = "demo1234" }));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.False(r.Headers.Contains("Set-Cookie") && r.Headers.GetValues("Set-Cookie").Any(c => c.StartsWith("nge_razor_session")));
        Assert.Contains("This login page had expired", await r.Content.ReadAsStringAsync());
    }
}
