using LedgerLens.Domain.Reconciliation;
using Xunit;

namespace LedgerLens.Api.Tests;

public sealed class SubsetMatchingTests
{
    private static readonly Guid Organization = Id(1);
    private static readonly Guid Account = Id(2);
    private static readonly DateOnly Date = new(2026, 11, 15);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void FindsDeterministicSameIssuerAlternativesAndPreservesSingleInvoiceEvidence()
    {
        var invoices = new[] { Invoice(10, 400), Invoice(11, 600), Invoice(12, 300), Invoice(13, 700),
            Invoice(14, 1000), Invoice(15, 600) with { BuyerKey = "different" },
            Invoice(16, 600) with { IssuerKey = "other" }, Invoice(17, 600) with { IssueDate = Date.AddDays(1) },
            Invoice(18, 600) with { IssueDate = Date.AddDays(-31) }, Invoice(19, 600) };
        var payment = Payment(100, 1000);
        var snapshot = Snapshot(invoices, [payment]) with
        {
            ImportConflicts = [new(Id(80), Id(19), null, "synthetic", 2, 601, DateTimeOffset.UnixEpoch)]
        };
        var outcome = ExactReferenceEngine.Run(snapshot);
        var previous = ReconciliationEvidence.Serialize(outcome);
        var original = InvestigationEngine.Observe(snapshot, outcome, Ct);
        var result = InvestigationEngine.ObserveWithCombinations(snapshot, outcome, out var visited, Ct);
        var evidence = Assert.Single(result, value => value.TransactionId == payment.Id);
        var search = Assert.IsType<SubsetSearch>(evidence.SubsetSearch);
        Assert.Contains("identity conflicts", search.Explanation);
        Assert.Equal(SubsetSearchStatus.Complete, search.Status);
        Assert.Equal(2, search.Combinations.Length);
        Assert.Equal([new(Id(10), 400), new(Id(11), 600)], search.Combinations[0].Lines);
        Assert.Equal([new(Id(12), 300), new(Id(13), 700)], search.Combinations[1].Lines);
        Assert.All(search.Combinations, value =>
        {
            Assert.Equal(1000, value.TotalMinor);
            Assert.Equal(0, value.PaymentRemainingMinor);
            Assert.NotEmpty(value.MissingEvidence);
        });
        Assert.Equal(ReconciliationEvidence.Serialize(original),
            ReconciliationEvidence.Serialize(result.Select(value => value with { SubsetSearch = null }).ToArray()));
        Assert.Equal(previous, ReconciliationEvidence.Serialize(outcome));
        var reordered = snapshot with { Invoices = invoices.Reverse().ToArray() };
        Assert.Equal(ReconciliationEvidence.Serialize(result), ReconciliationEvidence.Serialize(
            InvestigationEngine.ObserveWithCombinations(reordered, ExactReferenceEngine.Run(reordered), out var reorderedStates, Ct)));
        Assert.Equal(visited, reorderedStates);
    }

    [Fact]
    public void UsesRemainingCapacitiesAndRequiresAnUnambiguousAnchor()
    {
        var invoices = new[] { Invoice(10, 900) with { OutstandingMinor = 400 }, Invoice(11, 600), Invoice(12, 600) };
        var payment = Payment(100, 1500) with
        {
            AvailableMinor = 1000, HasAllocationHistory = true, Reference = invoices[0].Reference.ToLowerInvariant()
        };
        var snapshot = Snapshot(invoices[..2], [payment]);
        var match = Assert.Single(Evaluate(snapshot)[payment.Id].Combinations);
        Assert.Equal([new(Id(10), 400), new(Id(11), 600)], match.Lines);
        Assert.Contains(match.SupportingEvidence, text => text.Contains("normalized", StringComparison.Ordinal));
        var ambiguous = snapshot with { Invoices = [.. snapshot.Invoices, invoices[2] with { Reference = invoices[0].Reference }] };
        Assert.Equal(SubsetSearchStatus.ContradictoryEvidence, Evaluate(ambiguous)[payment.Id].Status);

        var conflicting = snapshot with { Transactions = [payment with { CounterpartyKey = "different" }] };
        Assert.Equal(SubsetSearchStatus.ContradictoryEvidence, Evaluate(conflicting)[payment.Id].Status);
        var unreferenced = snapshot with { Transactions = [payment with { Reference = "another-reference" }] };
        Assert.Equal(SubsetSearchStatus.ContradictoryEvidence, Evaluate(unreferenced)[payment.Id].Status);
        Assert.Empty(Evaluate(snapshot with { Transactions = [payment with { AvailableMinor = 999, Reference = null }] })
            [payment.Id].Combinations);
    }

    [Fact]
    public void SeparatesDistinctDuplicateLookingBankRecordsAndUsesPostRunBalances()
    {
        var invoices = new[] { Invoice(10, 400), Invoice(11, 600) };
        var split = Payment(100, 1000);
        var repeat = Payment(101, 1000);
        var duplicate = Evaluate(Snapshot(invoices, [split, repeat]));
        Assert.Equal(2, duplicate.Count);
        Assert.All(duplicate.Values, value => Assert.Equal(SubsetSearchStatus.ContradictoryEvidence, value.Status));

        var automatic = Payment(102, 400) with { Reference = invoices[0].Reference, BookingDate = Date.AddDays(-1) };
        var outcome = Evaluate(Snapshot(invoices, [split, automatic, Payment(103, long.MinValue)]));
        Assert.Empty(outcome[split.Id].Combinations);
        Assert.False(outcome.ContainsKey(automatic.Id));
        Assert.False(outcome.ContainsKey(Id(103)));
    }

    [Fact]
    public void LimitsCandidatePoolStatesRunAndResultsIndependently()
    {
        var payment = Payment(100, 1000);
        var invoices = Enumerable.Range(10, 25).Select(index => Invoice(index, 100)).ToArray();
        Assert.Equal(SubsetSearchStatus.CandidateLimit, Evaluate(Snapshot(invoices, [payment]))[payment.Id].Status);

        var payments = Enumerable.Range(100, 27).Select(index => Payment(index, 1000 + index)).ToArray();
        var snapshot = Snapshot(invoices[..24], payments);
        var results = SubsetMatching.Find(snapshot, ExactReferenceEngine.Run(snapshot), out var states, Ct);
        Assert.Equal(SubsetMatching.StatesPerRun, states);
        Assert.Equal(24, results.Values.Count(value => value.Status == SubsetSearchStatus.StateLimit));
        Assert.Equal(3, results.Values.Count(value => value.Status == SubsetSearchStatus.RunLimit));
        Assert.All(results.Values, value => Assert.Empty(value.Combinations));

        var alternatives = Evaluate(Snapshot(invoices[..5], [payment with { AmountMinor = 200, AvailableMinor = 200 }]))[payment.Id];
        Assert.Equal(SubsetSearchStatus.ResultLimit, alternatives.Status);
        Assert.Equal(SubsetMatching.ResultLimit, alternatives.Combinations.Length);
    }

    [Fact]
    public void BoundsLongMinorUnitsAndRejectsInvalidSnapshotScope()
    {
        var payment = Payment(100, long.MaxValue);
        var invoices = new[] { Invoice(10, long.MaxValue - 2), Invoice(11, 2), Invoice(12, long.MaxValue - 1) };
        var snapshot = Snapshot(invoices, [payment]);
        var combination = Assert.Single(Evaluate(snapshot)[payment.Id].Combinations);
        Assert.Equal(long.MaxValue, combination.TotalMinor);
        Assert.Throws<ArgumentException>(() => Evaluate(snapshot with { Transactions = [payment with { Currency = "USD" }] }));
        Assert.Throws<ArgumentException>(() => Evaluate(snapshot with { Transactions = [payment with { BankAccountId = Id(99) }] }));
        Assert.Throws<ArgumentException>(() => Evaluate(snapshot with { Invoices = [invoices[0] with { OrganizationId = Id(99) }] }));
        Assert.Throws<ArgumentException>(() => Evaluate(snapshot with { Invoices = [invoices[0] with { Currency = "USD" }] }));
        Assert.Throws<ArgumentException>(() => Evaluate(snapshot with
        {
            Invoices = Enumerable.Range(1, ExactReferenceEngine.RecordLimit + 1).Select(index => Invoice(index, 1)).ToArray()
        }));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() => InvestigationEngine.ObserveWithCombinations(snapshot,
            ExactReferenceEngine.Run(snapshot), out _, canceled.Token));
    }

    [Fact]
    public void SeededGoldenEnumerationAgreesWithAnIndependentBitmaskOracle()
    {
        var random = new Random(187);
        for (var sample = 0; sample < 100; sample++)
        {
            long[] amounts = Enumerable.Range(0, 7).Select(_ => (long)random.Next(1, 30)).ToArray();
            var target = random.Next(15, 70);
            var snapshot = Snapshot(amounts.Select((amount, index) => Invoice(index + 10, amount)).ToArray(), [Payment(100, target)]);
            var expected = Enumerable.Range(1, (1 << amounts.Length) - 1)
                .Select(mask => Enumerable.Range(0, amounts.Length).Where(index => (mask & (1 << index)) != 0).ToArray())
                .Where(indexes => indexes.Length is >= 2 and <= 4 && indexes.Sum(index => amounts[index]) == target)
                .Select(indexes => string.Join("/", indexes.Select(index => Id(index + 10)))).Order(StringComparer.Ordinal).ToArray();
            var result = Evaluate(snapshot)[Id(100)];
            var actual = result.Combinations.Select(combo => string.Join("/", combo.Lines.Select(line => line.InvoiceId)))
                .Order(StringComparer.Ordinal).ToArray();
            if (expected.Length > 5)
            {
                Assert.Equal(SubsetSearchStatus.ResultLimit, result.Status);
                Assert.Equal(5, actual.Length);
                Assert.All(actual, key => Assert.Contains(key, expected));
            }
            else
            {
                Assert.Equal(SubsetSearchStatus.Complete, result.Status);
                Assert.Equal(expected, actual);
            }
        }
    }

    private static Dictionary<Guid, SubsetSearch> Evaluate(ReconciliationSnapshot snapshot)
        => SubsetMatching.Find(snapshot, ExactReferenceEngine.Run(snapshot), out _, Ct);

    private static Guid Id(int value) => new(value, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
    private static InvoiceInput Invoice(int id, long amount) => new(Id(id), Organization, Id(3), "ubl-tr",
        $"INV-{id:D4}", Id(id + 5000), "issuer", "payer", Date.AddDays(-4), "TRY", "/invoice", amount, amount);
    private static PaymentInput Payment(int id, long amount) => new(Id(id), Organization, Account, Id(3), "bank",
        $"bank-{id:D4}", null, "payer", Date, "TRY", "row", amount, Math.Max(0, amount));
    private static ReconciliationSnapshot Snapshot(InvoiceInput[] invoices, PaymentInput[] payments)
        => new(Organization, Account, "bank", Date.AddDays(2), invoices, payments);
}
