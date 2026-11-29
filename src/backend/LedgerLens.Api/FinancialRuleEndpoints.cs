using System.Globalization;
using System.Security.Claims;
using System.Text.Json.Serialization;
using LedgerLens.Domain.Marketplace;
using LedgerLens.Infrastructure;
using LedgerLens.Infrastructure.Ingestion;
using LedgerLens.Infrastructure.Marketplace;
using LedgerLens.Infrastructure.Reconciliation;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LedgerLens.Api;

internal static class FinancialRuleEndpoints
{
    public static void MapFinancialRules(this RouteGroupBuilder organization)
    {
        var rules = organization.MapGroup("/financial-rules").WithTags("Financial rules");
        rules.MapGet("/", ListAsync).RequireOrganization(OrganizationRole.Administrator, OrganizationRole.FinanceAnalyst,
            OrganizationRole.Reviewer, OrganizationRole.Auditor);
        rules.MapPost("/drafts", DraftAsync).RequireOrganization(OrganizationRole.Administrator).RequireRateLimiting("reconciliation");
        rules.MapPost("/drafts/{draftId:guid}/publish", PublishAsync).RequireOrganization(OrganizationRole.Administrator)
            .RequireRateLimiting("reconciliation");
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record DraftRequest(Guid RequestId, string? Marketplace, RuleKind? Kind, DateOnly? Start, DateOnly? End,
        string? Rate, string? FixedMinor, RuleRounding? Rounding, Guid? SupersedesId, string? Reason);

    private static async Task<IResult> DraftAsync(Guid organizationId, DraftRequest request, LedgerLensDbContext db,
        TimeProvider clock, HttpContext context, CancellationToken ct)
    {
        if (request.RequestId == Guid.Empty || !MarketplaceCsvParser.IsKey(request.Marketplace) || request.Kind is not { } kind
            || request.Start is not { } start || request.Rounding is not { } rounding
            || !MarketplaceEndpoints.ValidReason(request.Reason)
            || (request.Rate is not null && ParseRate(request.Rate) is null)
            || (request.FixedMinor is not null && ParseMinor(request.FixedMinor) is null))
            return Results.Problem(title: "A draft requires valid rule terms and a publication reason.", statusCode: 400);

        var terms = new RuleTerms(kind, start, request.End, ParseRate(request.Rate), ParseMinor(request.FixedMinor), rounding);
        if (!terms.IsValid)
            return Results.Problem(title: "The interval, rate, fixed amount or rounding policy is invalid.", statusCode: 400);

        var actor = Guid.Parse(context.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        try
        {
            await using var write = await db.Database.BeginTransactionAsync(ct);
            if (await MarketplaceEndpoints.LockForRoleAsync(db, organizationId, actor, OrganizationRole.Administrator, ct) is { } denied)
                return denied;
            var prior = await db.FinancialRuleDrafts.AsNoTracking().SingleOrDefaultAsync(value =>
                value.OrganizationId == organizationId && value.Id == request.RequestId, ct);
            if (prior is not null)
                return prior.CreatedBy == actor && prior.Marketplace == request.Marketplace && prior.Terms == terms
                    && prior.SupersedesId == request.SupersedesId && prior.Reason == request.Reason!.Trim()
                    ? Results.Ok(Describe(prior, null)) : Conflict();

            if (request.SupersedesId is { } previous && !await db.FinancialRulePublications.AnyAsync(value =>
                value.OrganizationId == organizationId && value.Marketplace == request.Marketplace && value.Kind == kind && value.DraftId == previous, ct))
                return Results.NotFound();

            var draft = new FinancialRuleDraft
            {
                Id = request.RequestId, OrganizationId = organizationId, Marketplace = request.Marketplace!, Kind = kind,
                Start = start, End = request.End, Rate = terms.Rate, FixedMinor = terms.FixedMinor, Rounding = rounding,
                CreatedAt = clock.GetUtcNow(), CreatedBy = actor, SupersedesId = request.SupersedesId, Reason = request.Reason!.Trim()
            };
            db.FinancialRuleDrafts.Add(draft);
            MarketplaceEndpoints.Audit(db, organizationId, actor, draft.Id, "marketplace.rule-drafted", draft.CreatedAt, context);
            await db.SaveChangesAsync(ct);
            await write.CommitAsync(ct);
            return Results.Created($"/api/v1/organizations/{organizationId}/financial-rules", Describe(draft, null));
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            return Conflict();
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Conflict();
        }
    }

    private static async Task<IResult> PublishAsync(Guid organizationId, Guid draftId, LedgerLensDbContext db,
        TimeProvider clock, HttpContext context, CancellationToken ct)
    {
        var actor = Guid.Parse(context.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        try
        {
            await using var write = await db.Database.BeginTransactionAsync(ct);
            if (await MarketplaceEndpoints.LockForRoleAsync(db, organizationId, actor, OrganizationRole.Administrator, ct) is { } denied)
                return denied;
            var draft = await db.FinancialRuleDrafts.AsNoTracking().SingleOrDefaultAsync(value =>
                value.OrganizationId == organizationId && value.Id == draftId, ct);
            if (draft is null)
                return Results.NotFound();

            var existing = await db.FinancialRulePublications.AsNoTracking().SingleOrDefaultAsync(value =>
                value.OrganizationId == organizationId && value.DraftId == draftId, ct);
            if (existing is not null)
                return Results.Ok(Describe(draft, existing));

            var publication = new FinancialRulePublication
            {
                DraftId = draft.Id, OrganizationId = organizationId, Marketplace = draft.Marketplace, Kind = draft.Kind,
                PublishedBy = actor, PublishedAt = clock.GetUtcNow()
            };
            db.FinancialRulePublications.Add(publication);
            MarketplaceEndpoints.Audit(db, organizationId, actor, draft.Id, "marketplace.rule-published", publication.PublishedAt, context);
            await db.SaveChangesAsync(ct);
            await FinancialRevision.AdvanceAsync(db, organizationId, ct);
            await write.CommitAsync(ct);
            return Results.Created($"/api/v1/organizations/{organizationId}/financial-rules", Describe(draft, publication));
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            return Conflict();
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.ExclusionViolation or PostgresErrorCodes.CheckViolation or PostgresErrorCodes.UniqueViolation })
        {
            return Conflict();
        }
    }

    private static async Task<IResult> ListAsync(Guid organizationId, string? marketplace, int? offset, int? limit,
        LedgerLensDbContext db, HttpContext context, CancellationToken ct)
    {
        if (marketplace is not null && !MarketplaceCsvParser.IsKey(marketplace))
            return Results.Problem(title: "Invalid marketplace identifier.", statusCode: 400);
        var actor = Guid.Parse(context.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var administrator = await db.Memberships.AnyAsync(value => value.OrganizationId == organizationId
            && value.UserId == actor && value.Role == OrganizationRole.Administrator, ct);
        var versions = await (from draft in db.FinancialRuleDrafts.AsNoTracking()
            join publication in db.FinancialRulePublications.AsNoTracking() on draft.Id equals publication.DraftId into published
            from publication in published.DefaultIfEmpty()
            where draft.OrganizationId == organizationId && (marketplace == null || draft.Marketplace == marketplace)
                && (administrator || publication != null)
            orderby draft.CreatedAt descending, draft.Id
            select new { Draft = draft, Publication = publication }).Page(offset, limit).ToArrayAsync(ct);

        var ids = versions.Select(value => value.Draft.Id).ToArray();
        var successors = await (from draft in db.FinancialRuleDrafts.AsNoTracking()
            join publication in db.FinancialRulePublications.AsNoTracking() on draft.Id equals publication.DraftId
            where draft.OrganizationId == organizationId && draft.SupersedesId != null && ids.Contains(draft.SupersedesId.Value)
            select new { Previous = draft.SupersedesId!.Value, draft.Start, draft.Id }).ToDictionaryAsync(value => value.Previous, ct);
        return Results.Ok(versions.Select(value =>
        {
            var next = successors.GetValueOrDefault(value.Draft.Id);
            return Describe(value.Draft, value.Publication, next?.Start, next?.Id);
        }));
    }

    internal static decimal? ParseRate(string? raw)
    {
        if (raw is null || raw.Length is < 1 or > 10 || raw.Any(value => !char.IsAsciiDigit(value) && value != '.')
            || !decimal.TryParse(raw, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var rate)
            || rate is < 0 or > 1 || raw.IndexOf('.') is var point && point >= 0 && (point == raw.Length - 1 || raw.Length - point - 1 > 8))
            return null;
        return rate;
    }

    internal static long? ParseMinor(string? raw) => raw is { Length: > 0 and <= 19 }
        && long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static object Describe(FinancialRuleDraft draft, FinancialRulePublication? publication,
        DateOnly? nextStart = null, Guid? successor = null) => new
    {
        draft.Id, draft.Marketplace, draft.Kind, draft.Start, draft.End,
        EffectiveEnd = nextStart ?? draft.End, SupersededBy = successor, Replaced = nextStart == draft.Start,
        Rate = draft.Rate?.ToString(CultureInfo.InvariantCulture), FixedMinor = draft.FixedMinor?.ToString(CultureInfo.InvariantCulture),
        draft.Rounding, draft.Terms.Basis, draft.CreatedBy, draft.CreatedAt, draft.SupersedesId, draft.Reason,
        publication?.PublishedAt, publication?.PublishedBy
    };

    private static IResult Conflict() => Results.Problem(
        title: "The rule overlaps another publication, supersedes a stale version, or conflicts with a concurrent write.", statusCode: 409);
}
