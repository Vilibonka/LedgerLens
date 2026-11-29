using LedgerLens.Domain;
using LedgerLens.Domain.Reconciliation;
using Microsoft.EntityFrameworkCore;

namespace LedgerLens.Infrastructure.Reconciliation;

public sealed class InvestigationCase
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid OrganizationId { get; init; }
    public required Guid BankAccountId { get; init; }
    public required DiscrepancyKind Kind { get; init; }
    public required string ConditionKey { get; init; }
    public required DateTimeOffset OpenedAt { get; init; }
    public DateTimeOffset ObservedAt { get; set; }
    public Guid LatestRunId { get; set; }
    public bool HasCandidates { get; set; }
    public InvestigationStatus Status { get; set; }
    public int Version { get; set; }
}

public sealed class InvestigationObservation
{
    public required Guid OrganizationId { get; init; }
    public required Guid BankAccountId { get; init; }
    public required Guid CaseId { get; init; }
    public required Guid RunId { get; init; }
    public required DateTimeOffset ObservedAt { get; init; }
    public required string AlgorithmVersion { get; init; }
    public required string Evidence { get; init; }
}

public sealed class InvestigationDecision
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid OrganizationId { get; init; }
    public required Guid BankAccountId { get; init; }
    public required Guid CaseId { get; init; }
    public required Guid RunId { get; init; }
    public required Guid ActorId { get; init; }
    public required Guid RequestId { get; init; }
    public required string IntentFingerprint { get; init; }
    public required ReviewAction Action { get; init; }
    public required InvestigationStatus BeforeStatus { get; init; }
    public required InvestigationStatus AfterStatus { get; init; }
    public required int CaseVersion { get; init; }
    public required long FinancialRevision { get; init; }
    public required DateTimeOffset DecidedAt { get; init; }
    public required string Reason { get; init; }
    public required string Details { get; init; }
}

internal static class InvestigationStorage
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<InvestigationCase>(entity =>
        {
            entity.ToTable("InvestigationCases", table => table.HasCheckConstraint("CK_InvestigationCase_State",
                """ "Version" >= 0 AND "Status" IN ('Open', 'EvidenceRequested', 'Resolved') AND "ObservedAt" >= "OpenedAt" """));
            entity.HasAlternateKey(value => new { value.OrganizationId, value.BankAccountId, value.Id });
            entity.HasIndex(value => new { value.OrganizationId, value.BankAccountId, value.Kind, value.ConditionKey }).IsUnique();
            entity.HasIndex(value => new { value.OrganizationId, value.ObservedAt, value.Id }).IsDescending(false, true, false);
            entity.Property(value => value.Kind).HasConversion<string>().HasMaxLength(40);
            entity.Property(value => value.Status).HasConversion<string>().HasMaxLength(20);
            entity.Property(value => value.ConditionKey).HasMaxLength(80);
            entity.HasOne<ReconciliationRun>().WithMany().HasForeignKey(value => new { value.OrganizationId, value.LatestRunId, value.BankAccountId })
                .HasPrincipalKey(value => new { value.OrganizationId, value.Id, value.BankAccountId }).OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<InvestigationObservation>(entity =>
        {
            entity.HasKey(value => new { value.OrganizationId, value.BankAccountId, value.CaseId, value.RunId });
            entity.Property(value => value.AlgorithmVersion).HasMaxLength(64);
            entity.HasOne<InvestigationCase>().WithMany().HasForeignKey(value => new { value.OrganizationId, value.BankAccountId, value.CaseId })
                .HasPrincipalKey(value => new { value.OrganizationId, value.BankAccountId, value.Id }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ReconciliationRun>().WithMany().HasForeignKey(value => new { value.OrganizationId, value.RunId, value.BankAccountId })
                .HasPrincipalKey(value => new { value.OrganizationId, value.Id, value.BankAccountId }).OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<InvestigationDecision>(entity =>
        {
            entity.ToTable("InvestigationDecisions", table => table.HasCheckConstraint("CK_InvestigationDecision_Version",
                """ "CaseVersion" > 0 AND "FinancialRevision" >= 0 AND length(btrim("Reason")) > 0 """));
            entity.HasAlternateKey(value => new { value.OrganizationId, value.BankAccountId, value.Id });
            entity.HasAlternateKey(value => new { value.OrganizationId, value.BankAccountId, value.RunId, value.Id });
            entity.HasIndex(value => new { value.OrganizationId, value.RequestId }).IsUnique();
            entity.HasIndex(value => new { value.OrganizationId, value.BankAccountId, value.CaseId, value.CaseVersion }).IsUnique();
            entity.Property(value => value.Action).HasConversion<string>().HasMaxLength(24);
            entity.Property(value => value.BeforeStatus).HasConversion<string>().HasMaxLength(20);
            entity.Property(value => value.AfterStatus).HasConversion<string>().HasMaxLength(20);
            entity.Property(value => value.IntentFingerprint).HasMaxLength(64);
            entity.Property(value => value.Reason).HasMaxLength(1000);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(value => value.ActorId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<InvestigationObservation>().WithMany()
                .HasForeignKey(value => new { value.OrganizationId, value.BankAccountId, value.CaseId, value.RunId })
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
