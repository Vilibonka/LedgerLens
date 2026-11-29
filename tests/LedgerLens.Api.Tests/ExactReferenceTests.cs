using System.Diagnostics;
using LedgerLens.Domain.Reconciliation;
using Xunit;

namespace LedgerLens.Api.Tests;

public sealed class ExactReferenceTests(ITestOutputHelper output)
{
    private static readonly Guid Org = Id(1);
    private static readonly Guid Bank = Id(2);
    private static readonly DateOnly Cutoff = new(2026, 11, 30);
    private const string Payer = "VKN:0000000001";

    [Fact]
    public void IndependentPaymentsSettleInvoiceAndPreservePartialAndExcessBalances()
    {
        var invoice = Invoice(1, "FULL", 100_000);
        var partial = Invoice(2, "PARTIAL", 80_000);
        var excess = Invoice(3, "EXCESS", 1_000);
        var snapshot = Snapshot([invoice, partial, excess],
            [Payment(1, "FULL", 60_000), Payment(2, "FULL", 40_000, day: 5),
                Payment(3, "PARTIAL", 50_000), Payment(4, "FULL", 10_000, day: 6), Payment(5, "EXCESS", 1_001)]);

        var outcome = ExactReferenceEngine.Run(snapshot);
        AssertPayment(outcome, 1, MatchStatus.Partial, MatchReason.ExactReference, 60_000, 0, 100_000, 40_000);
        AssertPayment(outcome, 2, MatchStatus.Matched, MatchReason.ExactReference, 40_000, 0, 40_000, 0);
        AssertPayment(outcome, 3, MatchStatus.Partial, MatchReason.ExactReference, 50_000, 0, 80_000, 30_000);
        AssertPayment(outcome, 4, MatchStatus.Unresolved, MatchReason.InvoiceAlreadyPaid, 0, 10_000, 0, 0);
        AssertPayment(outcome, 5, MatchStatus.Unresolved, MatchReason.ExcessPayment, 0, 1_001, 1_000, 1_000);
        Assert.Equal(0L, outcome.Invoices.Single(value => value.InvoiceId == invoice.Id).OutstandingAfter);
        Assert.Equal(30_000L, outcome.Invoices.Single(value => value.InvoiceId == partial.Id).OutstandingAfter);
    }

    [Fact]
    public void LeavesAmbiguityCounterpartyConflictsAndRepeatedEvidenceUnresolved()
    {
        var invoice = Invoice(1, "SHARED", 50_000);
        var otherIssuer = Invoice(2, "SHARED", 50_000) with { IssuerKey = "VKN:0000000002", OutstandingMinor = 0 };
        var later = Invoice(3, "SHARED", 10_000) with { IssueDate = new(2026, 11, 15) };
        var repeat = Invoice(4, "REPEAT", 100_000);
        var conflict = Invoice(5, "CONFLICT", 10_000);
        var snapshot = Snapshot([invoice, otherIssuer, later, repeat, conflict],
            [Payment(1, "SHARED", 25_000), Payment(2, "REPEAT", 25_000), Payment(3, "REPEAT", 25_000),
             Payment(4, "CONFLICT", 10_000) with { CounterpartyKey = "VKN:0000000031" }]);

        var outcome = ExactReferenceEngine.Run(snapshot);
        AssertPayment(outcome, 1, MatchStatus.Unresolved, MatchReason.AmbiguousReference, 0, 25_000);
        var evidence = outcome.Transactions.Single(value => value.TransactionId == PaymentId(1));
        Assert.Equal(2, evidence.CandidateCount);
        Assert.Equal([invoice.Id, otherIssuer.Id], evidence.CandidateIds);
        AssertPayment(outcome, 2, MatchStatus.Unresolved, MatchReason.SuspectedRepeat, 0, 25_000, 100_000, 100_000);
        AssertPayment(outcome, 3, MatchStatus.Unresolved, MatchReason.SuspectedRepeat, 0, 25_000, 100_000, 100_000);
        AssertPayment(outcome, 4, MatchStatus.Unresolved, MatchReason.CounterpartyConflict, 0, 10_000, 10_000, 10_000);
    }

    [Fact]
    public void EqualAmountsAreIndependentAndNeverReplaceReferenceOrDateEvidence()
    {
        var first = Invoice(1, "FIRST", 10_000);
        var second = Invoice(2, "SECOND", 10_000);
        var later = Invoice(3, "LATER", 10_000) with { IssueDate = new(2026, 11, 15) };
        var unsupported = Invoice(4, "OTHER-SOURCE", 10_000) with { Source = "unsupported" };
        var snapshot = Snapshot([first, second, later, unsupported],
            [Payment(1, "FIRST", 10_000), Payment(2, "SECOND", 10_000),
                Payment(3, null, 10_000), Payment(4, "second", 10_000), Payment(5, "LATER", 10_000),
                Payment(6, "FIRST", -10_000), Payment(7, "FIRST", 10_000, day: 5) with { AvailableMinor = 0 },
                Payment(8, "OTHER-SOURCE", 10_000)]);

        var outcome = ExactReferenceEngine.Run(snapshot);
        AssertPayment(outcome, 1, MatchStatus.Matched, MatchReason.ExactReference, 10_000, 0, 10_000, 0);
        AssertPayment(outcome, 2, MatchStatus.Matched, MatchReason.ExactReference, 10_000, 0, 10_000, 0);
        AssertPayment(outcome, 3, MatchStatus.Unmatched, MatchReason.MissingReference, 0, 10_000);
        AssertPayment(outcome, 4, MatchStatus.Unmatched, MatchReason.NoInvoice, 0, 10_000);
        AssertPayment(outcome, 5, MatchStatus.Unresolved, MatchReason.InvoiceAfterPayment, 0, 10_000);
        AssertPayment(outcome, 6, MatchStatus.Excluded, MatchReason.Outgoing, 0, 0);
        AssertPayment(outcome, 7, MatchStatus.Excluded, MatchReason.AlreadyAllocated, 0, 0);
        AssertPayment(outcome, 8, MatchStatus.Unresolved, MatchReason.UnsupportedInvoiceContext, 0, 10_000, 10_000, 10_000);
    }

    [Fact]
    public void BoundsCandidateEvidenceAndKeepsAllEligibleCandidatesInTheCount()
    {
        var invoices = Enumerable.Range(1, 31).Select(value => Invoice(value, "COLLISION", 50)).ToArray();
        var outcome = ExactReferenceEngine.Run(Snapshot(invoices, [Payment(1, "COLLISION", 50)]));
        var decision = Assert.Single(outcome.Transactions);
        Assert.Equal(MatchReason.AmbiguousReference, decision.Reason);
        Assert.Equal(31, decision.CandidateCount);
        Assert.Equal(8, decision.CandidateIds.Length);
        Assert.Equal(invoices.Take(8).Select(value => value.Id), decision.CandidateIds);
    }

    [Fact]
    public void RejectsInvalidAmountsDuplicateInputsAndDifferentAccountOrganizationOrCurrency()
    {
        var invoice = Invoice(1, "R", 10_000);
        var valid = Payment(1, "R", 10_000);
        foreach (var bad in new[]
        {
            valid with { Currency = "USD" }, valid with { AmountMinor = 0, AvailableMinor = 0 },
            valid with { AvailableMinor = -1 }, valid with { AvailableMinor = 1 },
            valid with { BankAccountId = Id(3) }, valid with { OrganizationId = Id(3) }, valid with { Source = "other" },
            valid with { BookingDate = Cutoff.AddDays(1) }
        })
            Assert.Throws<ArgumentException>(() => ExactReferenceEngine.Run(Snapshot([invoice], [bad])));

        Assert.Throws<ArgumentException>(() => ExactReferenceEngine.Run(Snapshot([invoice, invoice], [valid])));
        Assert.Throws<ArgumentException>(() => ExactReferenceEngine.Run(Snapshot([invoice], [valid, valid])));
        Assert.Throws<ArgumentException>(() => ExactReferenceEngine.Run(Snapshot([invoice with { Currency = "EUR" }], [valid])));
        Assert.Throws<ArgumentException>(() => ExactReferenceEngine.Run(Snapshot([invoice with { OutstandingMinor = 10_001 }], [valid])));
    }

    [Fact]
    public void HandlesSignedBigintBoundariesAndConservesTotalsBeyondInt64()
    {
        var snapshot = Snapshot([Invoice(1, "A", long.MaxValue), Invoice(2, "B", long.MaxValue)],
            [Payment(1, "A", long.MaxValue), Payment(2, "B", long.MaxValue), Payment(3, null, long.MinValue)]);
        var result = ExactReferenceEngine.Run(snapshot);
        Assert.Equal([long.MaxValue, long.MaxValue, 0L], result.Transactions.Select(value => value.AllocatedMinor));
        Assert.All(result.Invoices, value => Assert.Equal(0L, value.OutstandingAfter));
        Assert.Contains($"\"{long.MaxValue}\"", ReconciliationEvidence.Serialize(result));
    }

    [Fact]
    public void SameDayAllocationUsesOrdinalSourceIdentityDespiteShuffledInput()
    {
        var invoice = Invoice(1, "ONE", 100);
        var lower = Payment(1, "ONE", 70) with { ExternalKey = "A-first" };
        var higher = Payment(2, "ONE", 60) with { ExternalKey = "a-second" };
        var snapshot = Snapshot([invoice], [higher, lower]);
        var result = ExactReferenceEngine.Run(snapshot);
        AssertPayment(result, 1, MatchStatus.Partial, MatchReason.ExactReference, 70, 0, 100, 30);
        AssertPayment(result, 2, MatchStatus.Unresolved, MatchReason.ExcessPayment, 0, 60, 30, 30);
        var reversed = snapshot with { Transactions = [lower, higher] };
        Assert.Equal(Canonical(result), Canonical(ExactReferenceEngine.Run(reversed)));
    }

    [Fact]
    public void SeededDeterminismAndPerformanceSanity()
    {
        const int count = 500;
        var invoices = Enumerable.Range(1, count).Select(index => Invoice(index, $"REF{index:D4}", 1000)).ToArray();
        var transactions = invoices.SelectMany((value, index) => new[]
        {
            Payment(index * 2 + 1, value.Reference, 600),
            Payment(index * 2 + 2, value.Reference, 400, day: 5)
        }).ToArray();
        var snapshot = Snapshot(invoices, transactions);
        var baseline = ExactReferenceEngine.Run(snapshot);
        Assert.Equal(count * 2, baseline.Transactions.Count(value => value.AllocatedMinor > 0));
        Assert.All(baseline.Invoices, value => Assert.Equal(0L, value.OutstandingAfter));

        var random = new Random(42);
        random.Shuffle(invoices);
        random.Shuffle(transactions);
        Assert.Equal(Canonical(baseline), Canonical(ExactReferenceEngine.Run(snapshot)));
        const int runs = 20;
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < runs; i++)
            ExactReferenceEngine.Run(snapshot);
        watch.Stop();
        output.WriteLine($"Domain-only sanity: {count} invoices and {transactions.Length} payments, {runs} warm runs, {watch.Elapsed.TotalMilliseconds:F2} ms total.");
    }

    private static void AssertPayment(ReconciliationOutcome outcome, int id, MatchStatus status,
        MatchReason reason, long amount, long after, long? invoiceBefore = null, long? invoiceAfter = null)
    {
        var payment = outcome.Transactions.Single(value => value.TransactionId == PaymentId(id));
        Assert.Equal(status, payment.Status);
        Assert.Equal(reason, payment.Reason);
        Assert.Equal(amount, payment.AllocatedMinor);
        Assert.Equal(after, payment.AvailableAfter);
        Assert.Equal(invoiceBefore, payment.InvoiceBefore);
        Assert.Equal(invoiceAfter, payment.InvoiceAfter);
    }

    private static string Canonical(ReconciliationOutcome value) => ReconciliationEvidence.Digest(ReconciliationEvidence.Serialize(value));
    private static ReconciliationSnapshot Snapshot(InvoiceInput[] invoices, PaymentInput[] payments) =>
        new(Org, Bank, "fixture-bank", Cutoff, invoices, payments);

    private static Guid Id(int value) => new(value, 0, 0, new byte[8]);
    private static Guid PaymentId(int value) => Id(10_000 + value);

    private static InvoiceInput Invoice(int id, string reference, long amount) =>
        new(Id(100 + id), Org, Id(5), "ubl-tr", reference, Id(100 + id), "VKN:0000000000", Payer, new(2026, 11, 1),
            "TRY", "/Invoice[1]", amount, amount);

    private static PaymentInput Payment(int id, string? reference, long amount, int day = 4) =>
        new(PaymentId(id), Org, Bank, Id(6), "fixture-bank", $"TX{id:D4}", reference, Payer, new(2026, 11, day),
            "TRY", "row:2", amount, Math.Max(amount, 0));
}
