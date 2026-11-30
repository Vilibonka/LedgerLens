using LedgerLens.Domain.Reconciliation;

namespace LedgerLens.Benchmarks;

internal sealed record BatchResult(ReconciliationOutcome Outcome, Discrepancy[] Observations, int ExploredStates);

internal sealed class Accuracy
{
    public int TruePositives { get; private set; }
    public int FalsePositives { get; private set; }
    public int FalseNegatives { get; private set; }
    public int NegativePayments { get; private set; }
    public int NegativePaymentsWithPrediction { get; private set; }
    public int PositivePayments { get; private set; }
    public int PositivePaymentsWithPrediction { get; private set; }
    public int CorrectTopRank { get; private set; }
    public int PaymentsWithPrediction => PositivePaymentsWithPrediction + NegativePaymentsWithPrediction;
    public double? Precision => Ratio(TruePositives, TruePositives + FalsePositives);
    public double? Recall => Ratio(TruePositives, TruePositives + FalseNegatives);
    public double? F1 => Ratio(2 * TruePositives, 2 * TruePositives + FalsePositives + FalseNegatives);
    public double? FalsePositiveRate => Ratio(NegativePaymentsWithPrediction, NegativePayments);
    public double? TopRankAccuracy => Ratio(CorrectTopRank, PaymentsWithPrediction);

    public void Record(string? expected, string[] predictions)
    {
        var hit = expected is not null && predictions.Contains(expected);
        TruePositives += hit ? 1 : 0;
        FalsePositives += predictions.Length - (hit ? 1 : 0);
        FalseNegatives += !hit && expected is not null ? 1 : 0;
        if (expected is null)
        {
            NegativePayments++;
            NegativePaymentsWithPrediction += predictions.Length > 0 ? 1 : 0;
        }
        else
        {
            PositivePayments++;
            PositivePaymentsWithPrediction += predictions.Length > 0 ? 1 : 0;
            CorrectTopRank += predictions.FirstOrDefault() == expected ? 1 : 0;
        }
    }

    public static double? Ratio(long numerator, long denominator) => denominator == 0 ? null : (double)numerator / denominator;
}

internal sealed class Evaluation
{
    public Accuracy Proposals { get; } = new();
    public Accuracy Automatic { get; } = new();
    public Accuracy SplitProposals { get; } = new();
    public int EligiblePayments { get; private set; }
    public int FinanciallyUnresolved { get; private set; }
    public int AmbiguousCandidates { get; private set; }
    public int SearchLimited { get; private set; }
    public int InvariantViolations { get; private set; }
    public int ExploredStates { get; private set; }
    public double? UnresolvedRate => Accuracy.Ratio(FinanciallyUnresolved, EligiblePayments);
    public double? AmbiguousCandidateRate => Accuracy.Ratio(AmbiguousCandidates, EligiblePayments);
    public double? SearchLimitedRate => Accuracy.Ratio(SearchLimited, EligiblePayments);

    public void Verify(BenchmarkBatch batch, BatchResult result)
    {
        var paymentInputs = batch.Snapshot.Transactions.ToDictionary(value => value.Id);
        var invoiceInputs = batch.Snapshot.Invoices.ToDictionary(value => value.Id);
        var invoiceOutcomes = result.Outcome.Invoices.ToDictionary(value => value.InvoiceId);
        var outgoing = result.Outcome.Transactions.ToDictionary(value => value.TransactionId);
        var postedByInvoice = new Dictionary<Guid, Int128>();
        var byPayment = result.Observations.Where(value => value.TransactionId is not null)
            .ToLookup(value => value.TransactionId!.Value);
        ExploredStates += result.ExploredStates;
        foreach (var expected in batch.Truth)
        {
            var payment = paymentInputs[expected.Id];
            var decision = outgoing[expected.Id];
            Verify(decision.AvailableBefore == payment.AvailableMinor && decision.AvailableAfter >= 0 && decision.AllocatedMinor >= 0
                && (Int128)decision.AvailableAfter + decision.AllocatedMinor == payment.AvailableMinor);
            if (decision.AllocatedMinor > 0 && decision.InvoiceId is { } invoiceId)
                postedByInvoice[invoiceId] = postedByInvoice.GetValueOrDefault(invoiceId) + decision.AllocatedMinor;

            if (payment.AmountMinor <= 0 || payment.AvailableMinor <= 0)
            {
                Verify(decision.AllocatedMinor == 0 && !byPayment[payment.Id].Any());
                continue;
            }

            EligiblePayments++;
            var truth = expected.Lines.Length == 0 ? null : Key(expected.Lines);
            string[] committed = decision.AllocatedMinor > 0
                ? [Key([new(decision.InvoiceId!.Value, decision.AllocatedMinor)])] : [];
            Automatic.Record(truth, committed);
            if (decision.AvailableAfter <= 0)
                continue;

            FinanciallyUnresolved++;
            var observations = byPayment[payment.Id];
            var singles = observations.SelectMany(value => value.Candidates).Where(value => value.ProposedMinor > 0)
                .Select(value => Key([new(value.InvoiceId, value.ProposedMinor)]));
            var combinations = observations.SelectMany(value => value.SubsetSearch?.Combinations ?? []).ToArray();
            foreach (var combination in combinations)
            {
                Verify(combination.Lines.Length is >= 2 and <= SubsetMatching.CombinationSize
                    && combination.Lines.Select(value => value.InvoiceId).Distinct().Count() == combination.Lines.Length);
                Verify(combination.Lines.Aggregate((Int128)0, (sum, line) => sum + line.ProposedMinor) == combination.TotalMinor
                    && (Int128)combination.TotalMinor + combination.PaymentRemainingMinor == decision.AvailableAfter
                    && combination.PaymentRemainingMinor == 0);
                foreach (var line in combination.Lines)
                {
                    var input = invoiceInputs[line.InvoiceId];
                    Verify(line.ProposedMinor == invoiceOutcomes[line.InvoiceId].OutstandingAfter && line.ProposedMinor > 0
                        && input.OrganizationId == payment.OrganizationId && input.Currency == payment.Currency
                        && input.IssuerKey == combination.IssuerKey && input.BuyerKey == payment.CounterpartyKey
                        && payment.BookingDate.DayNumber - input.IssueDate.DayNumber is >= 0 and <= InvestigationEngine.CandidateWindowDays);
                }
            }
            var groupPredictions = combinations.Select(value => Key(value.Lines)).Distinct().ToArray();
            var predictions = singles.Concat(groupPredictions).Distinct().ToArray();
            Proposals.Record(truth, predictions);
            SplitProposals.Record(expected.Lines.Length >= 2 ? truth : null, groupPredictions);
            if (predictions.Length > 1)
                AmbiguousCandidates++;
            if (observations.Any(value => value.SubsetSearch?.Status is SubsetSearchStatus.CandidateLimit
                or SubsetSearchStatus.StateLimit or SubsetSearchStatus.RunLimit or SubsetSearchStatus.ResultLimit))
                SearchLimited++;
        }
        foreach (var (id, input) in invoiceInputs)
        {
            var invoice = invoiceOutcomes[id];
            Verify(invoice.OutstandingBefore == input.OutstandingMinor && invoice.OutstandingAfter >= 0
                && invoice.AllocatedMinor == postedByInvoice.GetValueOrDefault(id)
                && (Int128)invoice.OutstandingAfter + invoice.AllocatedMinor == input.OutstandingMinor);
        }
    }

    private void Verify(bool condition)
    {
        if (!condition)
            InvariantViolations++;
    }

    private static string Key(CombinationLine[] lines)
        => string.Join("/", lines.OrderBy(value => value.InvoiceId).Select(value => $"{value.InvoiceId:N}:{value.ProposedMinor}"));
}
