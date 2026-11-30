using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LedgerLens.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static LedgerLens.Api.Tests.PostgreSqlApplication;

namespace LedgerLens.Api.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class MultiFactorIntegrationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Status = "/api/v1/auth/mfa/status";
    private const string Complete = "/api/v1/auth/mfa/complete";
    private const string Recovery = "/api/v1/auth/mfa/recovery";
    private const string Replacement = "/api/v1/auth/mfa/replacement";

    [Fact]
    public async Task EnrollmentGatesFinancialAccessAndRequiresCsrfAndTheAuthenticator()
    {
        await using var app = new PostgreSqlApplication(captureLogs: true);
        var identity = await app.CreateUserAsync();
        var organization = await app.CreateOrganizationAsync(identity.User);
        using var browser = app.CreateBrowser();
        using var step = await LoginAsync(browser, identity.User, identity.Password);
        Assert.Equal(HttpStatusCode.Accepted, step.StatusCode);
        var cookies = step.Headers.GetValues("Set-Cookie").ToArray();
        Assert.DoesNotContain(cookies, cookie => cookie.StartsWith("__Host-LedgerLens.Session="));
        var pending = Assert.Single(cookies, cookie => cookie.StartsWith("__Host-LedgerLens.Pending=")
            && !cookie.StartsWith("__Host-LedgerLens.Pending=;"));
        Assert.All(new[] { "; path=/", "; secure", "; httponly", "; samesite=strict" },
            attribute => Assert.True(pending.Contains(attribute, StringComparison.OrdinalIgnoreCase), $"Missing cookie attribute {attribute}."));
        await AssertGetAsync(browser, "/api/v1/auth/me", HttpStatusCode.Unauthorized);
        await AssertGetAsync(browser, $"/api/v1/organizations/{organization.Id}/members", HttpStatusCode.Unauthorized);
        var key = await ReadKeyAsync(browser);
        using var invalid = await SendAsync(browser, HttpMethod.Post, Complete, new { code = "invalid" });
        Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);
        using var missingCsrf = await SendAsync(browser, HttpMethod.Post, Complete, new { code = app.Code(key) }, csrf: false);
        Assert.Equal(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
        using var completed = await SendAsync(browser, HttpMethod.Post, Complete, new { code = app.Code(key) });
        var recovery = await ReadRecoveryAsync(completed);
        Assert.Equal(10, recovery.Distinct().Count());
        await AssertGetAsync(browser, $"/api/v1/organizations/{organization.Id}/members", HttpStatusCode.OK);
        await AssertGetAsync(browser, Status, HttpStatusCode.Unauthorized);

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        var events = await db.AuditEvents.Where(value => value.ActorId == identity.User.Id).ToListAsync(Ct);
        Assert.Contains(events, value => value.Action == "session.mfa_rejected");
        Assert.Contains(events, value => value.Action == "session.mfa_enrolled");
        var audit = JsonSerializer.Serialize(events);
        Assert.NotEmpty(app.Logs);
        var evidence = string.Join('\n', app.Logs.Append(audit));
        Assert.False(evidence.Contains(key, StringComparison.Ordinal), "A provisioning key was recorded.");
        Assert.False(evidence.Contains(pending.Split(';')[0], StringComparison.Ordinal), "A pending cookie was recorded.");
        Assert.False(recovery.Any(code => evidence.Contains(code, StringComparison.Ordinal)), "A recovery code was recorded.");
    }

    [Fact]
    public async Task ExpiredAndCancelledPendingChallengesCannotComplete()
    {
        await using var app = new PostgreSqlApplication();
        var identity = await app.CreateUserAsync();
        using var browser = app.CreateBrowser();
        using var initial = await LoginAsync(browser, identity.User, identity.Password);
        var original = await ReadKeyAsync(browser);
        app.Clock.Offset = TimeSpan.FromMinutes(6);
        using var expired = await SendAsync(browser, HttpMethod.Post, Complete, new { code = app.Code(original) });
        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
        app.Clock.Offset = TimeSpan.Zero;
        using var restarted = await LoginAsync(browser, identity.User, identity.Password);
        var key = await ReadKeyAsync(browser);
        Assert.True(original != key, "Restarting the challenge must issue a new key.");
        using var cancelled = await SendAsync(browser, HttpMethod.Post, "/api/v1/auth/mfa/cancel");
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        using var rejected = await SendAsync(browser, HttpMethod.Post, Complete, new { code = app.Code(key) });
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
    }

    [Fact]
    public async Task ExpiredTotpFailsAndRepeatedFactorFailuresLockTheAccount()
    {
        await using var app = new PostgreSqlApplication();
        var identity = await app.CreateUserAsync();
        using var enrollment = app.CreateBrowser();
        await SignInAsync(enrollment, identity);
        using var browser = app.CreateBrowser();
        using var step = await LoginAsync(browser, identity.User, identity.Password);
        var key = identity.AuthenticatorKey!;
        var now = app.AuthenticatorClock.GetUtcNow().UtcDateTime;
        foreach (var offset in new[] { -30, 30 })
        {
            using var outside = await SendAsync(browser, HttpMethod.Post, Complete,
                new { code = Code(key, now.AddSeconds(offset)) });
            Assert.Equal(HttpStatusCode.Unauthorized, outside.StatusCode);
        }
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var wrong = await SendAsync(browser, HttpMethod.Post, Complete, new { code = "abc" });
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }
        using var locked = await LoginAsync(browser, identity.User, identity.Password);
        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
    }

    [Fact]
    public async Task AnAcceptedTotpCannotBeUsedAgainAcrossChallengesOrSecurityChanges()
    {
        await using var app = new PostgreSqlApplication();
        var identity = await app.CreateUserAsync();
        using var owner = app.CreateBrowser();
        using var enrolled = await CompleteSignInAsync(owner, identity);
        Assert.Equal(HttpStatusCode.OK, enrolled.StatusCode);
        var key = identity.AuthenticatorKey!;
        var code = app.Code(key);

        using var nextBrowser = app.CreateBrowser();
        using var nextStep = await LoginAsync(nextBrowser, identity.User, identity.Password);
        Assert.Equal(HttpStatusCode.Accepted, nextStep.StatusCode);
        using var reused = await SendAsync(nextBrowser, HttpMethod.Post, Complete, new { code });
        Assert.Equal(HttpStatusCode.Unauthorized, reused.StatusCode);
        using var rejected = await SendAsync(owner, HttpMethod.Post, Recovery, new { identity.Password, code });
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        await AssertGetAsync(nextBrowser, "/api/v1/auth/me", HttpStatusCode.Unauthorized);

        app.AuthenticatorClock.Offset = TimeSpan.FromSeconds(30);
        using var accepted = await SendAsync(nextBrowser, HttpMethod.Post, Complete, new { code = app.Code(key) });
        Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);

        app.AuthenticatorClock.Offset = TimeSpan.Zero;
        using var lastBrowser = app.CreateBrowser();
        using var lastStep = await LoginAsync(lastBrowser, identity.User, identity.Password);
        using var earlierStep = await SendAsync(lastBrowser, HttpMethod.Post, Complete, new { code });
        Assert.Equal(HttpStatusCode.Unauthorized, earlierStep.StatusCode);
    }

    [Fact]
    public async Task ExistingAuthenticatorEntersTheSingleUsePolicyWithoutReenrollment()
    {
        await using var app = new PostgreSqlApplication();
        var identity = await app.CreateUserAsync();
        await using var scope = app.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var existing = (await users.FindByIdAsync(identity.User.Id.ToString()))!;
        Assert.True((await users.ResetAuthenticatorKeyAsync(existing)).Succeeded);
        Assert.True((await users.SetTwoFactorEnabledAsync(existing, true)).Succeeded);
        var code = app.Code((await users.GetAuthenticatorKeyAsync(existing))!);

        using var browser = app.CreateBrowser();
        using var begin = await LoginAsync(browser, identity.User, identity.Password);
        Assert.Equal(HttpStatusCode.Accepted, begin.StatusCode);
        var state = await browser.GetFromJsonAsync<JsonElement>(Status, Ct);
        Assert.Equal("verify", state.GetProperty("step").GetString());
        Assert.False(state.TryGetProperty("key", out _));
        using var complete = await SendAsync(browser, HttpMethod.Post, Complete, new { code });
        Assert.Equal(HttpStatusCode.NoContent, complete.StatusCode);
        await AssertGetAsync(browser, "/api/v1/auth/me", HttpStatusCode.OK);
    }

    [Fact]
    public async Task RecoveryCodeIsSingleUseAndRegenerationRevokesOtherSessions()
    {
        await using var app = new PostgreSqlApplication();
        var identity = await app.CreateUserAsync();
        using var first = app.CreateBrowser();
        using var enrolled = await CompleteSignInAsync(first, identity);
        var codes = await ReadRecoveryAsync(enrolled);
        using var second = app.CreateBrowser();
        using var step = await LoginAsync(second, identity.User, identity.Password);
        using var used = await SendAsync(second, HttpMethod.Post, Complete, new { code = codes[0], recovery = true });
        Assert.Equal(HttpStatusCode.NoContent, used.StatusCode);
        using var third = app.CreateBrowser();
        using var thirdStep = await LoginAsync(third, identity.User, identity.Password);
        using var reused = await SendAsync(third, HttpMethod.Post, Complete, new { code = codes[0], recovery = true });
        Assert.Equal(HttpStatusCode.Unauthorized, reused.StatusCode);

        app.AuthenticatorClock.Offset = TimeSpan.FromSeconds(30);
        using var regenerated = await SendAsync(second, HttpMethod.Post, Recovery,
            new { password = identity.Password, code = app.Code(identity.AuthenticatorKey!) });
        var newCodes = await ReadRecoveryAsync(regenerated);
        Assert.False(newCodes.Intersect(codes).Any(), "Regeneration must invalidate and replace the recovery set.");
        await AssertGetAsync(first, "/api/v1/auth/me", HttpStatusCode.Unauthorized);
        await AssertGetAsync(second, "/api/v1/auth/me", HttpStatusCode.OK);
        using var newStep = await LoginAsync(third, identity.User, identity.Password);
        using var old = await SendAsync(third, HttpMethod.Post, Complete, new { code = codes[1], recovery = true });
        Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);
        using var accepted = await SendAsync(third, HttpMethod.Post, Complete, new { code = newCodes[0], recovery = true });
        Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
    }

    [Fact]
    public async Task NewAndMigratedRecoveryCodesAreSaltedAndRemainUsableOnlyOnce()
    {
        await using var app = new PostgreSqlApplication();
        var identity = await app.CreateUserAsync();
        var peerIdentity = await app.CreateUserAsync();
        using var initial = app.CreateBrowser();
        using var enrollment = await CompleteSignInAsync(initial, identity);
        var codes = await ReadRecoveryAsync(enrollment);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByIdAsync(identity.User.Id.ToString()))!;
            var tokens = await users.GetAuthenticationTokenAsync(user, RecoveryCodeUserStore.RecoveryProvider,
                RecoveryCodeUserStore.RecoveryToken);
            AssertProtected(tokens, codes);

            var peer = (await users.FindByIdAsync(peerIdentity.User.Id.ToString()))!;
            foreach (var subject in new[] { user, peer })
            {
                Assert.True((await users.SetAuthenticationTokenAsync(subject, RecoveryCodeUserStore.RecoveryProvider,
                    RecoveryCodeUserStore.RecoveryToken, string.Join(';', codes))).Succeeded);
            }
        }
        async Task<Dictionary<Guid, string?>> StoredSetsAsync()
        {
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
            return await db.Set<IdentityUserToken<Guid>>()
                .Where(token => token.LoginProvider == RecoveryCodeUserStore.RecoveryProvider
                    && token.Name == RecoveryCodeUserStore.RecoveryToken
                    && (token.UserId == identity.User.Id || token.UserId == peerIdentity.User.Id))
                .ToDictionaryAsync(token => token.UserId, token => token.Value, Ct);
        }

        var connection = Environment.GetEnvironmentVariable("LEDGERLENS_TEST_MIGRATOR_CONNECTION");
        Assert.False(string.IsNullOrWhiteSpace(connection));
        await using var migrator = new PostgreSqlApplication(connection);
        Assert.Equal(0, await OperatorCommands.RunAsync(migrator.Services, ["migrate"]));
        var beforeRetry = await StoredSetsAsync();
        AssertProtected(beforeRetry[identity.User.Id], codes);
        AssertProtected(beforeRetry[peerIdentity.User.Id], codes);
        Assert.False(beforeRetry[identity.User.Id] == beforeRetry[peerIdentity.User.Id],
            "Independent salts must produce different hashes for identical codes.");
        Assert.Equal(0, await OperatorCommands.RunAsync(migrator.Services, ["migrate"]));
        var afterRetry = await StoredSetsAsync();
        Assert.True(beforeRetry[identity.User.Id] == afterRetry[identity.User.Id],
            "Rerunning the upgrade must preserve protected recovery codes.");

        using var browser = app.CreateBrowser();
        using var begin = await LoginAsync(browser, identity.User, identity.Password);
        Assert.Equal(HttpStatusCode.Accepted, begin.StatusCode);
        using var accepted = await SendAsync(browser, HttpMethod.Post, Complete, new { code = codes[0], recovery = true });
        Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);

        using var retry = app.CreateBrowser();
        using var next = await LoginAsync(retry, identity.User, identity.Password);
        using var denied = await SendAsync(retry, HttpMethod.Post, Complete, new { code = codes[0], recovery = true });
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
    }

    [Fact]
    public async Task ReplacementRequiresCurrentCredentialsAndKeepsTheOldAuthenticatorUntilConfirmed()
    {
        await using var app = new PostgreSqlApplication();
        var identity = await app.CreateUserAsync();
        using var owner = app.CreateBrowser();
        using var enrolled = await CompleteSignInAsync(owner, identity);
        var originalCodes = await ReadRecoveryAsync(enrolled);
        var oldKey = identity.AuthenticatorKey!;
        using var otherSession = app.CreateBrowser();
        await SignInAsync(otherSession, identity);
        app.AuthenticatorClock.Offset = TimeSpan.FromSeconds(30);
        using var anonymous = app.CreateBrowser();
        using var denied = await SendAsync(anonymous, HttpMethod.Post, Replacement,
            new { password = identity.Password, code = app.Code(oldKey) });
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var invalid = await SendAsync(owner, HttpMethod.Post, Replacement,
            new { password = "invalid", code = app.Code(oldKey) });
        Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);
        using var started = await SendAsync(owner, HttpMethod.Post, Replacement,
            new { password = identity.Password, code = app.Code(oldKey) });
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var newKey = await ReadKeyAsync(owner);
        Assert.True(oldKey != newKey, "Replacement must propose a distinct key.");
        using var scope = app.Services.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await manager.FindByIdAsync(identity.User.Id.ToString());
        Assert.True(oldKey == await manager.GetAuthenticatorKeyAsync(user!), "The active key changed before confirmation.");
        await AssertGetAsync(otherSession, "/api/v1/auth/me", HttpStatusCode.OK);
        using var completed = await SendAsync(owner, HttpMethod.Post, Complete, new { code = app.Code(newKey) });
        Assert.False((await ReadRecoveryAsync(completed)).Intersect(originalCodes).Any(), "Replacement must rotate recovery codes.");
        await AssertGetAsync(otherSession, "/api/v1/auth/me", HttpStatusCode.Unauthorized);
        using var pending = await LoginAsync(otherSession, identity.User, identity.Password);
        using var oldRecovery = await SendAsync(otherSession, HttpMethod.Post, Complete, new { code = originalCodes[^1], recovery = true });
        Assert.Equal(HttpStatusCode.Unauthorized, oldRecovery.StatusCode);
        app.AuthenticatorClock.Offset = TimeSpan.FromSeconds(60);
        using var newTotp = await SendAsync(otherSession, HttpMethod.Post, Complete, new { code = app.Code(newKey) });
        Assert.Equal(HttpStatusCode.NoContent, newTotp.StatusCode);
    }

    [Fact]
    public async Task PendingEndpointsAreRateLimited()
    {
        await using var app = new PostgreSqlApplication();
        using var browser = app.CreateBrowser();
        for (var attempt = 0; attempt < 31; attempt++)
            await AssertGetAsync(browser, Status, attempt < 30 ? HttpStatusCode.Unauthorized : HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task PendingEnrollmentIsBoundToTheAccountAndBrowser()
    {
        await using var app = new PostgreSqlApplication();
        var first = await app.CreateUserAsync();
        var second = await app.CreateUserAsync();
        using var firstBrowser = app.CreateBrowser();
        using var secondBrowser = app.CreateBrowser();
        using var firstStep = await LoginAsync(firstBrowser, first.User, first.Password);
        await AssertGetAsync(secondBrowser, Status, HttpStatusCode.Unauthorized);
        var firstKey = await ReadKeyAsync(firstBrowser);
        using var secondStep = await LoginAsync(secondBrowser, second.User, second.Password);
        var secondKey = await ReadKeyAsync(secondBrowser);
        var now = app.AuthenticatorClock.GetUtcNow().UtcDateTime;
        var secondWindow = Enumerable.Range(-3, 7).Select(offset => Code(secondKey, now.AddSeconds(offset * 30))).ToHashSet();
        var firstCode = Enumerable.Range(-1, 3).Select(offset => Code(firstKey, now.AddSeconds(offset * 30)))
            .First(code => !secondWindow.Contains(code));
        using var wrongAccount = await SendAsync(secondBrowser, HttpMethod.Post, Complete, new { code = firstCode });
        Assert.Equal(HttpStatusCode.Unauthorized, wrongAccount.StatusCode);
        await AssertGetAsync(firstBrowser, "/api/v1/auth/me", HttpStatusCode.Unauthorized);
        using var correct = await SendAsync(secondBrowser, HttpMethod.Post, Complete, new { code = app.Code(secondKey) });
        Assert.Equal(HttpStatusCode.OK, correct.StatusCode);
        var session = await secondBrowser.GetFromJsonAsync<JsonElement>("/api/v1/auth/me", Ct);
        Assert.Equal(second.User.Id, session.GetProperty("id").GetGuid());
    }

    private static async Task<string> ReadKeyAsync(HttpClient browser) =>
        (await browser.GetFromJsonAsync<JsonElement>(Status, Ct)).GetProperty("key").GetString()!;

    private static async Task<string[]> ReadRecoveryAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return body.GetProperty("recoveryCodes").EnumerateArray().Select(code => code.GetString()!).ToArray();
    }

    private static void AssertProtected(string? token, string[] codes)
    {
        Assert.NotNull(token);
        Assert.Equal(codes.Length, token.Split(';').Length);
        Assert.True(token.Split(';').All(value => value.StartsWith("pbkdf2:", StringComparison.Ordinal)),
            "Each recovery code must be stored as a protected value.");
        Assert.False(codes.Any(code => token.Contains(code, StringComparison.Ordinal)), "A raw recovery code was stored.");
    }
}
