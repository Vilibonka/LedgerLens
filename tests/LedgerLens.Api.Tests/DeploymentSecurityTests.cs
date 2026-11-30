using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LedgerLens.Api.Tests;

public sealed class DeploymentSecurityTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task HttpsFrontendAndApiResponsesCarryBrowserSecurityHeaders()
    {
        await using var app = new TestApplication(false);
        using var client = CreateClient(app, "https://ledgerlens.example.test");

        using var frontend = await client.GetAsync("/", Ct);
        var policy = Assert.Single(frontend.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("script-src 'self'", policy);
        Assert.Contains("frame-ancestors 'none'", policy);
        Assert.Contains("form-action 'self'", policy);
        Assert.Equal("DENY", Assert.Single(frontend.Headers.GetValues("X-Frame-Options")));
        Assert.Equal("nosniff", Assert.Single(frontend.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("no-referrer", Assert.Single(frontend.Headers.GetValues("Referrer-Policy")));
        Assert.Equal("max-age=31536000", Assert.Single(frontend.Headers.GetValues("Strict-Transport-Security")));

        using var csrf = await client.GetAsync("/api/v1/auth/csrf", Ct);
        Assert.Equal(HttpStatusCode.OK, csrf.StatusCode);
        var cookie = Assert.Single(csrf.Headers.GetValues("Set-Cookie"));
        Assert.StartsWith("__Host-LedgerLens.Antiforgery=", cookie);
        Assert.Contains("; path=/", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("; secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("; domain=", cookie, StringComparison.OrdinalIgnoreCase);

        using var rejection = await client.GetAsync("/api/v1/auth/me", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, rejection.StatusCode);
        Assert.True(rejection.Headers.CacheControl?.NoStore);
        Assert.Equal(policy, Assert.Single(rejection.Headers.GetValues("Content-Security-Policy")));
    }

    [Fact]
    public async Task DeploymentRequiresHttpsForTheFrontendAndApiWithHealthAvailableOverHttp()
    {
        await using var app = new TestApplication(false);
        using var client = CreateClient(app, "http://ledgerlens.example.test");

        using var frontend = await client.GetAsync("/", Ct);
        using var api = await client.GetAsync("/api/v1/auth/csrf", Ct);
        using var health = await client.GetAsync("/health/live", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, frontend.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, api.StatusCode);
        Assert.True(api.Headers.CacheControl?.NoStore);
        Assert.False(api.Headers.Contains("Strict-Transport-Security"));
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    [Fact]
    public async Task LoopbackHttpRequiresExplicitDevelopmentConfiguration()
    {
        await using var app = new TestApplication(true);
        using var client = CreateClient(app, "http://localhost");
        using var csrf = await client.GetAsync("/api/v1/auth/csrf", Ct);

        Assert.Equal(HttpStatusCode.OK, csrf.StatusCode);
        var cookie = Assert.Single(csrf.Headers.GetValues("Set-Cookie"));
        Assert.StartsWith("LedgerLens.Antiforgery=", cookie);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("; secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.False(csrf.Headers.Contains("Strict-Transport-Security"));

        using var nonLoopback = CreateClient(app, "http://ledgerlens.example.test");
        using var rejection = await nonLoopback.GetAsync("/", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, rejection.StatusCode);
    }

    [Fact]
    public async Task ConfiguredKeyRingEncryptsNewKeysAndRemainsReadableAfterRestart()
    {
        var directory = Directory.CreateTempSubdirectory("ledgerlens-key-test-");
        try
        {
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=LedgerLens fixture", rsa, HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);
            var now = DateTimeOffset.UtcNow;
            using var certificate = request.CreateSelfSigned(now.AddMinutes(-1), now.AddDays(1));
            var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            var certificatePath = Path.Combine(directory.FullName, "fixture.pfx");
            var passwordPath = Path.Combine(directory.FullName, "password");
            var keyPath = Path.Combine(directory.FullName, "keys");
            await File.WriteAllBytesAsync(certificatePath, certificate.Export(X509ContentType.Pfx, password), Ct);
            await File.WriteAllTextAsync(passwordPath, password + "\n", Ct);
            var settings = new Dictionary<string, string?>
            {
                ["LedgerLens:DataProtection:KeyDirectory"] = keyPath,
                ["LedgerLens:DataProtection:CertificatePath"] = certificatePath,
                ["LedgerLens:DataProtection:CertificatePasswordFile"] = passwordPath
            };

            var first = WebApplication.CreateBuilder();
            first.Configuration.AddInMemoryCollection(settings);
            using var firstCertificate = first.ConfigureLedgerLensKeyStorage();
            string ticket;
            await using (var app = first.Build())
                ticket = app.Services.GetDataProtector("fixture-session").Protect("synthetic session");

            var keyFile = Assert.Single(Directory.GetFiles(keyPath, "key-*.xml"));
            var key = XDocument.Load(keyFile);
            Assert.Single(key.Descendants(), element => element.Name.LocalName == "EncryptedKey");
            Assert.DoesNotContain(key.Descendants(), element => element.Name.LocalName == "masterKey");
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                    File.GetUnixFileMode(keyPath));

            var restart = WebApplication.CreateBuilder();
            restart.Configuration.AddInMemoryCollection(settings);
            using var restartCertificate = restart.ConfigureLedgerLensKeyStorage();
            await using var restarted = restart.Build();
            Assert.Equal("synthetic session",
                restarted.Services.GetDataProtector("fixture-session").Unprotect(ticket));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static HttpClient CreateClient(WebApplicationFactory<Program> app, string address)
        => app.CreateClient(new() { BaseAddress = new Uri(address), AllowAutoRedirect = false });

    private sealed class TestApplication(bool localHttp) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AllowedHosts"] = "localhost;ledgerlens.example.test",
                    ["LedgerLens:AllowInsecureLoopbackCookies"] = localHttp.ToString()
                });
            });
        }
    }
}
