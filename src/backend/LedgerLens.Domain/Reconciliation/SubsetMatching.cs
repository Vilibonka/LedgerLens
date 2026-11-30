using System.Text.Json.Serialization;

namespace LedgerLens.Domain.Reconciliation;

public enum SubsetSearchStatus
{
    Complete, MissingCounterparty, ContradictoryEvidence, CandidateLimit, StateLimit, RunLimit, ResultLimit
}

public sealed record CombinationLine(Guid InvoiceId,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long ProposedMinor);

public sealed record MatchCombination(string IssuerKey, CombinationLine[] Lines,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long TotalMinor,
    [property: JsonNumberHandling(SnapshotMoney.Handling)] long PaymentRemainingMinor,
    string[] SupportingEvidence, string[] Contradictions, string[] MissingEvidence);

public sealed record SubsetSearch(SubsetSearchStatus Status, string Explanation, MatchCombination[] Combinations);

public static class SubsetMatching
{
    public const string Version = "bounded-subset-sum-v1";
    public const int CandidateLimit = 24;
    public const int CombinationSize = 4;
    public const int StatesPerPayment = 4_096;
    public const int StatesPerRun = 100_000;
    public const int ResultLimit = 5;
    public static readonly TimeSpan OperationalTimeout = TimeSpan.FromSeconds(5);

    // The inputs are the validated snapshot and its exact-reference outcome. Use the post-run balances.
    public static Dictionary<Guid, SubsetSearch> Find(ReconciliationSnapshot snapshot, ReconciliationOutcome outcome,
        out int statesExplored, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var conflictedInvoices = snapshot.ImportConflicts?.Select(value => value.InvoiceId).OfType<Guid>().ToHashSet() ?? [];
        var conflictedPayments = snapshot.ImportConflicts?.Select(value => value.TransactionId).OfType<Guid>().ToHashSet() ?? [];
        var invoices = ExactReferenceEngine.OrdinalSnapshot(snapshot).Invoices;
        var balances = outcome.Invoices.ToDictionary(value => value.InvoiceId, value => value.OutstandingAfter);
        var eligibleByBuyer = invoices
            .Where(invoice => IsSupported(invoice, snapshot.OrganizationId))
            .GroupBy(invoice => invoice.BuyerKey!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        var referenceIndex = invoices.Select(invoice => (Invoice: invoice,
                Reference: InvestigationEngine.NormalizeReference(invoice.Reference)))
            .Where(value => value.Reference is not null)
            .ToLookup(value => value.Reference!, value => value.Invoice, StringComparer.Ordinal);
        var payments = snapshot.Transactions.ToDictionary(value => value.Id);
        var repeats = snapshot.Transactions.Where(value => value.AmountMinor > 0)
            .GroupBy(RepeatKey).Where(group => group.Skip(1).Any()).Select(group => group.Key).ToHashSet();
        var results = new Dictionary<Guid, SubsetSearch>();
        statesExplored = 0;
        foreach (var decision in outcome.Transactions)
        {
            ct.ThrowIfCancellationRequested();
            if (decision.AvailableAfter <= 1)
                continue;
            var payment = payments[decision.TransactionId];
            if (payment.OrganizationId != snapshot.OrganizationId || payment.BankAccountId != snapshot.BankAccountId
                || payment.Source != snapshot.BankSource || payment.Currency != TryMoney.Currency || payment.AmountMinor <= 0
                || payment.BookingDate > snapshot.Cutoff || decision.AvailableAfter > payment.AvailableMinor)
                continue;

            results.Add(payment.Id, Evaluate(payment, decision, ref statesExplored));
        }

        return results;

        SubsetSearch Evaluate(PaymentInput payment, PaymentDecision decision, ref int totalStates)
        {
            var target = decision.AvailableAfter;
            if (repeats.Contains(RepeatKey(payment)))
                return new(SubsetSearchStatus.ContradictoryEvidence,
                    "Distinct bank records share the reference, date, original amount and payer. Obtain independent remittance evidence.", []);
            if (conflictedPayments.Contains(payment.Id)
                || decision.Reason is MatchReason.CounterpartyConflict or MatchReason.InvoiceAfterPayment or MatchReason.ImportConflict
                    or MatchReason.AmbiguousReference)
                return new(SubsetSearchStatus.ContradictoryEvidence,
                    "Conflicting or ambiguous reference, date or source evidence requires independent review.", []);
            if (string.IsNullOrWhiteSpace(payment.CounterpartyKey))
                return new(SubsetSearchStatus.MissingCounterparty,
                    "A bank counterparty identifier is required to find invoices for a combined payment.", []);
            var cohort = eligibleByBuyer.GetValueOrDefault(payment.CounterpartyKey) ?? [];
            InvoiceInput? anchor = null;
            if (!string.IsNullOrWhiteSpace(payment.Reference))
            {
                var key = InvestigationEngine.NormalizeReference(payment.Reference);
                // Reference groups inherit ascending issue date, so only the first two can establish uniqueness.
                var references = key is null ? [] : referenceIndex[key].Take(2)
                    .Where(invoice => invoice.IssueDate <= payment.BookingDate).ToArray();
                if (references.Length != 1 || references[0].BuyerKey != payment.CounterpartyKey
                    || !InWindow(payment, references[0]) || conflictedInvoices.Contains(references[0].Id))
                    return new(SubsetSearchStatus.ContradictoryEvidence,
                        "The supplied reference does not identify a unique, date-eligible invoice with matching payer and consistent source evidence.", []);
                anchor = references[0];
                if (balances[anchor.Id] <= 0 || balances[anchor.Id] >= target || !IsSupported(anchor, snapshot.OrganizationId))
                    return new(SubsetSearchStatus.ContradictoryEvidence,
                        "The referenced invoice cannot participate in a combined payment at the captured balance and issuer scope.", []);
            }

            var firstDay = payment.BookingDate.DayNumber - InvestigationEngine.CandidateWindowDays;
            var stopDay = payment.BookingDate.DayNumber + 1;
            var end = LowerBound(cohort, stopDay);
            var pool = new List<InvoiceInput>();
            var excludedConflict = false;
            for (var index = LowerBound(cohort, firstDay); index < end; index++)
            {
                var invoice = cohort[index];
                if (invoice.Id == anchor?.Id || (anchor is not null && invoice.IssuerKey != anchor.IssuerKey)
                    || balances[invoice.Id] <= 0 || balances[invoice.Id] >= target)
                    continue;
                if (conflictedInvoices.Contains(invoice.Id))
                {
                    excludedConflict = true;
                    continue;
                }
                if (pool.Count == CandidateLimit - (anchor is null ? 0 : 1))
                    return new(SubsetSearchStatus.CandidateLimit,
                        "The eligible invoice pool exceeds the search limit. Investigate the remittance manually.", []);
                pool.Add(invoice);
            }

            var combinations = new List<MatchCombination>();
            var path = new InvoiceInput[CombinationSize];
            var states = 0;
            var status = SubsetSearchStatus.Complete;
            var remainingRunStates = StatesPerRun - totalStates;
            if (anchor is not null)
                path[0] = anchor;
            foreach (var issuer in pool.GroupBy(invoice => invoice.IssuerKey, StringComparer.Ordinal))
            {
                var group = issuer.ToArray();
                var depth = anchor is null ? 0 : 1;
                if (group.Length + depth < 2)
                    continue;
                Search(group, 0, depth, target - (anchor is null ? 0 : balances[anchor.Id]));
                if (status != SubsetSearchStatus.Complete)
                    break;
            }
            totalStates += states;
            var explanation = status switch
            {
                SubsetSearchStatus.RunLimit => "The reconciliation search budget was exhausted. Investigate manually or use a narrower cutoff.",
                SubsetSearchStatus.StateLimit => "The payment search budget was exhausted. Investigate the remittance manually.",
                SubsetSearchStatus.ResultLimit => "Additional combinations exist. The alternatives shown are incomplete and require independent review.",
                _ when combinations.Count > 1 => "Several combinations fit the balance. Independent remittance evidence is required to distinguish them.",
                _ when combinations.Count == 1 => "The combination fits the balance and requires independent review.",
                _ => "No combination of two to four eligible open invoice balances fits the available funds."
            };
            if (excludedConflict)
                explanation += " Invoices with rejected identity conflicts were excluded.";
            return new(status, explanation,
                status is SubsetSearchStatus.RunLimit or SubsetSearchStatus.StateLimit ? [] : combinations.ToArray());

            void Search(InvoiceInput[] group, int start, int depth, long remaining)
            {
                for (var index = start; index < group.Length; index++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (states == remainingRunStates || states == StatesPerPayment)
                    {
                        status = states == StatesPerPayment ? SubsetSearchStatus.StateLimit : SubsetSearchStatus.RunLimit;
                        return;
                    }
                    states++;
                    var invoice = group[index];
                    var amount = balances[invoice.Id];
                    if (amount > remaining)
                        continue;
                    path[depth] = invoice;
                    if (amount == remaining)
                    {
                        if (depth == 0)
                            continue;
                        if (combinations.Count == ResultLimit)
                        {
                            status = SubsetSearchStatus.ResultLimit;
                            return;
                        }
                        var lines = path.AsSpan(0, depth + 1).ToArray()
                            .Select(line => new CombinationLine(line.Id, balances[line.Id])).ToArray();
                        string[] support = ["Bank counterparty matches each invoice buyer.",
                            "All invoices share an issuer and were issued within 30 days before or on the booking date.",
                            "The outstanding invoice balances sum to the available bank funds."];
                        if (anchor is not null)
                            support = [.. support, payment.Reference == anchor.Reference
                                ? "The bank reference identifies one invoice exactly."
                                : "The normalized bank reference identifies one invoice."];
                        if (payment.HasAllocationHistory)
                            support = [.. support, "The proposal uses the remaining bank capacity after prior ledger activity."];
                        combinations.Add(new(invoice.IssuerKey, lines, target, 0, support, [],
                            [anchor is null ? "The bank record has no invoice reference." : "The reference covers only one invoice.",
                                "Independent remittance evidence confirming every allocation."]));
                    }
                    else if (depth + 1 < CombinationSize)
                    {
                        Search(group, index + 1, depth + 1, remaining - amount);
                        if (status != SubsetSearchStatus.Complete)
                            return;
                    }
                }
            }
        }
    }

    private static (string?, DateOnly, long, string?) RepeatKey(PaymentInput value)
        => (value.Reference, value.BookingDate, value.AmountMinor, value.CounterpartyKey);

    private static bool InWindow(PaymentInput payment, InvoiceInput invoice)
        => payment.BookingDate.DayNumber - invoice.IssueDate.DayNumber is >= 0 and <= InvestigationEngine.CandidateWindowDays;

    private static bool IsSupported(InvoiceInput invoice, Guid organizationId)
        => invoice.OrganizationId == organizationId && invoice.Currency == TryMoney.Currency
            && invoice.Source == ExactReferenceEngine.InvoiceSource && !string.IsNullOrWhiteSpace(invoice.IssuerKey)
            && !string.IsNullOrWhiteSpace(invoice.BuyerKey);

    private static int LowerBound(InvoiceInput[] invoices, int day)
    {
        var lower = 0;
        var upper = invoices.Length;
        while (lower < upper)
        {
            var middle = lower + (upper - lower) / 2;
            if (invoices[middle].IssueDate.DayNumber < day)
                lower = middle + 1;
            else
                upper = middle;
        }
        return lower;
    }
}
