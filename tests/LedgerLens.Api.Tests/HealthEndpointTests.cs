using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace LedgerLens.Api.Tests;

public sealed class HealthEndpointTests
{
    [Fact]
    public async Task MissingDatabaseConfigurationKeepsLivenessHealthyAndReadinessUnavailable()
    {
        await using var app = CreateApplication();
        using var client = app.CreateClient();
        var cancellationToken = TestContext.Current.CancellationToken;

        await AssertStatusAsync(client, "/health/live", HttpStatusCode.OK, "Healthy", cancellationToken);
        await AssertStatusAsync(client, "/health/ready", HttpStatusCode.ServiceUnavailable, "Unhealthy", cancellationToken);
    }

    [Fact]
    public async Task UnreachablePostgreSqlKeepsLivenessHealthyAndReadinessUnavailable()
    {
        await using var app = CreateApplication("Host=127.0.0.1;Port=1;Database=ledgerlens;Username=ledgerlens;Timeout=1");
        using var client = app.CreateClient();
        var cancellationToken = TestContext.Current.CancellationToken;

        await AssertStatusAsync(client, "/health/ready", HttpStatusCode.ServiceUnavailable, "Unhealthy", cancellationToken);
        await AssertStatusAsync(client, "/health/live", HttpStatusCode.OK, "Healthy", cancellationToken);
    }

    [Fact]
    public async Task DevelopmentOpenApiDocumentsBothHealthEndpoints()
    {
        await using var app = CreateApplication(environment: "Development");
        using var client = app.CreateClient();
        var cancellationToken = TestContext.Current.CancellationToken;

        using var response = await client.GetAsync("/openapi/v1.json", cancellationToken);
        response.EnsureSuccessStatusCode();

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var paths = document.RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/health/live", out _));
        Assert.True(paths.GetProperty("/health/ready").GetProperty("get").GetProperty("responses")
            .TryGetProperty("503", out _));
    }

    [Fact]
    public async Task ProductionKeepsOpenApiDocumentPrivate()
    {
        await using var app = CreateApplication();
        using var client = app.CreateClient(new() { BaseAddress = new Uri("https://localhost") });

        using var response = await client.GetAsync("/openapi/v1.json", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static WebApplicationFactory<Program> CreateApplication(
        string? connectionString = null,
        string environment = "Production") =>
        new TestApplication(connectionString, environment);

    private static async Task AssertStatusAsync(
        HttpClient client,
        string path,
        HttpStatusCode statusCode,
        string status,
        CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(path, cancellationToken);
        Assert.Equal(statusCode, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var property = Assert.Single(body.RootElement.EnumerateObject());
        Assert.Equal("status", property.Name);
        Assert.Equal(status, property.Value.GetString());
    }

    private sealed class TestApplication(string? connectionString, string environment)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(environment);
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:LedgerLens"] = connectionString
                }));
        }
    }
}
