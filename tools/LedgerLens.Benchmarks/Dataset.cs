using LedgerLens.Domain.Reconciliation;

namespace LedgerLens.Benchmarks;

internal sealed record ExpectedPayment(Guid Id, string Scenario, CombinationLine[] Lines);
internal sealed record BenchmarkBatch(ReconciliationSnapshot Snapshot, ExpectedPayment[] Truth);
internal sealed record BenchmarkDataset(int GeneratorVersion, int Seed, int Records, int BatchRecords, int StressEvery,
    BenchmarkBatch[] Batches)
{
    public static BenchmarkDataset Generate(int seed, int records, int batchRecords, int stressEvery)
    {
        const int mixedSize = 39;
        const int stressSize = 60;
        var random = new Random(seed);
        var batches = new List<BenchmarkBatch>();
        var nextId = 0;
        var cutoff = new DateOnly(2026, 11, 30);
        Guid Id() => new(++nextId, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1);

        for (var offset = 0; offset < records; offset += batchRecords)
        {
            var organization = Id();
            var account = Id();
            var batchId = Id();
            var invoices = new List<InvoiceInput>();
            var payments = new List<PaymentInput>();
            var truth = new List<ExpectedPayment>();
            var stop = Math.Min(records - offset, batchRecords);

            for (var group = 0; invoices.Count + payments.Count < stop; group++)
            {
                var size = stop - invoices.Count - payments.Count;
                var buyer = $"buyer-{group}";
                var scale = random.Next(100, 10_000);
                if (size >= mixedSize)
                {
                    var exact = Invoice(scale * 20);
                    Pay("exact", exact.PayableMinor, exact.Reference, expected: [Line(exact)]);
                    var partial = Invoice(scale * 30);
                    Pay("underpayment", scale * 10, partial.Reference, expected: [new(partial.Id, scale * 10)]);
                    var installments = Invoice(scale * 20);
                    Pay("installments", scale * 11, installments.Reference, day: -5, expected: [new(installments.Id, scale * 11)]);
                    Pay("installments", scale * 9, installments.Reference, expected: [new(installments.Id, scale * 9)]);

                    var first = Invoice(scale * 2, payer: buyer + "-split");
                    var second = Invoice(scale * 3, payer: first.BuyerKey);
                    Pay("split", scale * 5, payer: first.BuyerKey, expected: [Line(first), Line(second)]);
                    var anchor = Invoice(scale * 4, payer: buyer + "-anchor");
                    var other = Invoice(scale * 5, payer: anchor.BuyerKey);
                    Pay("anchored-split", scale * 9, anchor.Reference, payer: anchor.BuyerKey,
                        expected: [Line(anchor), Line(other)]);

                    var normalized = Invoice(scale * 31);
                    Pay("normalized", normalized.PayableMinor, normalized.Reference.ToLowerInvariant(), expected: [Line(normalized)]);
                    var equal = Invoice(scale * 32, payer: buyer + "-equal");
                    Invoice(equal.PayableMinor, payer: buyer + "-different");
                    Pay("unrelated-equal-amount", equal.PayableMinor, payer: equal.BuyerKey, expected: [Line(equal)]);

                    var ambiguousBuyer = buyer + "-ambiguous";
                    foreach (var amount in new[] { 3, 7, 4, 6 })
                        Invoice(amount * scale, payer: ambiguousBuyer);
                    Pay("ambiguous", scale * 10, payer: ambiguousBuyer);

                    var conflict = Invoice(scale * 33);
                    Pay("counterparty-conflict", conflict.PayableMinor, conflict.Reference, payer: buyer + "-conflict");
                    var duplicate = Invoice(scale * 68);
                    Pay("independent-duplicates", scale * 34, duplicate.Reference, expected: [new(duplicate.Id, scale * 34)]);
                    Pay("independent-duplicates", scale * 34, duplicate.Reference, expected: [new(duplicate.Id, scale * 34)]);

                    var excess = Invoice(scale * 35, payer: buyer + "-excess");
                    Pay("overpayment", scale * 38, excess.Reference, payer: excess.BuyerKey, expected: [Line(excess)]);
                    var opening = Invoice(scale * 36, scale * 4, payer: buyer + "-prior");
                    var prior = Invoice(scale * 6, payer: opening.BuyerKey);
                    Pay("partly-allocated", scale * 22, payer: opening.BuyerKey, available: scale * 10,
                        expected: [Line(opening), Line(prior)]);
                    var restored = Invoice(scale * 43, scale * 41, payer: buyer + "-restored");
                    Pay("restored-after-reversal", scale * 41, restored.Reference, payer: restored.BuyerKey,
                        available: restored.OutstandingMinor, expected: [Line(restored)]);
                    Pay("refund-debit", -scale * 37);
                    Pay("unmatched", scale * 39, payer: buyer + "-unknown");
                    Pay("missing-payer", scale * 40, payer: "");
                    Invoice(scale * 42, payer: buyer + "-unpaid");

                    if (group % stressEvery == 0 && size >= mixedSize + stressSize)
                    {
                        Stress("state-limit", 24, 1_000);
                        Stress("candidate-limit", 25, 200);
                        Stress("result-limit", 8, 200);
                    }
                }
                else if (size >= 2)
                {
                    var exact = Invoice(scale);
                    Pay("exact", scale, exact.Reference, expected: [Line(exact)]);
                }
                else
                {
                    Pay("unmatched", scale, payer: buyer + "-unknown");
                }

                void Stress(string name, int count, int target)
                {
                    var payer = buyer + "-" + name;
                    for (var row = 0; row < count; row++)
                        Invoice(100 * scale, payer: payer);
                    Pay(name, target * scale, payer: payer);
                }

                InvoiceInput Invoice(long amount, long? outstanding = null, string? payer = null)
                {
                    var id = Id();
                    var invoice = new InvoiceInput(id, organization, batchId, ExactReferenceEngine.InvoiceSource,
                        $"SYN2026{nextId:D9}", Id(), "synthetic-issuer", payer ?? buyer, cutoff.AddDays(-10), "TRY",
                        "/Invoice", amount, outstanding ?? amount);
                    invoices.Add(invoice);
                    return invoice;
                }

                void Pay(string scenario, long amount, string? reference = null, string? payer = null,
                    int day = 0, long? available = null, CombinationLine[]? expected = null)
                {
                    var id = Id();
                    payments.Add(new PaymentInput(id, organization, account, batchId, "synthetic-bank", $"row-{nextId:D9}",
                        reference, payer == "" ? null : payer ?? buyer, cutoff.AddDays(day), "TRY", "csv", amount,
                        available ?? Math.Max(0, amount)) { HasAllocationHistory = available is not null });
                    truth.Add(new(id, scenario, expected ?? []));
                }
            }
            batches.Add(new(new(organization, account, "synthetic-bank", cutoff, invoices.ToArray(), payments.ToArray()),
                truth.ToArray()));
        }
        return new(1, seed, records, batchRecords, stressEvery, batches.ToArray());
    }

    private static CombinationLine Line(InvoiceInput invoice) => new(invoice.Id, invoice.OutstandingMinor);
}
