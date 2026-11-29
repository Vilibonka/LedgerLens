using LedgerLens.Domain;
using LedgerLens.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LedgerLens.Api;

internal static class OrganizationAdministration
{
    public static void MapAdministration(this RouteGroupBuilder organization)
    {
        var memberships = organization.MapGroup("/members");
        memberships.MapGet("/", ListMembersAsync).RequireOrganization(OrganizationRole.Administrator);
        memberships.MapPut("/{userId:guid}", AssignMembershipAsync).RequireOrganization(OrganizationRole.Administrator);
        memberships.MapDelete("/{userId:guid}", RevokeMembershipAsync).RequireOrganization(OrganizationRole.Administrator);
        organization.MapPost("/bank-accounts", CreateBankAccountAsync).RequireOrganization(OrganizationRole.Administrator);
        organization.MapGet("/audit", ListAuditAsync).RequireOrganization(OrganizationRole.Auditor);
    }

    private static async Task<IResult> ListMembersAsync(Guid organizationId, int? offset, int? limit, LedgerLensDbContext db, CancellationToken ct)
    {
        var members = await (
            from membership in db.Memberships.AsNoTracking()
            join user in db.Users on membership.UserId equals user.Id
            where membership.OrganizationId == organizationId
            orderby user.Email, user.Id
            select new { membership.UserId, user.Email, membership.Role }
        ).Page(offset, limit).ToListAsync(ct);
        return Results.Ok(members);
    }

    private static async Task<IResult> AssignMembershipAsync(Guid organizationId, Guid userId, AssignRole request,
        HttpContext context, UserManager<ApplicationUser> users, LedgerLensDbContext db, CancellationToken ct)
    {
        if (request.Role is not (OrganizationRole.FinanceAnalyst or OrganizationRole.Reviewer or OrganizationRole.Auditor))
            return Results.Problem(title: "Only operating roles can be assigned through this endpoint.", statusCode: 400);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockOrganizationAsync(db, organizationId, ct);
        var existing = await db.Memberships.FindAsync([organizationId, userId], ct);
        var previousRole = existing?.Role;
        if (previousRole == OrganizationRole.Administrator)
            return Results.StatusCode(403);
        if (previousRole == request.Role)
            return Results.NoContent();

        if (existing is null)
        {
            if (!await db.Users.AnyAsync(user => user.Id == userId, ct))
                return Results.NotFound();
            db.Memberships.Add(new() { OrganizationId = organizationId, UserId = userId, Role = request.Role });
        }
        else
        {
            existing.Role = request.Role;
        }

        db.AuditEvents.Add(new()
        {
            OrganizationId = organizationId, ActorId = OrganizationAccess.ActorId(context, users),
            Action = "membership.assigned", ResourceId = userId, PreviousRole = previousRole,
            NewRole = request.Role, CorrelationId = context.TraceIdentifier
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> RevokeMembershipAsync(Guid organizationId, Guid userId,
        HttpContext context, UserManager<ApplicationUser> users, LedgerLensDbContext db, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockOrganizationAsync(db, organizationId, ct);
        var existing = await db.Memberships.FindAsync([organizationId, userId], ct);
        if (existing is null)
            return Results.NotFound();
        if (existing.Role == OrganizationRole.Administrator)
            return Results.StatusCode(403);

        db.Memberships.Remove(existing);
        db.AuditEvents.Add(new()
        {
            OrganizationId = organizationId, ActorId = OrganizationAccess.ActorId(context, users),
            Action = "membership.revoked", ResourceId = userId, PreviousRole = existing.Role, CorrelationId = context.TraceIdentifier
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> CreateBankAccountAsync(Guid organizationId, CreateBankAccount request,
        HttpContext context, UserManager<ApplicationUser> users, LedgerLensDbContext db, CancellationToken ct)
    {
        var source = request.Source?.Trim();
        var key = request.ExternalKey?.Trim();
        var name = request.DisplayName?.Trim();
        if (source is null || !IsKey(source, 64) || key is null || !IsKey(key, 128)
            || name is not { Length: > 0 and <= 160 } || name.Any(char.IsControl))
            return Results.Problem(title: "Invalid source, account key, or display name.", statusCode: 400);

        var account = new BankAccount { OrganizationId = organizationId, Source = source, ExternalKey = key, DisplayName = name };
        db.BankAccounts.Add(account);
        db.AuditEvents.Add(new()
        {
            OrganizationId = organizationId, ActorId = OrganizationAccess.ActorId(context, users),
            Action = "bank_account.created", ResourceId = account.Id, CorrelationId = context.TraceIdentifier
        });

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Results.Problem(title: "The organization already owns this source account key.", statusCode: 409);
        }

        return Results.Created($"/api/v1/organizations/{organizationId}/bank-accounts/{account.Id}", account);
    }

    private static Task<int> LockOrganizationAsync(LedgerLensDbContext db, Guid organizationId, CancellationToken ct)
        => db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended(CAST({organizationId} AS text), 0))", ct);

    private static async Task<IResult> ListAuditAsync(Guid organizationId, int? offset, int? limit, LedgerLensDbContext db, CancellationToken ct)
        => Results.Ok(await db.AuditEvents.AsNoTracking().Where(value => value.OrganizationId == organizationId)
            .OrderByDescending(value => value.OccurredAt).ThenBy(value => value.Id).Page(offset, limit).ToListAsync(ct));

    internal static bool IsKey(string value, int maximumLength)
        => value.Length > 0 && value.Length <= maximumLength
            && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');

    private sealed record AssignRole(OrganizationRole Role);
    private sealed record CreateBankAccount(string? Source, string? ExternalKey, string? DisplayName);
}
