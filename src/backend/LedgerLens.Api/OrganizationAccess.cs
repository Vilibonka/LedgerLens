using LedgerLens.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LedgerLens.Api;

internal static class OrganizationAccess
{
    public static RouteGroupBuilder MapOrganizations(this RouteGroupBuilder api)
    {
        var organizations = api.MapGroup("/organizations").RequireAuthorization().WithTags("Organizations");
        organizations.MapGet("/", async (HttpContext context, UserManager<ApplicationUser> users,
            LedgerLensDbContext db, CancellationToken ct) =>
        {
            var userId = Guid.Parse(users.GetUserId(context.User)!);
            var memberships = await (
                from membership in db.Memberships.AsNoTracking()
                join organization in db.Organizations on membership.OrganizationId equals organization.Id
                where membership.UserId == userId
                orderby organization.Name, organization.Id
                select new { organization.Id, organization.Name, organization.Slug, membership.Role }
            ).ToListAsync(ct);

            return Results.Ok(memberships);
        });

        return organizations.MapGroup("/{organizationId:guid}");
    }

    public static RouteHandlerBuilder RequireOrganization(this RouteHandlerBuilder builder, params OrganizationRole[] roles) =>
        builder.AddEndpointFilter(async (invocation, next) =>
        {
            var context = invocation.HttpContext;
            var db = context.RequestServices.GetRequiredService<LedgerLensDbContext>();
            var users = context.RequestServices.GetRequiredService<UserManager<ApplicationUser>>();
            if (!Guid.TryParse(users.GetUserId(context.User), out var userId))
                return Results.Unauthorized();

            var organizationId = Guid.Parse((string)context.Request.RouteValues["organizationId"]!);
            var role = await db.Memberships.AsNoTracking()
                .Where(value => value.OrganizationId == organizationId && value.UserId == userId)
                .Select(value => (OrganizationRole?)value.Role)
                .SingleOrDefaultAsync(context.RequestAborted);

            if (role is null)
                return Results.NotFound();

            return roles.Contains(role.Value)
                ? await next(invocation)
                : Results.StatusCode(StatusCodes.Status403Forbidden);
        });

    public static Task<int> LockAsync(LedgerLensDbContext db, Guid organizationId, CancellationToken ct)
        => db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended(CAST({organizationId} AS text), 0))", ct);

    public static Guid ActorId(HttpContext context, UserManager<ApplicationUser> users) =>
        Guid.Parse(users.GetUserId(context.User)!);

    public static IQueryable<T> Page<T>(this IQueryable<T> query, int? offset, int? limit) =>
        query.Skip(Math.Max(offset ?? 0, 0)).Take(Math.Clamp(limit ?? 50, 1, 100));
}
