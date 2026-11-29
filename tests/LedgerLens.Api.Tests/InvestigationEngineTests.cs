using LedgerLens.Domain.Reconciliation;
using Xunit;

namespace LedgerLens.Api.Tests;

public sealed class InvestigationEngineTests
{
    private static readonly Guid Organization = Id(1);
    private static readonly Guid Account = Id(2);
    private static readonly DateOnly Issue = new(2026, 10, 31);
    private const string Buyer = "VKN:0000000001";

    [Fact]
    public void GoldenPaymentCasesKeepDistinctIssuersAndRankExactNormalizedAndCorroboratedAlternatives()
    {
        var exact = Invoice(1, "AB.12", 3_000);
        var normalized = Invoice(2, "AB-12", 3_000) with { IssuerKey = "VKN:0000000002" };
        var amount = Invoice(3, "AMOUNT", 2_000);
        var payment = Payment(1, "AB.12", 2_000, buyer: Buyer);
        var otherExact = Invoice(4, "AB.12", 3_000) with { IssuerKey = "VKN:0000000003" };
        var collision = Payment(2, "ab_12", 2_500, buyer: Buyer);
        var snapshot = Snapshot([amount, otherExact, normalized, exact], [collision, payment]);

        var observations = Observe(snapshot);
        var ambiguity = ForPayment(observations, payment);
        Assert.Equal(DiscrepancyKind.AmbiguousMatch, ambiguity.Kind);
        Assert.Equal(new[] { (exact.Id, 100), (otherExact.Id, 100), (normalized.Id, 80), (amount.Id, 60) },
            ambiguity.Candidates.Select(value => (value.InvoiceId, value.Score)));
        Assert.Equal(2_000L, ambiguity.Candidates[0].ProposedMinor);
        Assert.Equal(1_000L, ambiguity.Candidates[0].InvoiceRemainingMinor);
        Assert.Equal(0L, ambiguity.Candidates[0].PaymentRemainingMinor);
        Assert.Contains(ambiguity.Candidates[^1].Contradictions, value => value.Contains("supplied reference", StringComparison.Ordinal));

        var normalizedCollision = ForPayment(observations, collision);
        Assert.Equal(DiscrepancyKind.AmbiguousMatch, normalizedCollision.Kind);
        Assert.Equal(new[] { (normalized.Id, 80), (exact.Id, 80), (otherExact.Id, 80) },
            normalizedCollision.Candidates.Select(value => (value.InvoiceId, value.Score)));
        Assert.All(ExactReferenceEngine.Run(snapshot).Transactions, value => Assert.Equal(0L, value.AllocatedMinor));
        Assert.Equal(ReconciliationEvidence.Serialize(observations), ReconciliationEvidence.Serialize(
            Observe(snapshot with { Invoices = snapshot.Invoices.Reverse().ToArray(), Transactions = snapshot.Transactions.Reverse().ToArray() })));
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 1)]
    [InlineData(30, 1)]
    [InlineData(31, 0)]
    public void GoldenDateWindowIsInclusiveOfIssueDateAndDayThirty(int days, int expectedCount)
    {
        var invoice = Invoice(1, "A-12", 1_001);
        var payment = Payment(1, "a_12", 1_000, day: days);
        var item = ForPayment(Observe(Snapshot([invoice], [payment])), payment);
        Assert.Equal(expectedCount, item.CandidateCount);
    }

    [Fact]
    public void GoldenDiscrepanciesUseSignedDifferencesAndPreserveUnknownAmountsAndDueDates()
    {
        var partial = Invoice(1, "PARTIAL", 8_000) with { DueDate = Issue.AddDays(10) };
        var overpaid = Invoice(2, "EXCESS", 2_000);
        var missing = Invoice(3, "MISSING", 1_500);
        var onlyAmount = Invoice(4, "EQUAL-A", 1_000);
        var sameAmount = Invoice(5, "EQUAL-B", 1_000);
        var conflicting = Invoice(6, "CONFLICT", 4_000);
        var supportedPartial = Payment(1, "PARTIAL", 5_000);
        var excess = Payment(2, "EXCESS", 2_200);
        var absent = Payment(3, null, 999, buyer: null);
        var ambiguous = Payment(4, null, 1_000);
        var conflict = Payment(5, "CONFLICT", 4_000, buyer: "VKN:0000000042");
        var snapshot = Snapshot([partial, overpaid, missing, onlyAmount, sameAmount, conflicting],
            [supportedPartial, excess, absent, ambiguous, conflict]);

        var observations = Observe(snapshot);
        var under = Assert.Single(observations, value => value.InvoiceId == partial.Id);
        Assert.Equal((DiscrepancyKind.Underpayment, 8_000L, 5_000L, -3_000L, true),
            (under.Kind, under.ExpectedMinor, under.ActualMinor, under.DifferenceMinor, under.Overdue));
        var missed = Assert.Single(observations, value => value.InvoiceId == missing.Id);
        Assert.Equal((DiscrepancyKind.MissingPayment, 1_500L, 0L, -1_500L, (bool?)null),
            (missed.Kind, missed.ExpectedMinor, missed.ActualMinor, missed.DifferenceMinor, missed.Overdue));
        var over = ForPayment(observations, excess);
        Assert.Equal((DiscrepancyKind.Overpayment, 2_000L, 2_200L, 200L),
            (over.Kind, over.ExpectedMinor, over.ActualMinor, over.DifferenceMinor));
        var unmatched = ForPayment(observations, absent);
        Assert.Equal((DiscrepancyKind.UnmatchedBankTransaction, (long?)null, 999L, (long?)null),
            (unmatched.Kind, unmatched.ExpectedMinor, unmatched.ActualMinor, unmatched.DifferenceMinor));
        var amountOnly = ForPayment(observations, ambiguous);
        Assert.Equal(DiscrepancyKind.AmbiguousMatch, amountOnly.Kind);
        Assert.Equal([60, 60], amountOnly.Candidates.Select(value => value.Score));
        var conflictCase = ForPayment(observations, conflict);
        Assert.Equal(DiscrepancyKind.ConflictingEvidence, conflictCase.Kind);
        Assert.Contains("Bank counterparty differs from the invoice buyer.", Assert.Single(conflictCase.Candidates).Contradictions);
    }

    [Fact]
    public void SuspectedRepeatRequiresReferenceAndRetainsDistinctSourceRecords()
    {
        var invoice = Invoice(1, "AB", 1_000);
        var first = Payment(1, "AB", 1_000);
        var repeat = Payment(2, "AB", 1_000);
        var justEqual = Payment(3, null, 1_000);
        var observations = Observe(Snapshot([invoice], [first, repeat, justEqual]));
        var firstCase = ForPayment(observations, first);
        Assert.Equal(DiscrepancyKind.SuspectedDuplicatePayment, firstCase.Kind);
        Assert.Equal([repeat.Id], firstCase.RelatedTransactionIds);
        Assert.Null(firstCase.ExpectedMinor);
        Assert.Equal([first.Id], ForPayment(observations, repeat).RelatedTransactionIds);
        Assert.Equal(DiscrepancyKind.UnmatchedBankTransaction, ForPayment(observations, justEqual).Kind);
    }

    [Fact]
    public void PreviouslyAllocatedResidualAndRejectedImportRemainReviewable()
    {
        var firstInvoice = Invoice(1, "ONE", 10_000);
        var secondInvoice = Invoice(2, "TWO", 20_000);
        var residual = Payment(1, "ONE", 10_000) with { AvailableMinor = 7_000, HasAllocationHistory = true };
        var contested = Payment(2, "TWO", 20_000);
        var conflict = new ImportConflictInput(Id(80), secondInvoice.Id, null, new string('0', 64), 1, 10_000,
            new DateTimeOffset(2026, 11, 10, 0, 0, 0, TimeSpan.Zero));
        var observations = Observe(Snapshot([firstInvoice, secondInvoice], [residual, contested]) with { ImportConflicts = [conflict] });
        var left = ForPayment(observations, residual);
        Assert.Equal(DiscrepancyKind.UnexplainedDifference, left.Kind);
        Assert.Equal(7_000L, Assert.Single(left.Candidates).ProposedMinor);
        var payment = ForPayment(observations, contested);
        Assert.Equal(DiscrepancyKind.ConflictingEvidence, payment.Kind);
        Assert.Equal(100, Assert.Single(payment.Candidates).Score);
        var rejected = Assert.Single(observations, value => value.RejectedImport is not null);
        Assert.Equal(conflict, rejected.RejectedImport);
        Assert.Null(rejected.ExpectedMinor);
        Assert.Null(rejected.ActualMinor);
        Assert.Null(rejected.DifferenceMinor);
    }

    private static Discrepancy[] Observe(ReconciliationSnapshot snapshot) => InvestigationEngine.Observe(snapshot, ExactReferenceEngine.Run(snapshot));
    private static Discrepancy ForPayment(Discrepancy[] observations, PaymentInput payment) =>
        Assert.Single(observations, value => value.TransactionId == payment.Id);
    private static ReconciliationSnapshot Snapshot(InvoiceInput[] invoices, PaymentInput[] payments) =>
        new(Organization, Account, "fixture-bank", Issue.AddDays(31), invoices, payments);
    private static InvoiceInput Invoice(int id, string reference, long amount) =>
        new(Id(100 + id), Organization, Id(5), "ubl-tr", reference, Id(100 + id), "VKN:0000000000", Buyer, Issue,
            "TRY", "/Invoice[1]", amount, amount);
    private static PaymentInput Payment(int id, string? reference, long amount, int day = 5, string? buyer = Buyer) =>
        new(Id(200 + id), Organization, Account, Id(6), "fixture-bank", $"payment-{id}", reference, buyer,
            Issue.AddDays(day), "TRY", "row:2", amount, amount);
    private static Guid Id(int value) => new(value, 0, 0, new byte[8]);
}
