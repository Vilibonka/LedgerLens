namespace LedgerLens.Domain.Reconciliation;

public static class ExactReferenceEngine
{
    public const string Version = "exact-reference-v2";
    public const string LegacyVersion = "exact-reference-v1";
    public const string InvoiceSource = "ubl-tr";
    public const int RecordLimit = 2_000;
    public const int EvidenceLimit = 8;

    public static ReconciliationSnapshot OrdinalSnapshot(ReconciliationSnapshot snapshot) => snapshot with
    {
        Invoices = snapshot.Invoices.OrderBy(value => value.IssueDate).ThenBy(value => value.Reference, StringComparer.Ordinal)
            .ThenBy(value => value.IssuerKey, StringComparer.Ordinal).ThenBy(value => value.SourceUuid).ThenBy(value => value.Id).ToArray(),
        Transactions = snapshot.Transactions.OrderBy(value => value.BookingDate).ThenBy(value => value.ExternalKey, StringComparer.Ordinal)
            .ThenBy(value => value.Id).ToArray(),
        ImportConflicts = snapshot.ImportConflicts?.OrderBy(value => value.Id).ToArray()
    };

    public static ReconciliationOutcome Run(ReconciliationSnapshot snapshot)
    {
        Validate(snapshot);
        var ordered = OrdinalSnapshot(snapshot);
        var byReference = ordered.Invoices.GroupBy(value => value.Reference, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        var remaining = ordered.Invoices.ToDictionary(value => value.Id, value => value.OutstandingMinor);
        var repeats = ordered.Transactions.Where(value => value.AmountMinor > 0 && !string.IsNullOrWhiteSpace(value.Reference))
            .GroupBy(RepeatKey).Where(group => group.Skip(1).Any()).Select(group => group.Key).ToHashSet();

        var invoiceConflicts = ordered.ImportConflicts?.Select(value => value.InvoiceId).OfType<Guid>().ToHashSet() ?? [];
        var paymentConflicts = ordered.ImportConflicts?.Select(value => value.TransactionId).OfType<Guid>().ToHashSet() ?? [];
        var decisions = ordered.Transactions.Select(payment => Match(payment, byReference, remaining, repeats,
            invoiceConflicts, paymentConflicts.Contains(payment.Id))).ToArray();
        var invoices = ordered.Invoices.Select(invoice => new InvoiceResult(invoice.Id, invoice.OutstandingMinor,
            checked(invoice.OutstandingMinor - remaining[invoice.Id]), remaining[invoice.Id])).ToArray();
        VerifyConservation(ordered.Transactions, decisions, invoices);
        return new(ordered.OrganizationId, ordered.BankAccountId, ordered.Cutoff, decisions, invoices);
    }

    private static PaymentDecision Match(PaymentInput payment, Dictionary<string, InvoiceInput[]> references,
        Dictionary<Guid, long> remaining, HashSet<(string?, DateOnly, long, string?)> repeats,
        HashSet<Guid> invoiceConflicts, bool paymentConflict)
    {
        PaymentDecision WithoutMatch(MatchStatus status, MatchReason reason, int count = 0, Guid[]? ids = null,
            InvoiceInput? invoice = null, long? before = null)
            => new(payment.Id, invoice?.Id, status, reason, count, ids ?? [], payment.AvailableMinor, 0,
                payment.AvailableMinor, before, before);

        if (payment.AmountMinor < 0)
            return WithoutMatch(MatchStatus.Excluded, MatchReason.Outgoing);
        if (payment.AvailableMinor == 0)
            return WithoutMatch(MatchStatus.Excluded, MatchReason.AlreadyAllocated);
        if (paymentConflict)
            return WithoutMatch(MatchStatus.Unresolved, MatchReason.ImportConflict);
        if (payment.HasAllocationHistory || payment.AvailableMinor < payment.AmountMinor)
            return WithoutMatch(MatchStatus.Unresolved, MatchReason.PreviousAllocation);
        if (string.IsNullOrWhiteSpace(payment.Reference))
            return WithoutMatch(MatchStatus.Unmatched, MatchReason.MissingReference);
        if (!references.TryGetValue(payment.Reference, out var candidates))
            return WithoutMatch(MatchStatus.Unmatched, MatchReason.NoInvoice);

        var count = EligibleCount(candidates, payment.BookingDate);
        if (count == 0)
            return WithoutMatch(MatchStatus.Unresolved, MatchReason.InvoiceAfterPayment, 0, [candidates[0].Id]);
        if (count != 1)
            return WithoutMatch(MatchStatus.Unresolved, MatchReason.AmbiguousReference, count,
                candidates.Take(Math.Min(count, EvidenceLimit)).Select(value => value.Id).ToArray());

        var invoice = candidates[0];
        var before = remaining[invoice.Id];
        Guid[] evidence = [invoice.Id];
        if (invoiceConflicts.Contains(invoice.Id))
            return WithoutMatch(MatchStatus.Unresolved, MatchReason.ImportConflict, 1, evidence, invoice, before);
        if (invoice.Source != InvoiceSource || string.IsNullOrWhiteSpace(invoice.IssuerKey) || string.IsNullOrWhiteSpace(invoice.BuyerKey))
            return WithoutMatch(MatchStatus.Unresolved, MatchReason.UnsupportedInvoiceContext, 1, evidence, invoice, before);
        if (!string.IsNullOrEmpty(payment.CounterpartyKey) && payment.CounterpartyKey != invoice.BuyerKey)
            return WithoutMatch(MatchStatus.Unresolved, MatchReason.CounterpartyConflict, 1, evidence, invoice, before);
        if (repeats.Contains(RepeatKey(payment)))
            return WithoutMatch(MatchStatus.Unresolved, MatchReason.SuspectedRepeat, 1, evidence, invoice, before);
        if (before == 0)
            return WithoutMatch(MatchStatus.Unresolved, MatchReason.InvoiceAlreadyPaid, 1, evidence, invoice, before);
        if (payment.AvailableMinor > before)
            return WithoutMatch(MatchStatus.Unresolved, MatchReason.ExcessPayment, 1, evidence, invoice, before);

        var amount = payment.AvailableMinor;
        var after = checked(before - amount);
        remaining[invoice.Id] = after;
        return new(payment.Id, invoice.Id, after == 0 ? MatchStatus.Matched : MatchStatus.Partial,
            MatchReason.ExactReference, 1, evidence, amount, amount, 0, before, after);
    }

    private static int EligibleCount(InvoiceInput[] candidates, DateOnly bookingDate)
    {
        var lower = 0;
        var upper = candidates.Length;
        while (lower < upper)
        {
            var middle = lower + (upper - lower) / 2;
            if (candidates[middle].IssueDate <= bookingDate)
                lower = middle + 1;
            else
                upper = middle;
        }

        return lower;
    }

    private static (string?, DateOnly, long, string?) RepeatKey(PaymentInput value)
        => (value.Reference, value.BookingDate, value.AmountMinor, string.IsNullOrEmpty(value.CounterpartyKey) ? null : value.CounterpartyKey);

    private static void Validate(ReconciliationSnapshot snapshot)
    {
        if (snapshot.OrganizationId == Guid.Empty || snapshot.BankAccountId == Guid.Empty || string.IsNullOrWhiteSpace(snapshot.BankSource)
            || snapshot.Invoices.Length > RecordLimit || snapshot.Transactions.Length > RecordLimit)
            throw new ArgumentException("Invalid snapshot scope or record limit.", nameof(snapshot));

        var invoiceIds = new HashSet<Guid>();
        foreach (var invoice in snapshot.Invoices)
        {
            if (invoice.Id == Guid.Empty || !invoiceIds.Add(invoice.Id) || invoice.OrganizationId != snapshot.OrganizationId
                || invoice.Currency != TryMoney.Currency || invoice.IssueDate > snapshot.Cutoff
                || invoice.PayableMinor <= 0 || invoice.OutstandingMinor < 0 || invoice.OutstandingMinor > invoice.PayableMinor)
                throw new ArgumentException("Invalid invoice scope, currency, date or balance.", nameof(snapshot));
        }

        var transactionIds = new HashSet<Guid>();
        var externalIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var transaction in snapshot.Transactions)
        {
            if (transaction.Id == Guid.Empty || !transactionIds.Add(transaction.Id) || !externalIds.Add(transaction.ExternalKey)
                || transaction.OrganizationId != snapshot.OrganizationId || transaction.BankAccountId != snapshot.BankAccountId
                || transaction.Source != snapshot.BankSource || transaction.Currency != TryMoney.Currency
                || transaction.BookingDate > snapshot.Cutoff || transaction.AmountMinor == 0 || transaction.AvailableMinor < 0
                || (transaction.AvailableMinor != 0 && (transaction.AvailableMinor > transaction.AmountMinor
                    || (!transaction.HasAllocationHistory && transaction.AvailableMinor != transaction.AmountMinor))))
                throw new ArgumentException("Invalid bank transaction scope, currency, date or balance.", nameof(snapshot));
        }
    }

    private static void VerifyConservation(PaymentInput[] inputs, PaymentDecision[] decisions, InvoiceResult[] invoices)
    {
        Int128 fromTransactions = 0, toInvoices = 0;
        for (var index = 0; index < inputs.Length; index++)
        {
            var decision = decisions[index];
            if (decision.TransactionId != inputs[index].Id || decision.AvailableBefore != inputs[index].AvailableMinor
                || decision.AvailableBefore < 0 || decision.AllocatedMinor < 0 || decision.AvailableAfter < 0
                || checked(decision.AvailableBefore - decision.AllocatedMinor) != decision.AvailableAfter)
                throw new InvalidOperationException("The payment conservation check failed.");
            fromTransactions = checked(fromTransactions + decision.AllocatedMinor);
        }

        foreach (var invoice in invoices)
        {
            if (invoice.AllocatedMinor < 0 || invoice.OutstandingAfter < 0
                || checked(invoice.OutstandingBefore - invoice.AllocatedMinor) != invoice.OutstandingAfter)
                throw new InvalidOperationException("The invoice conservation check failed.");
            toInvoices = checked(toInvoices + invoice.AllocatedMinor);
        }

        if (fromTransactions != toInvoices)
            throw new InvalidOperationException("Allocation totals do not conserve funds.");
    }
}
