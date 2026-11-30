using System.Text;
using System.Text.Json.Serialization;

namespace LedgerLens.Domain.Reconciliation;

public enum CandidateStrategy { ExactReference, NormalizedReference, CorroboratedAmount }
public enum DiscrepancyKind
{
    MissingPayment, Underpayment, Overpayment, SuspectedDuplicatePayment, UnmatchedBankTransaction,
    AmbiguousMatch, ConflictingEvidence, UnexplainedDifference, AllocationReview,
    MissingSettlement, MissingOrIncorrectRule, GrossMismatch, IncorrectCommission, IncorrectProcessingFee,
    IncorrectTransactionFee, RefundMismatch, UnexpectedDeduction, UnexplainedResidual, UnderpaidSettlement,
    OverpaidSettlement, SettlementUnresolved, SettlementBankEvidence
}
public enum InvestigationStatus { Open, EvidenceRequested, Resolved }
public enum ReviewAction { RequestEvidence, ConfirmCandidate, RejectCandidate, Allocate, Reverse, Resolve, Reopen }

public sealed record MatchCandidate(Guid InvoiceId, CandidateStrategy Strategy, int Score, string Rationale,
    string[] SupportingEvidence, string[] Contradictions, string[] MissingEvidence,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long ProposedMinor,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long InvoiceRemainingMinor,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long PaymentRemainingMinor,
    string ReviewReason);

public sealed record Discrepancy(DiscrepancyKind Kind, string ConditionKey, Guid? TransactionId, Guid? InvoiceId,
    Guid[] RelatedTransactionIds,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long? ExpectedMinor,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long? ActualMinor,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long? DifferenceMinor,
    string[] ConfirmedEvidence, string[] PossibleCauses, string[] MissingEvidence, bool? Overdue,
    int CandidateCount, MatchCandidate[] Candidates)
{
    public Guid? AllocationId { get; init; }
    public ImportConflictInput? RejectedImport { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SubsetSearch? SubsetSearch { get; init; }
}

public static class InvestigationEngine
{
    public const string Version = "investigation-v1";
    public const int CandidateWindowDays = 30;

    public static Discrepancy[] ObserveWithCombinations(ReconciliationSnapshot snapshot, ReconciliationOutcome outcome,
        out int statesExplored, CancellationToken ct = default)
    {
        var observations = Observe(snapshot, outcome, ct);
        var searches = SubsetMatching.Find(snapshot, outcome, out statesExplored, ct);
        for (var index = 0; index < observations.Length; index++)
        {
            var observation = observations[index];
            if (observation.RejectedImport is null && observation.TransactionId is { } transactionId
                && searches.TryGetValue(transactionId, out var search))
                observations[index] = observation with { SubsetSearch = search };
        }

        return observations;
    }

    public static Discrepancy[] Observe(ReconciliationSnapshot snapshot, ReconciliationOutcome outcome, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var observations = new List<Discrepancy>();
        var invoices = ExactReferenceEngine.OrdinalSnapshot(snapshot).Invoices;
        var invoiceBalances = outcome.Invoices.ToDictionary(value => value.InvoiceId, value => value.OutstandingAfter);
        var payments = snapshot.Transactions.ToDictionary(value => value.Id);
        var normalized = invoices.ToDictionary(value => value.Id, value => NormalizeReference(value.Reference));
        var conflictedInvoices = snapshot.ImportConflicts?.Select(value => value.InvoiceId).OfType<Guid>().ToHashSet() ?? [];
        var conflictedPayments = snapshot.ImportConflicts?.Select(value => value.TransactionId).OfType<Guid>().ToHashSet() ?? [];
        var repeats = snapshot.Transactions.Where(value => value.AmountMinor > 0 && !string.IsNullOrWhiteSpace(value.Reference))
            .GroupBy(value => (value.Reference, value.BookingDate, value.AmountMinor, Counterparty: value.CounterpartyKey ?? ""))
            .Where(group => group.Skip(1).Any()).ToDictionary(group => group.Key,
                group => group.Select(value => value.Id).Order().Take(ExactReferenceEngine.EvidenceLimit + 1).ToArray());

        foreach (var decision in outcome.Transactions.Where(value => value.AvailableAfter > 0))
        {
            ct.ThrowIfCancellationRequested();
            var payment = payments[decision.TransactionId];
            var reference = NormalizeReference(payment.Reference);
            var ranked = invoices.Select(invoice => (Invoice: invoice, Strategy: Strategy(payment, decision, invoice,
                    invoiceBalances[invoice.Id], reference, normalized[invoice.Id])))
                .Where(value => value.Strategy is not null).OrderBy(value => value.Strategy).ToArray();
            var candidates = ranked.Take(ExactReferenceEngine.EvidenceLimit)
                .Select(value => Candidate(payment, decision, value.Invoice, invoiceBalances[value.Invoice.Id], value.Strategy!.Value,
                    conflictedPayments.Contains(payment.Id) || conflictedInvoices.Contains(value.Invoice.Id)))
                .ToArray();
            var duplicate = repeats.GetValueOrDefault((payment.Reference, payment.BookingDate, payment.AmountMinor,
                payment.CounterpartyKey ?? ""))?.Where(id => id != payment.Id).Take(ExactReferenceEngine.EvidenceLimit).ToArray() ?? [];
            var topCount = ranked.Length == 0 ? 0 : ranked.Count(candidate => candidate.Strategy == ranked[0].Strategy);
            if (decision.Reason == MatchReason.SuspectedRepeat || duplicate.Length > 0)
            {
                observations.Add(PaymentCase(DiscrepancyKind.SuspectedDuplicatePayment, payment.Id, decision.AvailableAfter,
                    null, null, duplicate, candidates, ranked.Length,
                    "Distinct source transactions share the reference, booking date, amount and available payer evidence.",
                    "The payer may have sent the funds twice or sent legitimate independent payments.",
                    "Independent bank evidence confirming the purpose of each transfer."));
            }

            var kind = decision.Reason switch
            {
                MatchReason.CounterpartyConflict or MatchReason.InvoiceAfterPayment or MatchReason.ImportConflict => DiscrepancyKind.ConflictingEvidence,
                MatchReason.AmbiguousReference => DiscrepancyKind.AmbiguousMatch,
                MatchReason.ExcessPayment or MatchReason.InvoiceAlreadyPaid => DiscrepancyKind.Overpayment,
                MatchReason.SuspectedRepeat => DiscrepancyKind.SuspectedDuplicatePayment,
                _ when topCount > 1 => DiscrepancyKind.AmbiguousMatch,
                _ when candidates.FirstOrDefault()?.Contradictions.Length > 0 => DiscrepancyKind.ConflictingEvidence,
                MatchReason.UnsupportedInvoiceContext or MatchReason.PreviousAllocation => DiscrepancyKind.UnexplainedDifference,
                _ => DiscrepancyKind.UnmatchedBankTransaction
            };
            if (kind == DiscrepancyKind.SuspectedDuplicatePayment)
                continue;

            var expected = kind == DiscrepancyKind.Overpayment ? decision.InvoiceBefore : null;
            var evidence = kind switch
            {
                DiscrepancyKind.AmbiguousMatch => "Multiple invoice identities have comparable evidence.",
                DiscrepancyKind.ConflictingEvidence => "Reference, invoice date or counterparty evidence conflicts.",
                DiscrepancyKind.Overpayment => "Available funds exceed the uniquely referenced invoice balance.",
                _ => "An incoming bank credit has an unallocated balance."
            };
            observations.Add(PaymentCase(kind, payment.Id, decision.AvailableAfter, expected, decision.InvoiceId, [],
                candidates, ranked.Length, evidence,
                "Remittance may cover another invoice, a split payment, or an unrecorded obligation.",
                "Remittance instructions or an independent confirmation from the counterparty."));
        }

        foreach (var invoice in invoices.Where(value => invoiceBalances[value.Id] > 0))
        {
            var actual = checked(invoice.PayableMinor - invoiceBalances[invoice.Id]);
            var kind = actual == 0 ? DiscrepancyKind.MissingPayment : DiscrepancyKind.Underpayment;
            var overdue = invoice.DueDate is { } due ? due < snapshot.Cutoff : (bool?)null;
            observations.Add(new(kind, invoice.Id.ToString("N"), null, invoice.Id, [], invoice.PayableMinor, actual,
                checked(actual - invoice.PayableMinor),
                [actual == 0 ? "No active allocation is recorded for the invoice." : "Active allocations cover part of the invoice.",
                    overdue switch { true => "The known due date is before the cutoff.", false => "The known due date has not passed at cutoff.",
                        null => "The invoice does not have a known due date." }],
                ["Payment may be pending, split, or present in another statement."],
                ["Evidence of any other payment or settlement."], overdue, 0, []));
        }

        foreach (var conflict in snapshot.ImportConflicts ?? [])
        {
            observations.Add(new(DiscrepancyKind.ConflictingEvidence, $"import:{conflict.InvoiceId ?? conflict.TransactionId:N}",
                conflict.TransactionId, conflict.InvoiceId, [], null, null, null,
                ["An upload was rejected because its source identity conflicts with an accepted record."],
                ["A corrected export or an inconsistent source document may explain the conflicting claim."],
                ["A verified correction from the source and confirmation of the original record."], null, 0, [])
            {
                RejectedImport = conflict
            });
        }

        return observations.ToArray();
    }

    private static Discrepancy PaymentCase(DiscrepancyKind kind, Guid transactionId, long actual, long? expected,
        Guid? invoiceId, Guid[] related, MatchCandidate[] candidates, int count, string evidence, string cause, string missing)
        => new(kind, transactionId.ToString("N"), transactionId, invoiceId, related, expected, actual,
            expected is { } value ? checked(actual - value) : null, [evidence], [cause], [missing], null, count, candidates);

    private static CandidateStrategy? Strategy(PaymentInput payment, PaymentDecision decision, InvoiceInput invoice,
        long outstanding, string? paymentReference, string? invoiceReference)
    {
        if (!string.IsNullOrWhiteSpace(payment.Reference) && payment.Reference == invoice.Reference)
            return CandidateStrategy.ExactReference;

        var days = payment.BookingDate.DayNumber - invoice.IssueDate.DayNumber;
        if (days is < 0 or > CandidateWindowDays)
            return null;
        if (paymentReference is not null && paymentReference == invoiceReference)
            return CandidateStrategy.NormalizedReference;
        return decision.AvailableAfter == outstanding && !string.IsNullOrWhiteSpace(payment.CounterpartyKey)
            && payment.CounterpartyKey == invoice.BuyerKey ? CandidateStrategy.CorroboratedAmount : null;
    }

    private static MatchCandidate Candidate(PaymentInput payment, PaymentDecision decision, InvoiceInput invoice,
        long outstanding, CandidateStrategy strategy, bool sourceConflict)
    {
        var days = payment.BookingDate.DayNumber - invoice.IssueDate.DayNumber;
        var inWindow = days is >= 0 and <= CandidateWindowDays;
        var consistent = !string.IsNullOrWhiteSpace(payment.CounterpartyKey) && payment.CounterpartyKey == invoice.BuyerKey;
        var comparable = !string.IsNullOrWhiteSpace(payment.CounterpartyKey) && !string.IsNullOrWhiteSpace(invoice.BuyerKey);
        var equalAmount = decision.AvailableAfter == outstanding;
        var exact = strategy == CandidateStrategy.ExactReference;
        var normalized = strategy == CandidateStrategy.NormalizedReference;

        var support = new List<string>();
        var conflicts = new List<string>();
        var missing = new List<string>();
        if (exact)
            support.Add("Source references match exactly.");
        else if (normalized)
            support.Add("References match after case and separator normalization.");
        else if (!string.IsNullOrWhiteSpace(payment.Reference))
            conflicts.Add("The supplied reference does not identify this invoice.");
        else
            missing.Add("The bank record has no invoice reference.");
        if (consistent)
            support.Add("Bank counterparty matches the invoice buyer.");
        else if (comparable)
            conflicts.Add("Bank counterparty differs from the invoice buyer.");
        else
            missing.Add("A source counterparty or invoice buyer identifier is absent.");
        if (inWindow)
            support.Add($"Payment was booked {days} days after invoice issuance.");
        else if (days < 0)
            conflicts.Add("Payment predates the invoice.");
        else
            support.Add("Exact reference retained outside the 30-day suggestion window.");
        if (equalAmount)
            support.Add("Available bank funds equal the outstanding invoice balance.");
        if (outstanding == 0)
            conflicts.Add("The invoice has no outstanding balance.");
        else if (decision.AvailableAfter > outstanding)
            conflicts.Add("Available bank funds exceed the outstanding invoice balance.");
        if (sourceConflict)
            conflicts.Add("A rejected upload conflicts with an accepted source identity.");
        if (invoice.Source != ExactReferenceEngine.InvoiceSource || string.IsNullOrWhiteSpace(invoice.IssuerKey))
            conflicts.Add("The invoice source or issuer context is unsupported.");

        var amount = Math.Min(decision.AvailableAfter, outstanding);
        return new(invoice.Id, strategy, exact ? 100 : normalized ? 80 : 60,
            exact ? "100 for exact reference evidence." : normalized ? "80 for normalized reference evidence."
                : "60 for corroborated available amount, buyer and booking interval.",
            support.ToArray(), conflicts.ToArray(), missing.ToArray(), amount, checked(outstanding - amount),
            checked(decision.AvailableAfter - amount),
            decision.Reason is MatchReason.MissingReference or MatchReason.NoInvoice
                ? "The automatic exact-reference policy could not establish this match."
                : $"The automatic exact-reference policy reported {decision.Reason}.");
    }

    public static string? NormalizeReference(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
            return null;

        var result = new StringBuilder(reference.Length);
        foreach (var character in reference)
        {
            if (char.IsAsciiLetterOrDigit(character))
                result.Append(char.ToUpperInvariant(character));
            else if (character is not (' ' or '-' or '_' or '.' or '/'))
                return null;
        }
        return result.Length == 0 ? null : result.ToString();
    }
}
