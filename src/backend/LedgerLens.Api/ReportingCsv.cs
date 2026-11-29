using System.Globalization;
using System.Text;
using LedgerLens.Infrastructure.Reporting;

namespace LedgerLens.Api;

internal static class ReportingCsv
{
    public static byte[] Write(ReportKind kind, IReadOnlyList<ReportRow> rows)
    {
        var columns = kind switch
        {
            ReportKind.Invoices or ReportKind.OutstandingInvoices => "invoice,issuer,due_date,source_batch,currency,payable_minor,net_allocated_minor,outstanding_minor",
            ReportKind.UnallocatedBank => "transaction,reference,bank_account,source_batch,currency,received_minor,net_reconciled_minor,unallocated_minor",
            ReportKind.OpenDiscrepancies => "discrepancy_type,bank_account,observation_run,currency,expected_minor,reported_minor,difference_minor",
            ReportKind.Settlements => "settlement,marketplace_merchant,bank_account,calculation_run,currency,reported_minor,expected_minor,difference_minor",
            ReportKind.Runs => "algorithm,bank_account,business_cutoff,run_allocations,run_findings",
            _ => "source,parser_version,inserted_rows,duplicate_rows"
        };

        var csv = new StringBuilder().Append("id,date,status,").Append(columns).Append("\r\n");
        foreach (var row in rows)
        {
            string[] details = kind switch
            {
                ReportKind.Invoices or ReportKind.OutstandingInvoices =>
                    [Text(row.Reference), Text(row.Scope), Date(row.DueDate), Id(row.EvidenceId), .. Money(row)],
                ReportKind.UnallocatedBank or ReportKind.Settlements =>
                    [Text(row.Reference), Text(row.Scope), Id(row.BankAccountId), Id(row.EvidenceId), .. Money(row)],
                ReportKind.OpenDiscrepancies =>
                    [Text(row.Reference), Id(row.BankAccountId), Id(row.EvidenceId), .. Money(row)],
                ReportKind.Runs => [Text(row.Reference), Id(row.BankAccountId), Date(row.DueDate), .. Counts(row)],
                _ => [Text(row.Reference), Text(row.Scope), .. Counts(row)]
            };

            csv.Append(row.Id).Append(',').Append(Date(row.Date)).Append(',').Append(Text(row.Status)).Append(',')
                .AppendJoin(',', details).Append("\r\n");
        }

        return Encoding.UTF8.GetBytes(csv.ToString());
    }

    internal static string Text(string? value)
    {
        if (value is null)
            return "";

        // A visible prefix keeps the cell textual even in readers that strip an apostrophe.
        // RFC-style quoting separately keeps separators and newlines inside the text cell.
        var index = 0;
        while (index < value.Length && (char.IsWhiteSpace(value[index]) ||
            char.GetUnicodeCategory(value[index]) == UnicodeCategory.Format))
            index++;
        var leadingControl = value.AsSpan(0, index).ContainsAny('\t', '\r', '\n');
        var dangerous = index < value.Length &&
            (char.IsControl(value[index]) || "=+-@＝＋－＠'\"".Contains(value[index]));
        var prefix = leadingControl || dangerous ? "Text: " : "";
        return "\"" + prefix + value.Replace("\"", "\"\"") + "\"";
    }

    private static string Id(Guid? value) => value?.ToString() ?? "";
    private static string Date(DateOnly? value) => value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
    private static string[] Money(ReportRow row) =>
        ["TRY", Number(row.Original), Number(row.Applied), Number(row.Remaining)];
    private static string[] Counts(ReportRow row) => [Number(row.FirstCount), Number(row.SecondCount)];
    private static string Number(decimal? value) => value?.ToString("0", CultureInfo.InvariantCulture) ?? "";
}
