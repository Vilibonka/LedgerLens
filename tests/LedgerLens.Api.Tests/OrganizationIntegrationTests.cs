using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LedgerLens.Domain;
using LedgerLens.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LedgerLens.Api.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class OrganizationIntegrationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RolesAreOrganizationScopedAndChangesApplyToCurrentSessions()
    {
        await using var app = new PostgreSqlApplication();
        var administrator = await app.CreateUserAsync();
        var ownerB = await app.CreateUserAsync();
        var analyst = await app.CreateUserAsync();
        var reviewer = await app.CreateUserAsync();
        var auditor = await app.CreateUserAsync();
        var organizationA = await app.CreateOrganizationAsync(administrator.User);
        var organizationB = await app.CreateOrganizationAsync(ownerB.User);
        var pathA = $"/api/v1/organizations/{organizationA.Id}";
        var pathB = $"/api/v1/organizations/{organizationB.Id}";
        using var adminBrowser = app.CreateBrowser();
        using var ownerBrowser = app.CreateBrowser();
        using var analystBrowser = app.CreateBrowser();
        using var reviewerBrowser = app.CreateBrowser();
        using var auditorBrowser = app.CreateBrowser();
        await PostgreSqlApplication.SignInAsync(adminBrowser, administrator);
        await PostgreSqlApplication.SignInAsync(ownerBrowser, ownerB);
        await PostgreSqlApplication.SignInAsync(analystBrowser, analyst);
        await PostgreSqlApplication.SignInAsync(reviewerBrowser, reviewer);
        await PostgreSqlApplication.SignInAsync(auditorBrowser, auditor);

        using var missingToken = await PostgreSqlApplication.SendAsync(adminBrowser, HttpMethod.Post,
            pathA + "/bank-accounts", AccountPayload(), csrf: false);
        Assert.Equal(HttpStatusCode.BadRequest, missingToken.StatusCode);
        var accountA = await CreateAccountAsync(adminBrowser, pathA);
        var accountB = await CreateAccountAsync(ownerBrowser, pathB);
        using var crossWrite = await PostgreSqlApplication.SendAsync(adminBrowser, HttpMethod.Post, pathB + "/bank-accounts", AccountPayload());
        Assert.Equal(HttpStatusCode.NotFound, crossWrite.StatusCode);
        using var duplicate = await PostgreSqlApplication.SendAsync(adminBrowser, HttpMethod.Post, pathA + "/bank-accounts", AccountPayload());
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        await AssignAsync(adminBrowser, pathA, analyst.User.Id, "FinanceAnalyst", HttpStatusCode.NoContent);
        await AssignAsync(adminBrowser, pathA, reviewer.User.Id, "Reviewer", HttpStatusCode.NoContent);
        await AssignAsync(adminBrowser, pathA, auditor.User.Id, "Auditor", HttpStatusCode.NoContent);
        await AssignAsync(ownerBrowser, pathB, analyst.User.Id, "Reviewer", HttpStatusCode.NoContent);
        await AssignAsync(analystBrowser, pathA, analyst.User.Id, "Administrator", HttpStatusCode.Forbidden);
        await AssignAsync(adminBrowser, pathA, analyst.User.Id, "Administrator", HttpStatusCode.BadRequest);
        await AssignAsync(adminBrowser, pathA, administrator.User.Id, "Reviewer", HttpStatusCode.Forbidden);

        var invoiceA = await CreateInvoiceAsync(app, organizationA.Id);
        var invoiceB = await CreateInvoiceAsync(app, organizationB.Id);
        var bankTransactionA = await CreateTransactionAsync(app, organizationA.Id, accountA);
        var bankTransactionB = await CreateTransactionAsync(app, organizationB.Id, accountB);
        await PostgreSqlApplication.AssertGetAsync(adminBrowser, pathA + "/members", HttpStatusCode.OK);
        await PostgreSqlApplication.AssertGetAsync(adminBrowser, pathA + "/invoices", HttpStatusCode.Forbidden);
        await PostgreSqlApplication.AssertGetAsync(reviewerBrowser, pathA + $"/invoices/{invoiceA}", HttpStatusCode.OK);
        await PostgreSqlApplication.AssertGetAsync(reviewerBrowser, pathA + "/members", HttpStatusCode.Forbidden);
        await PostgreSqlApplication.AssertGetAsync(reviewerBrowser, pathB + "/bank-accounts", HttpStatusCode.NotFound);
        await PostgreSqlApplication.AssertGetAsync(analystBrowser, pathA + $"/bank-accounts/{accountB}", HttpStatusCode.NotFound);
        await PostgreSqlApplication.AssertGetAsync(analystBrowser, pathA + $"/invoices/{invoiceB}", HttpStatusCode.NotFound);
        await PostgreSqlApplication.AssertGetAsync(analystBrowser, pathA + $"/bank-transactions/{bankTransactionA}", HttpStatusCode.OK);
        await PostgreSqlApplication.AssertGetAsync(analystBrowser, pathA + $"/bank-transactions/{bankTransactionB}", HttpStatusCode.NotFound);
        await PostgreSqlApplication.AssertGetAsync(auditorBrowser, pathA + "/audit", HttpStatusCode.OK);
        using var deniedWrite = await PostgreSqlApplication.SendAsync(auditorBrowser, HttpMethod.Post, pathA + "/bank-accounts", AccountPayload());
        Assert.Equal(HttpStatusCode.Forbidden, deniedWrite.StatusCode);

        var accounts = await analystBrowser.GetFromJsonAsync<JsonElement[]>(pathA + "/bank-accounts", Ct);
        Assert.Equal(accountA, Assert.Single(accounts!).GetProperty("id").GetGuid());
        var invoices = await analystBrowser.GetFromJsonAsync<JsonElement[]>(pathA + "/invoices", Ct);
        Assert.Equal(invoiceA, Assert.Single(invoices!).GetProperty("id").GetGuid());
        Assert.Equal("12345", invoices![0].GetProperty("payableMinor").GetString());
        var transactions = await analystBrowser.GetFromJsonAsync<JsonElement[]>(pathA + "/bank-transactions", Ct);
        Assert.Equal(bankTransactionA, Assert.Single(transactions!).GetProperty("id").GetGuid());
        Assert.Equal("-999", transactions![0].GetProperty("amountMinor").GetString());
        var memberships = await analystBrowser.GetFromJsonAsync<JsonElement[]>("/api/v1/organizations", Ct);
        Assert.Equal(2, memberships!.Length);
        Assert.Contains(memberships, value => value.GetProperty("id").GetGuid() == organizationB.Id && value.GetProperty("role").GetString() == "Reviewer");

        var events = await auditorBrowser.GetFromJsonAsync<JsonElement[]>(pathA + "/audit", Ct);
        Assert.All(events!, value => Assert.Equal(organizationA.Id, value.GetProperty("organizationId").GetGuid()));
        var creation = Assert.Single(events!, value => value.GetProperty("action").GetString() == "bank_account.created");
        Assert.Equal(administrator.User.Id, creation.GetProperty("actorId").GetGuid());
        Assert.Equal(accountA, creation.GetProperty("resourceId").GetGuid());
        Assert.False(string.IsNullOrWhiteSpace(creation.GetProperty("correlationId").GetString()));
        Assert.Contains(events!, value => value.GetProperty("action").GetString() == "membership.assigned"
            && value.GetProperty("actorId").GetGuid() == administrator.User.Id);

        using var revoked = await PostgreSqlApplication.SendAsync(adminBrowser, HttpMethod.Delete, pathA + $"/members/{analyst.User.Id}");
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        await PostgreSqlApplication.AssertGetAsync(analystBrowser, pathA + "/invoices", HttpStatusCode.NotFound);
        await PostgreSqlApplication.AssertGetAsync(analystBrowser, pathB + $"/invoices/{invoiceB}", HttpStatusCode.OK);
    }

    private static object AccountPayload() => new { source = "fixture", externalKey = "account-1", displayName = "Synthetic account" };

    private static async Task<Guid> CreateAccountAsync(HttpClient client, string path)
    {
        using var response = await PostgreSqlApplication.SendAsync(client, HttpMethod.Post, path + "/bank-accounts", AccountPayload());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var account = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return account.GetProperty("id").GetGuid();
    }

    private static async Task AssignAsync(HttpClient client, string path, Guid user, string role, HttpStatusCode expected)
    {
        using var response = await PostgreSqlApplication.SendAsync(client, HttpMethod.Put, path + $"/members/{user}", new { role });
        Assert.Equal(expected, response.StatusCode);
    }

    private static async Task<Guid> CreateInvoiceAsync(PostgreSqlApplication app, Guid organizationId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        var batch = new ImportBatch
        {
            OrganizationId = organizationId, Source = "fixture", Sha256 = new string('a', 64),
            ParserVersion = "fixture", RecordedAt = DateTimeOffset.UtcNow
        };
        var invoice = new Invoice
        {
            OrganizationId = organizationId, ImportBatchId = batch.Id, Source = batch.Source, IssuerKey = "issuer",
            InvoiceNumber = "fixture-1", SourceUuid = Guid.NewGuid(), IssueDate = new(2026, 11, 29),
            PayableMinor = 12345, OriginalAmount = "123.45", SourceLocation = "/fixture"
        };
        db.AddRange(batch, invoice);
        await db.SaveChangesAsync(Ct);
        return invoice.Id;
    }

    private static async Task<Guid> CreateTransactionAsync(PostgreSqlApplication app, Guid organizationId, Guid accountId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        var batch = new ImportBatch
        {
            OrganizationId = organizationId, Source = "fixture", Sha256 = new string('c', 64),
            ParserVersion = "fixture", RecordedAt = DateTimeOffset.UtcNow
        };
        var transaction = new BankTransaction
        {
            OrganizationId = organizationId, ImportBatchId = batch.Id, BankAccountId = accountId,
            Source = batch.Source, ExternalKey = "transaction-1", BookingDate = new(2026, 11, 29),
            AmountMinor = -999L, OriginalAmount = "-9,99", SourceLocation = "row:2"
        };
        db.AddRange(batch, transaction);
        await db.SaveChangesAsync(Ct);
        return transaction.Id;
    }
}
