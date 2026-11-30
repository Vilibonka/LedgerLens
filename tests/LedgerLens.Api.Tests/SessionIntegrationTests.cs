using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LedgerLens.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LedgerLens.Api.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class SessionIntegrationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task LoginRequiresCsrfAndLogoutRevokesTheIssuedCookie()
    {
        await using var app = new PostgreSqlApplication();
        var account = await app.CreateUserAsync();
        using var browser = app.CreateBrowser();
        using var insecureBrowser = app.CreateClient(new()
        {
            BaseAddress = new Uri("http://localhost"), AllowAutoRedirect = false
        });
        await PostgreSqlApplication.AssertGetAsync(insecureBrowser, "/api/v1/auth/csrf", HttpStatusCode.BadRequest);
        await PostgreSqlApplication.AssertGetAsync(browser, "/api/v1/auth/me", HttpStatusCode.Unauthorized);

        using var missingToken = await PostgreSqlApplication.LoginAsync(browser, account.User, account.Password, csrf: false);
        Assert.Equal(HttpStatusCode.BadRequest, missingToken.StatusCode);
        using var login = await PostgreSqlApplication.CompleteSignInAsync(browser, account);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var header = login.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("__Host-LedgerLens.Session="));
        Assert.Contains("; path=/", header, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("; domain=", header, StringComparison.OrdinalIgnoreCase);
        Assert.True(header.Contains("secure", StringComparison.OrdinalIgnoreCase));
        Assert.True(header.Contains("httponly", StringComparison.OrdinalIgnoreCase));
        Assert.True(header.Contains("samesite=lax", StringComparison.OrdinalIgnoreCase));
        Assert.False(header.Contains("expires=", StringComparison.OrdinalIgnoreCase));
        await PostgreSqlApplication.AssertGetAsync(browser, "/api/v1/auth/me", HttpStatusCode.OK);

        using var rejected = await PostgreSqlApplication.SendAsync(browser, HttpMethod.Post, "/api/v1/auth/logout", csrf: false);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        await PostgreSqlApplication.AssertGetAsync(browser, "/api/v1/auth/me", HttpStatusCode.OK);
        using var logout = await PostgreSqlApplication.SendAsync(browser, HttpMethod.Post, "/api/v1/auth/logout");
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        await PostgreSqlApplication.AssertGetAsync(browser, "/api/v1/auth/me", HttpStatusCode.Unauthorized);

        using var originalSession = app.CreateBrowser(handleCookies: false);
        originalSession.DefaultRequestHeaders.Add("Cookie", header.Split(';')[0]);
        await PostgreSqlApplication.AssertGetAsync(originalSession, "/api/v1/auth/me", HttpStatusCode.Unauthorized);

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        var events = await db.AuditEvents.Where(value => value.ActorId == account.User.Id).OrderBy(value => value.OccurredAt).ToListAsync(Ct);
        Assert.Equal(["session.login", "session.logout", "session.mfa_enrolled"], events.Select(value => value.Action).Order());
        Assert.All(events, value =>
        {
            Assert.Null(value.OrganizationId);
            Assert.Null(value.ResourceId);
            Assert.False(string.IsNullOrWhiteSpace(value.CorrelationId));
        });
        var serialized = System.Text.Json.JsonSerializer.Serialize(events);
        Assert.False(serialized.Contains(account.Password, StringComparison.Ordinal));
        Assert.False(serialized.Contains(header.Split(';')[0], StringComparison.Ordinal));
        Assert.False(serialized.Contains(account.User.Email!, StringComparison.Ordinal));
    }

    [Fact]
    public async Task SessionExpiresWithoutSlidingRenewal()
    {
        await using var app = new PostgreSqlApplication();
        using var browser = app.CreateBrowser();
        await PostgreSqlApplication.SignInAsync(browser, await app.CreateUserAsync());

        app.Clock.Offset = TimeSpan.FromMinutes(20);
        await PostgreSqlApplication.AssertGetAsync(browser, "/api/v1/auth/me", HttpStatusCode.OK);

        app.Clock.Offset = TimeSpan.FromMinutes(31);
        await PostgreSqlApplication.AssertGetAsync(browser, "/api/v1/auth/me", HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task FailedLoginsLockTheAccountAndResponsesDoNotEnumerateUsers()
    {
        await using var app = new PostgreSqlApplication();
        var account = await app.CreateUserAsync();
        using var browser = app.CreateBrowser();
        using var unknown = await PostgreSqlApplication.LoginAsync(browser,
            new() { Email = "unknown-fixture@example.test" }, account.Password);

        var unknownResponse = await unknown.Content.ReadFromJsonAsync<JsonElement>(Ct);

        for (var i = 0; i < 5; i++)
        {
            using var failure = await PostgreSqlApplication.LoginAsync(browser, account.User, Guid.NewGuid().ToString());
            Assert.Equal(HttpStatusCode.Unauthorized, failure.StatusCode);
            var failedResponse = await failure.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.Equal("Invalid email or password.", failedResponse.GetProperty("title").GetString());
            Assert.Equal(unknownResponse.GetProperty("title").GetString(), failedResponse.GetProperty("title").GetString());
            Assert.False(failedResponse.GetRawText().Contains(account.User.Email!, StringComparison.Ordinal));
        }

        using var locked = await PostgreSqlApplication.LoginAsync(browser, account.User, account.Password);
        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        Assert.True(await db.Users.AnyAsync(value => value.Id == account.User.Id && value.LockoutEnd > DateTimeOffset.UtcNow, Ct));
    }

    [Fact]
    public async Task LoginLimiterReturns429AfterTenAttempts()
    {
        await using var app = new PostgreSqlApplication();
        using var browser = app.CreateBrowser();
        for (var i = 0; i < 11; i++)
        {
            using var attempt = await PostgreSqlApplication.LoginAsync(browser,
                new() { Email = $"throttle-{Guid.NewGuid():N}@example.test" }, Guid.NewGuid().ToString());
            Assert.Equal(i == 10 ? HttpStatusCode.TooManyRequests : HttpStatusCode.Unauthorized, attempt.StatusCode);
        }
    }
}
