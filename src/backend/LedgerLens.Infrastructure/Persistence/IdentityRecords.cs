using Microsoft.AspNetCore.Identity;

namespace LedgerLens.Infrastructure;

public sealed class ApplicationUser : IdentityUser<Guid>;

public enum OrganizationRole
{
    Administrator = 1,
    FinanceAnalyst,
    Reviewer,
    Auditor
}

public sealed class OrganizationMembership
{
    public required Guid OrganizationId { get; init; }
    public required Guid UserId { get; init; }
    public required OrganizationRole Role { get; set; }
}

public sealed class AuditEvent
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid? ActorId { get; init; }
    public Guid? OrganizationId { get; init; }
    public required string Action { get; init; }
    public Guid? ResourceId { get; init; }
    public required string CorrelationId { get; init; }
    public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.UtcNow;
    public OrganizationRole? PreviousRole { get; init; }
    public OrganizationRole? NewRole { get; init; }
}
