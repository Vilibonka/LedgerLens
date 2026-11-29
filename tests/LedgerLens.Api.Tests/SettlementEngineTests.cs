using LedgerLens.Domain.Marketplace;
using LedgerLens.Domain.Reconciliation;
using Xunit;

namespace LedgerLens.Api.Tests;

public sealed class SettlementEngineTests
{
    private static readonly DateOnly Sale = new(2026, 11, 14);
    private static readonly DateOnly Boundary = new(2026, 11, 15);
    private static readonly DateTimeOffset Recorded = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly MarketplaceSource Source = new(Guid.Empty, Guid.Empty, 2, "synthetic", new string('0', 64), Recorded);

    [Fact]
    public void AttributesReportedDifferencesAndConservesTheSignedResidual()
    {
        var input = Input(1_000_000);
        var outcome = SettlementEngine.Calculate(input);
        Assert.Equal(870_000, outcome.ExpectedMinor);
        Assert.Equal(-60_000, outcome.DifferenceMinor);
        Assert.Equal(-40_000, outcome.Attribution.Single(value => value.Category == "IncorrectCommission").ImpactMinor);
        Assert.Equal(-20_000, outcome.Attribution.Single(value => value.Category == "UnexplainedResidual").ImpactMinor);
        Assert.Equal(outcome.DifferenceMinor, outcome.Attribution.Sum(value => value.ImpactMinor));
    }

    [Fact]
    public void UsesHalfOpenSaleDatesAndNeverInventsMissingRules()
    {
        var input = Input(1_000_000);
        var rules = input.Rules.Select(value => value.Terms.Kind == RuleKind.Commission
            ? value with { EffectiveEnd = Boundary } : value).Append(Rule(RuleKind.Commission, Boundary, rate: 0.15m)).ToArray();
        var onCutover = input.Orders[0] with { SaleDate = Boundary };
        Assert.Equal(870_000, SettlementEngine.Calculate(input with { Rules = rules }).ExpectedMinor);
        Assert.Equal(840_000, SettlementEngine.Calculate(input with { Rules = rules, Orders = [onCutover] }).ExpectedMinor);
        var missing = SettlementEngine.Calculate(input with { Rules = rules.Where(value => value.Terms.Kind != RuleKind.Commission).ToArray() });
        Assert.Null(missing.ExpectedMinor);
        Assert.Contains("Published Commission rule for 2026-11-14.", missing.MissingEvidence);
        Assert.Equal("MissingOrIncorrectRule", Assert.Single(missing.Attribution).Category);
    }

    [Theory]
    [InlineData(RuleRounding.AwayFromZero, 1)]
    [InlineData(RuleRounding.ToEven, 0)]
    public void RoundsEachOrderComponentIndependently(RuleRounding rounding, long perOrder)
    {
        var input = Input(1);
        var rules = input.Rules.Select(value => value.Terms.Kind == RuleKind.Commission
            ? value with { Terms = value.Terms with { Rate = 0.5m, Rounding = rounding } } : value).ToArray();
        var first = input.Orders[0];
        var result = SettlementEngine.Calculate(input with { Rules = rules, Orders = [first, first with { Key = "second" }] });
        Assert.Equal(2 - perOrder * 2, result.ExpectedMinor);
        Assert.All(result.Components.Where(value => value.Kind == RuleKind.Commission), value => Assert.Equal(perOrder, value.AmountMinor));
    }

    [Theory]
    [InlineData(200_000, 696_000)]
    [InlineData(1_000_000, 0)]
    public void AppliesOnlySettlementRefundsBeforeComputingOrderFees(long refunded, long expected)
    {
        var input = Input(1_000_000);
        var adjusted = SettlementEngine.Calculate(input with { Refunds = [new("refund", "order", Boundary, refunded, RefundMode.Settlement, Source)] });
        Assert.Equal(expected, adjusted.ExpectedMinor);
        var cash = SettlementEngine.Calculate(input with { Refunds = [new("refund", "order", Boundary, refunded, RefundMode.Cash, Source)] });
        Assert.Equal(870_000, cash.ExpectedMinor);
    }

    [Fact]
    public void RejectsOverflowAndReplaysTheOriginalAfterAWhatIf()
    {
        var input = Input(1_000_000);
        var snapshot = ReconciliationEvidence.Serialize(input);
        var original = SettlementEngine.Calculate(input);
        var scenario = new SettlementScenario(0.15m, null, null, null, null, false, null);
        Assert.Equal(840_000, SettlementEngine.Calculate(input, scenario).ExpectedMinor);
        var replay = SettlementEngine.Calculate(ReconciliationEvidence.Deserialize<SettlementInput>(snapshot));
        Assert.Equal(ReconciliationEvidence.Serialize(original), ReconciliationEvidence.Serialize(replay));
        var oversized = input with { Orders = [input.Orders[0] with { GrossMinor = long.MaxValue }, input.Orders[0] with { Key = "overflow" }] };
        Assert.Contains("signed minor-unit", Assert.Single(SettlementEngine.Calculate(oversized).MissingEvidence));
    }

    [Fact]
    public void RejectsInvalidRules()
    {
        Assert.False(Rule(RuleKind.Commission, Sale, rate: 1.01m).Terms.IsValid);
        Assert.False(Rule(RuleKind.Commission, Sale, rate: 0.000000001m).Terms.IsValid);
        Assert.False(Rule(RuleKind.Commission, Sale, rate: -0.03m).Terms.IsValid);
        Assert.False(Rule(RuleKind.TransactionFee, Sale, fixedMinor: -1).Terms.IsValid);
        Assert.False((Rule(RuleKind.Refund, Sale, rate: 1).Terms with { End = Sale }).IsValid);
    }

    private static SettlementInput Input(long gross) => new("market", "seller", "settlement", "bank", "account", Boundary, Recorded,
        new(Boundary, Boundary, gross, 160_000, 10_000, 0, 0, 0, 810_000, Source),
        [new("order", Sale, gross, Source)], [],
        [Rule(RuleKind.Commission, Sale, rate: 0.12m), Rule(RuleKind.Processing, Sale, rate: 0.01m),
            Rule(RuleKind.TransactionFee, Sale, fixedMinor: 0), Rule(RuleKind.Refund, Sale, rate: 1),
            Rule(RuleKind.OtherDeduction, Sale, fixedMinor: 0)], [], []);

    private static SelectedRule Rule(RuleKind kind, DateOnly start, decimal? rate = null, long? fixedMinor = null) =>
        new(Guid.NewGuid(), new(kind, start, null, rate, fixedMinor, RuleRounding.AwayFromZero), null, Recorded, Guid.Empty);
}
