using System.Text.Json.Serialization;

namespace LedgerLens.Domain.Reconciliation;

public sealed record InvoiceInput(Guid Id, Guid OrganizationId, Guid ImportBatchId, string Source, string Reference,
    Guid SourceUuid, string IssuerKey, string? BuyerKey, DateOnly IssueDate, string Currency, string SourceLocation,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long PayableMinor,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long OutstandingMinor)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateOnly? DueDate { get; init; }
}

public sealed record PaymentInput(Guid Id, Guid OrganizationId, Guid BankAccountId, Guid ImportBatchId, string Source,
    string ExternalKey, string? Reference, string? CounterpartyKey, DateOnly BookingDate, string Currency, string SourceLocation,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long AmountMinor,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long AvailableMinor)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HasAllocationHistory { get; init; }
}

public sealed record ReconciliationSnapshot(Guid OrganizationId, Guid BankAccountId, string BankSource, DateOnly Cutoff,
    InvoiceInput[] Invoices, PaymentInput[] Transactions)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImportConflictInput[]? ImportConflicts { get; init; }
}

public sealed record ImportConflictInput(Guid Id, Guid? InvoiceId, Guid? TransactionId, string UploadSha256, int Row,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long ClaimedMinor, DateTimeOffset RecordedAt);

public enum MatchStatus { Matched, Partial, Unmatched, Unresolved, Excluded }

public enum MatchReason
{
    ExactReference, Outgoing, AlreadyAllocated, MissingReference, NoInvoice, InvoiceAfterPayment, AmbiguousReference,
    UnsupportedInvoiceContext, CounterpartyConflict, SuspectedRepeat, InvoiceAlreadyPaid, ExcessPayment, PreviousAllocation, ImportConflict
}

public sealed record PaymentDecision(Guid TransactionId, Guid? InvoiceId, MatchStatus Status, MatchReason Reason,
    int CandidateCount, Guid[] CandidateIds,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long AvailableBefore,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long AllocatedMinor,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long AvailableAfter,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long? InvoiceBefore,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long? InvoiceAfter);

public sealed record InvoiceResult(Guid InvoiceId,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long OutstandingBefore,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long AllocatedMinor,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long OutstandingAfter);

public sealed record ReconciliationOutcome(Guid OrganizationId, Guid BankAccountId, DateOnly Cutoff,
    PaymentDecision[] Transactions, InvoiceResult[] Invoices);

internal static class SnapshotMoney
{
    public const JsonNumberHandling Handling = JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString;
}
