using System.Text.Json.Serialization;
using LedgerLens.Domain.Reconciliation;

namespace LedgerLens.Domain.Marketplace;

public enum RuleKind { Commission, Processing, TransactionFee, Refund, OtherDeduction }
public enum RuleRounding { AwayFromZero, ToEven }
public enum RuleBasis { RefundedGross, ActiveOrder, RefundAmount, Settlement }
public enum RefundMode { Settlement, Cash }

public sealed record RuleTerms(RuleKind Kind, DateOnly Start, DateOnly? End, decimal? Rate, [property: JsonNumberHandling(SnapshotMoney.Handling)] long? FixedMinor, RuleRounding Rounding)
{
    public RuleBasis Basis => Kind switch
    {
        RuleKind.Commission or RuleKind.Processing => RuleBasis.RefundedGross,
        RuleKind.TransactionFee => RuleBasis.ActiveOrder,
        RuleKind.Refund => RuleBasis.RefundAmount,
        _ => RuleBasis.Settlement
    };

    public bool IsValid => Enum.IsDefined(Kind) && Enum.IsDefined(Rounding) && Start != DateOnly.MinValue
        && (End is null || End > Start)
        && (Kind is RuleKind.Commission or RuleKind.Processing or RuleKind.Refund
            ? Rate is >= 0 and <= 1 && decimal.Round(Rate.Value, 8) == Rate && FixedMinor is null
            : Rate is null && FixedMinor is >= 0);
}

public sealed record SelectedRule(Guid Id, RuleTerms Terms, DateOnly? EffectiveEnd, DateTimeOffset PublishedAt, Guid PublishedBy);

public sealed record MarketplaceSource(Guid Id, Guid BatchId, int Row, string Reference, string SourceHash, DateTimeOffset RecordedAt);
public sealed record SettlementOrder(string Key, DateOnly SaleDate, [property: JsonNumberHandling(SnapshotMoney.Handling)] long GrossMinor,
    MarketplaceSource Source, [property: JsonNumberHandling(SnapshotMoney.Handling)] long RefundedGrossMinor = 0);
public sealed record SettlementRefund(string Key, string OrderKey, DateOnly EventDate, [property: JsonNumberHandling(SnapshotMoney.Handling)] long AmountMinor, RefundMode Mode,
    MarketplaceSource? Source, DateTimeOffset? CashConfirmedAt = null, MarketplaceSource? CashDebit = null);
public sealed record SettlementReport(DateOnly Date, DateOnly? BookingDate, [property: JsonNumberHandling(SnapshotMoney.Handling)] long GrossMinor, [property: JsonNumberHandling(SnapshotMoney.Handling)] long CommissionMinor,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long ProcessingMinor, [property: JsonNumberHandling(SnapshotMoney.Handling)] long FixedMinor, [property: JsonNumberHandling(SnapshotMoney.Handling)] long RefundMinor, [property: JsonNumberHandling(SnapshotMoney.Handling)] long OtherMinor, [property: JsonNumberHandling(SnapshotMoney.Handling)] long NetMinor, MarketplaceSource Source);
public sealed record SettlementBankEvidence(string Key, DateOnly BookingDate, [property: JsonNumberHandling(SnapshotMoney.Handling)] long AmountMinor, [property: JsonNumberHandling(SnapshotMoney.Handling)] long RemainingMinor,
    MarketplaceSource Source, bool Eligible, bool HasAllocationHistory, bool MarketplaceReconciled = false);
public sealed record SettlementInput(string Marketplace, string Merchant, string SettlementKey, string BankSource, string BankAccount,
    DateOnly BusinessCutoff, DateTimeOffset RecordedCutoff, SettlementReport? Report, SettlementOrder[] Orders,
    SettlementRefund[] Refunds, SelectedRule[] Rules, SettlementBankEvidence[] Deposits, string[] ContradictoryEvidence, bool HistoricalRecordedCutoff = false);
public sealed record FeeComponent(string Reference, RuleKind Kind, DateOnly EventDate, [property: JsonNumberHandling(SnapshotMoney.Handling)] long BasisMinor, decimal? Rate,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long AmountMinor, Guid? RuleId, RuleRounding? Rounding, bool Hypothetical);
public sealed record Attribution(string Category, [property: JsonNumberHandling(SnapshotMoney.Handling)] long? SourceMinor, [property: JsonNumberHandling(SnapshotMoney.Handling)] long? ExpectedMinor, [property: JsonNumberHandling(SnapshotMoney.Handling)] long? ImpactMinor, string Evidence);
public sealed record SettlementOutcome(string Status, [property: JsonNumberHandling(SnapshotMoney.Handling)] long? GrossMinor, [property: JsonNumberHandling(SnapshotMoney.Handling)] long? ExpectedMinor, [property: JsonNumberHandling(SnapshotMoney.Handling)] long? ActualMinor,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long? DifferenceMinor, FeeComponent[] Components, Attribution[] Attribution, string[] MissingEvidence, string BankStatus = "Unresolved");
public sealed record SettlementScenario(decimal? CommissionRate, decimal? ProcessingRate, string? RefundOrder,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long? RefundMinor, DateOnly? RefundDate, bool ExcludeOther, SelectedRule? AlternativeRule);

public static class SettlementEngine
{
    public const string Version = "marketplace-settlement-v1";
    public const string Policy = "synthetic-try-v1";
    public const int ScopeLimit = 2_000;

    public static string ConfigurationFingerprint { get; } =
        ReconciliationEvidence.Digest(Version + "|" + Policy + "|scope=2000|deposit=14-days|minor=TRY");

    public static string ResultFingerprint(SettlementOutcome outcome) => ReconciliationEvidence.Digest(
        ReconciliationEvidence.Serialize(outcome with { Components = outcome.Components.Select(component => component with { RuleId = null }).ToArray() }));

    public static SettlementOutcome Calculate(SettlementInput input, SettlementScenario? scenario = null)
    {
        try
        {
            return CalculateChecked(input, scenario);
        }
        catch (OverflowException)
        {
            return new("Unresolved", null, null, input.Report?.NetMinor, null, [], [],
                ["A calculation exceeds the supported signed minor-unit range."]);
        }
    }

    private static SettlementOutcome CalculateChecked(SettlementInput input, SettlementScenario? scenario)
    {
        input = input with { Orders = input.Orders.OrderBy(value => value.SaleDate).ThenBy(value => value.Key, StringComparer.Ordinal).ToArray() };
        var components = new List<FeeComponent>();
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        var attribution = new List<Attribution>();
        var refunds = input.Refunds;
        if (scenario is { RefundMinor: { } amount, RefundOrder: { } key, RefundDate: { } date })
            refunds = [.. refunds, new("hypothetical-refund", key, date, amount, RefundMode.Settlement, null)];

        long? Add(RuleKind kind, string reference, DateOnly date, long basis)
        {
            var selected = scenario?.AlternativeRule is { } alternative && alternative.Terms.Kind == kind
                ? alternative
                : input.Rules.SingleOrDefault(value => value.Terms.Kind == kind && value.Terms.Start <= date
                    && (value.EffectiveEnd is null || date < value.EffectiveEnd));
            var overrideRate = kind switch
            {
                RuleKind.Commission => scenario?.CommissionRate,
                RuleKind.Processing => scenario?.ProcessingRate,
                _ => null
            };
            if (kind == RuleKind.OtherDeduction && scenario?.ExcludeOther == true)
            {
                components.Add(new(reference, kind, date, basis, null, 0, null, null, true));
                return 0;
            }
            if (selected is null && overrideRate is null)
            {
                missing.Add($"Published {kind} rule for {date:yyyy-MM-dd}.");
                return null;
            }

            var rate = overrideRate ?? selected?.Terms.Rate;
            var rounding = selected?.Terms.Rounding ?? RuleRounding.AwayFromZero;
            var minor = rate.HasValue
                ? checked((long)decimal.Round(basis * rate.Value, 0, rounding == RuleRounding.ToEven
                    ? MidpointRounding.ToEven : MidpointRounding.AwayFromZero))
                : selected!.Terms.FixedMinor!.Value;
            components.Add(new(reference, kind, date, basis, rate, minor, overrideRate.HasValue ? null : selected?.Id,
                rate.HasValue ? rounding : null, overrideRate.HasValue || selected == scenario?.AlternativeRule));
            return minor;
        }

        var gross = input.Orders.Sum(value => value.GrossMinor);
        if (input.Report is not { } report)
        {
            attribution.Add(new("MissingSettlement", null, null, null, "Orders reference a settlement without a visible source report."));
            missing.Add("Marketplace settlement report for the selected group.");
            return new("Unresolved", gross, null, null, null, [], [.. attribution], [.. missing]);
        }

        var bankStatus = BankStatus(input, report);
        if (input.Orders.Length == 0 && refunds.Length == 0)
            missing.Add("Order or refund records for the settlement group.");

        var refundByOrder = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var refund in refunds.OrderBy(value => value.EventDate).ThenBy(value => value.Key, StringComparer.Ordinal))
        {
            if (refund.Mode != RefundMode.Settlement)
                continue;
            var adjusted = Add(RuleKind.Refund, refund.Key, refund.EventDate, refund.AmountMinor);
            if (adjusted is { } value)
                refundByOrder[refund.OrderKey] = checked(refundByOrder.GetValueOrDefault(refund.OrderKey) + value);
        }

        foreach (var order in input.Orders)
        {
            var basis = checked(order.GrossMinor - refundByOrder.GetValueOrDefault(order.Key));
            if (basis < 0)
            {
                missing.Add("Refund amount exceeds the supported refundable gross.");
                continue;
            }
            Add(RuleKind.Commission, order.Key, order.SaleDate, basis);
            Add(RuleKind.Processing, order.Key, order.SaleDate, basis);
            if (basis > 0)
                Add(RuleKind.TransactionFee, order.Key, order.SaleDate, 1);
        }
        Add(RuleKind.OtherDeduction, input.SettlementKey, report.Date, gross);

        if (missing.Count > 0)
        {
            if (missing.Any(value => value.StartsWith("Published ", StringComparison.Ordinal)))
                attribution.Add(new("MissingOrIncorrectRule", null, null, null, "One or more applicable rules are unavailable."));
            return new("Unresolved", gross, null, report.NetMinor, null, [.. components], [.. attribution], [.. missing], bankStatus);
        }

        long Total(RuleKind kind) => components.Where(value => value.Kind == kind).Sum(value => value.AmountMinor);
        var commission = Total(RuleKind.Commission);
        var processing = Total(RuleKind.Processing);
        var fixedFee = Total(RuleKind.TransactionFee);
        var refundTotal = Total(RuleKind.Refund);
        var other = Total(RuleKind.OtherDeduction);
        // Use a wide exact accumulator so cancellation between components is order-independent.
        var expected = checked((long)((decimal)gross - refundTotal - commission - processing - fixedFee - other));
        var discrepancy = checked(report.NetMinor - expected);
        void Difference(string category, long source, long estimate, bool credit)
        {
            var impact = credit ? checked(source - estimate) : checked(estimate - source);
            if (impact != 0)
                attribution.Add(new(category, source, estimate, impact,
                    "The source component differs from the published policy. Confirm the contract and supporting records."));
        }
        Difference("GrossMismatch", report.GrossMinor, gross, true);
        Difference("IncorrectCommission", report.CommissionMinor, commission, false);
        Difference("IncorrectProcessingFee", report.ProcessingMinor, processing, false);
        Difference("IncorrectTransactionFee", report.FixedMinor, fixedFee, false);
        Difference("RefundMismatch", report.RefundMinor, refundTotal, false);
        Difference("UnexpectedDeduction", report.OtherMinor, other, false);

        var attributed = attribution.Sum(value => (decimal)value.ImpactMinor!.Value);
        var residual = checked((long)(discrepancy - attributed));
        if (residual != 0)
            attribution.Add(new("UnexplainedResidual", null, null, residual, "Request the payout ledger and fee itemization."));
        var status = discrepancy.CompareTo(0) switch { < 0 => "Underpaid", > 0 => "Overpaid", _ => "Balanced" };
        return new(status, gross, expected, report.NetMinor, discrepancy, [.. components], [.. attribution], [], bankStatus);
    }

    private static string BankStatus(SettlementInput input, SettlementReport report)
    {
        if (input.ContradictoryEvidence.Length > 0 || input.Deposits.Length > 1)
            return "ConflictingEvidence";
        if (report.NetMinor <= 0)
            return "NoDepositExpected";
        if (input.Deposits.Length == 0)
            return "MissingDeposit";
        var deposit = input.Deposits[0];
        if (!deposit.Eligible)
            return "ConflictingEvidence";
        if (deposit.AmountMinor < report.NetMinor)
            return "UnderpaidDeposit";
        if (deposit.AmountMinor > report.NetMinor)
            return "OverpaidDeposit";
        if (deposit.MarketplaceReconciled)
            return "ReconciledDeposit";
        return !deposit.HasAllocationHistory && deposit.RemainingMinor == deposit.AmountMinor ? "EligibleDeposit" : "PreviouslyAllocated";
    }

}
