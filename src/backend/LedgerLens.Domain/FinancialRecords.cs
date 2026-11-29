namespace LedgerLens.Domain;

public static class TryMoney
{
    public const string Currency = "TRY";

    public static long ToMinorUnits(decimal amount, string currency)
    {
        if (currency != Currency)
            throw new ArgumentException("Only TRY is supported.", nameof(currency));

        var minorUnits = checked(amount * 100m);
        if (decimal.Truncate(minorUnits) != minorUnits)
            throw new ArgumentException("The amount cannot be represented exactly in kuruş.", nameof(amount));

        return checked((long)minorUnits);
    }
}

public sealed class Organization
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Slug { get; init; }
    public required string Name { get; init; }
}

public sealed class BankAccount
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid OrganizationId { get; init; }
    public required string Source { get; init; }
    public required string ExternalKey { get; init; }
    public required string DisplayName { get; init; }
    public string Currency { get; init; } = TryMoney.Currency;
}

public sealed class ImportBatch
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid OrganizationId { get; init; }
    public required string Source { get; init; }
    public required string Sha256 { get; init; }
    public required string ParserVersion { get; init; }
    public required DateTimeOffset RecordedAt { get; init; }
}

public sealed class Invoice
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid OrganizationId { get; init; }
    public required Guid ImportBatchId { get; init; }
    public required string Source { get; init; }
    public required string IssuerKey { get; init; }
    public string? BuyerKey { get; init; }
    public required string InvoiceNumber { get; init; }
    public required Guid SourceUuid { get; init; }
    public required DateOnly IssueDate { get; init; }
    public DateOnly? DueDate { get; init; }
    public string Currency { get; init; } = TryMoney.Currency;
    public required long PayableMinor { get; init; }
    public required string OriginalAmount { get; init; }
    public required string SourceLocation { get; init; }
}

public sealed class InvoiceLine
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid OrganizationId { get; init; }
    public required Guid InvoiceId { get; init; }
    public required string ExternalKey { get; init; }
    public string Currency { get; init; } = TryMoney.Currency;
    public required long AmountMinor { get; init; }
    public required string OriginalAmount { get; init; }
    public required string SourceLocation { get; init; }
}

public sealed class BankTransaction
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid OrganizationId { get; init; }
    public required Guid BankAccountId { get; init; }
    public required Guid ImportBatchId { get; init; }
    public required string Source { get; init; }
    public required string ExternalKey { get; init; }
    public required DateOnly BookingDate { get; init; }
    public string? CounterpartyKey { get; init; }
    public string? Reference { get; init; }
    public string? Description { get; init; }
    public string Currency { get; init; } = TryMoney.Currency;
    public required long AmountMinor { get; init; }
    public required string OriginalAmount { get; init; }
    public required string SourceLocation { get; init; }
}
