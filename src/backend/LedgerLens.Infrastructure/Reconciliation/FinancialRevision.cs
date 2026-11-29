using Microsoft.EntityFrameworkCore;

namespace LedgerLens.Infrastructure.Reconciliation;

public static class FinancialRevision
{
    public static async Task<long> ReadAsync(LedgerLensDbContext db, Guid organizationId, CancellationToken ct) =>
        await db.OrganizationFinanceStates.Where(value => value.OrganizationId == organizationId)
            .Select(value => (long?)value.Revision).SingleOrDefaultAsync(ct) ?? 0;

    public static async Task<long> LockAsync(LedgerLensDbContext db, Guid organizationId, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "OrganizationFinanceStates" ("OrganizationId", "Revision") VALUES ({organizationId}, 0)
            ON CONFLICT ("OrganizationId") DO NOTHING
            """, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT 1 FROM "OrganizationFinanceStates" WHERE "OrganizationId" = {organizationId} FOR UPDATE
            """, ct);
        return await ReadAsync(db, organizationId, ct);
    }

    public static Task<int> AdvanceAsync(LedgerLensDbContext db, Guid organizationId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "OrganizationFinanceStates" ("OrganizationId", "Revision") VALUES ({organizationId}, 1)
            ON CONFLICT ("OrganizationId") DO UPDATE SET "Revision" = "OrganizationFinanceStates"."Revision" + 1
            """, ct);
}
