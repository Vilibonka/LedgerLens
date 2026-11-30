using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LedgerLens.Domain;
using LedgerLens.Infrastructure;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OtpNet;
using Xunit;

namespace LedgerLens.Api.Tests;

internal sealed class PostgreSqlApplication(string? connectionOverride = null, bool captureLogs = false) : WebApplicationFactory<Program>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public TestClock Clock { get; } = new();
    public TestClock ImportClock { get; } = new();
    public TestClock AuthenticatorClock { get; } = new(DateTimeOffset.UtcNow);
    public ConcurrentQueue<string> Logs { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var connection = connectionOverride ?? Environment.GetEnvironmentVariable("LEDGERLENS_TEST_CONNECTION");
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("Set LEDGERLENS_TEST_CONNECTION to the migrated disposable PostgreSQL database.");

        builder.UseEnvironment("Production");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { ["ConnectionStrings:LedgerLens"] = connection }));
        builder.ConfigureTestServices(services =>
        {
            if (captureLogs)
                services.AddSingleton<ILoggerProvider>(new CollectingLogger(Logs));
            services.AddSingleton<TimeProvider>(ImportClock);
            services.AddKeyedSingleton<TimeProvider>(MultiFactorAuthentication.ClockKey, AuthenticatorClock);
            services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme,
                options => options.TimeProvider = Clock);
            services.PostConfigure<CookieAuthenticationOptions>(MultiFactorAuthentication.PendingScheme,
                options => options.TimeProvider = Clock);
        });
    }

    public HttpClient CreateBrowser(bool handleCookies = true) => CreateClient(new()
    {
        BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = handleCookies
    });

    public async Task<TestIdentity> CreateUserAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        var email = $"fixture-{Guid.NewGuid():N}@example.test";
        var password = Guid.NewGuid().ToString("N") + "A9!";
        var user = new ApplicationUser { Id = Guid.NewGuid(), Email = email, UserName = email };
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.True((await manager.CreateAsync(user, password)).Succeeded);
        return new(user, password, AuthenticatorClock);
    }

    public async Task<Organization> CreateOrganizationAsync(ApplicationUser administrator)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        var organization = new Organization { Slug = $"fixture-{Guid.NewGuid():N}", Name = "Synthetic organization" };
        db.Organizations.Add(organization);
        db.Memberships.Add(new()
        {
            OrganizationId = organization.Id, UserId = administrator.Id, Role = OrganizationRole.Administrator
        });
        await db.SaveChangesAsync(Ct);
        return organization;
    }

    public static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path,
        object? body = null, bool csrf = true)
    {
        using var request = new HttpRequestMessage(method, path);
        if (csrf)
        {
            request.Headers.Add("X-CSRF-TOKEN", await VerificationTokenAsync(client));
        }
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return await client.SendAsync(request, Ct);
    }

    public static async Task<string> VerificationTokenAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/api/v1/auth/csrf", Ct);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return json.GetProperty("token").GetString()!;
    }

    public static Task<HttpResponseMessage> LoginAsync(HttpClient client, ApplicationUser user, string password, bool csrf = true)
        => SendAsync(client, HttpMethod.Post, "/api/v1/auth/login", new { user.Email, password }, csrf);

    public static async Task SignInAsync(HttpClient client, TestIdentity identity)
    {
        using var response = await CompleteSignInAsync(client, identity);
        Assert.True(response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.OK);
    }

    public static async Task<HttpResponseMessage> CompleteSignInAsync(HttpClient client, TestIdentity identity)
    {
        using var start = await LoginAsync(client, identity.User, identity.Password);
        Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);
        var challenge = await client.GetFromJsonAsync<JsonElement>("/api/v1/auth/mfa/status", Ct);
        if (challenge.GetProperty("step").GetString() != "enroll")
            return await SendAsync(client, HttpMethod.Post, "/api/v1/auth/mfa/complete",
                new { code = identity.RecoveryCodes.Dequeue(), recovery = true });

        identity.AuthenticatorKey = challenge.GetProperty("key").GetString();
        var response = await SendAsync(client, HttpMethod.Post, "/api/v1/auth/mfa/complete",
            new { code = Code(identity.AuthenticatorKey!, identity.Clock.GetUtcNow().UtcDateTime) });
        if (response.IsSuccessStatusCode)
        {
            using var enrollment = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
            foreach (var code in enrollment.RootElement.GetProperty("recoveryCodes").EnumerateArray())
                identity.RecoveryCodes.Enqueue(code.GetString()!);
        }
        return response;
    }

    public string Code(string key) => Code(key, AuthenticatorClock.GetUtcNow().UtcDateTime);

    public static string Code(string key, DateTime timestamp) =>
        new Totp(Base32Encoding.ToBytes(key)).ComputeTotp(timestamp);

    public static async Task AssertGetAsync(HttpClient client, string path, HttpStatusCode expected)
    {
        using var response = await client.GetAsync(path, Ct);
        Assert.Equal(expected, response.StatusCode);
    }

    private sealed class CollectingLogger(ConcurrentQueue<string> messages) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public bool IsEnabled(LogLevel logLevel) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => messages.Enqueue(formatter(state, exception));
    }

    public sealed class TestClock(DateTimeOffset? fixedUtcNow = null) : TimeProvider
    {
        public TimeSpan Offset { private get; set; }
        public bool ExpireReconciliationEvaluation { private get; set; }
        public override DateTimeOffset GetUtcNow() => (fixedUtcNow ?? DateTimeOffset.UtcNow) + Offset;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (!ExpireReconciliationEvaluation || dueTime != LedgerLens.Domain.Reconciliation.SubsetMatching.OperationalTimeout)
                return base.CreateTimer(callback, state, dueTime, period);

            callback(state);
            return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }
}

internal sealed record TestIdentity(ApplicationUser User, string Password, TimeProvider Clock)
{
    public string? AuthenticatorKey { get; set; }
    public Queue<string> RecoveryCodes { get; } = new();
}
