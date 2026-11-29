using System.Text;
using System.Text.RegularExpressions;
using CsvHelper;
using CsvHelper.Configuration;
using LedgerLens.Domain.Marketplace;
using LedgerLens.Domain.Reconciliation;
using LedgerLens.Infrastructure.Marketplace;

namespace LedgerLens.Infrastructure.Ingestion;

public sealed record MarketplaceRow(int Row, MarketplaceIdentity Identity, string? OrderKey, string? SettlementKey,
    DateOnly EventDate, DateOnly? BookingDate, long AmountMinor, MarketplaceAmounts? Reported, RefundMode? Mode,
    string? BankSource, string? BankAccount, string Reference, string Originals);

public sealed record MarketplaceAmounts(long Gross, long Commission, long Processing, long Fixed, long Refund, long Other);

public static class MarketplaceCsvParser
{
    private static readonly string[] Header = ("Type;Marketplace;Merchant;Id;OrderId;SettlementId;EventDate;BookingDate;Currency;" +
        "Amount;Gross;Commission;ProcessingFee;TransactionFee;Refund;OtherDeduction;RefundMode;BankSource;BankAccount;SourceReference").Split(';');
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly Regex KeyPattern = new(@"\A[a-zA-Z0-9_-]{1,48}\z", RegexOptions.NonBacktracking);

    public static bool IsKey(string? value) => value is not null && KeyPattern.IsMatch(value);

    internal static ParsedImport Parse(byte[] content, CancellationToken ct)
    {
        var rows = new List<MarketplaceRow>();
        var issues = new List<ImportIssue>();
        var number = 1;
        try
        {
            var configuration = new CsvConfiguration(ImportFormats.Turkish)
            {
                Delimiter = ";",
                IgnoreBlankLines = false,
                MaxFieldSize = 4096,
                ExceptionMessagesContainRawData = false,
                BadDataFound = _ => throw new ImportInputException("csv_row", "Malformed CSV quoting or structure.")
            };
            using var csv = new CsvReader(new StringReader(StrictUtf8.GetString(content).TrimStart('\uFEFF')), configuration);
            if (!csv.Read() || !csv.Parser.Record!.SequenceEqual(Header))
                throw new ImportInputException("csv_header", "The header does not match marketplace CSV v1.");

            while (csv.Read())
            {
                ct.ThrowIfCancellationRequested();
                if (++number > ImportFormats.MaxRows + 1)
                    throw new ImportInputException("csv_limits", "At most 10,000 CSV data rows are supported.");
                try
                {
                    rows.Add(ParseRow(number, csv.Parser.Record!));
                }
                catch (ImportInputException error)
                {
                    issues.Add(new(number, error.Code, error.Message));
                }
            }
            if (number == 1)
                issues.Add(new(1, "csv_empty", "At least one marketplace record is required."));
        }
        catch (DecoderFallbackException)
        {
            issues.Add(new(1, "encoding", "Marketplace CSV must be valid UTF-8."));
        }
        catch (ImportInputException error)
        {
            issues.Add(new(number, error.Code, error.Message));
        }
        catch (CsvHelperException)
        {
            issues.Add(new(number, "csv_row", "Malformed CSV or a field limit was exceeded."));
        }

        return new(null, [], issues) { Marketplace = rows };
    }

    private static MarketplaceRow ParseRow(int row, string[] fields)
    {
        if (fields.Length != Header.Length)
            throw new ImportInputException("csv_columns", "The row has an unexpected number of columns.");

        var kind = fields[0] switch
        {
            "Order" => MarketplaceRecordKind.Order,
            "Settlement" => MarketplaceRecordKind.Settlement,
            "Refund" => MarketplaceRecordKind.Refund,
            _ => throw new ImportInputException("record_type", "Choose Order, Settlement or Refund.")
        };

        var identity = new MarketplaceIdentity(Key(1), Key(2), kind, Key(3));
        var eventDate = ImportFormats.Date(fields[6], turkish: false);
        if (fields[8] != "TRY")
            throw new ImportInputException("currency", "Only TRY is supported.");

        var minor = ImportFormats.Money(fields[9], turkish: true);
        var reference = ImportFormats.RequiredText(fields[19], 256, "source_reference");
        if (kind != MarketplaceRecordKind.Settlement && minor <= 0)
            throw new ImportInputException("amount", "Orders and refunds must have a positive amount.");

        var original = ReconciliationEvidence.Serialize(fields);
        switch (kind)
        {
            case MarketplaceRecordKind.Order:
                Empty(4, 7, 10, 11, 12, 13, 14, 15, 16, 17, 18);
                return new(row, identity, null, Key(5), eventDate, null, minor, null, null, null, null, reference, original);
            case MarketplaceRecordKind.Settlement:
                Empty(4, 5, 16);
                DateOnly? booking = fields[7] == "" ? null : ImportFormats.Date(fields[7], turkish: false);
                if (booking < eventDate)
                    throw new ImportInputException("date", "Booking cannot precede the settlement date.");
                var amounts = new MarketplaceAmounts(Deduction(10), Deduction(11), Deduction(12), Deduction(13),
                    Deduction(14), Deduction(15));
                return new(row, identity, null, null, eventDate, booking, minor, amounts, null,
                    Text(17, 64), Text(18, 128), reference, original);
            default:
                Empty(7, 10, 11, 12, 13, 14, 15);
                if (fields[16] == "Settlement")
                {
                    Empty(17, 18);
                    return new(row, identity, Key(4), Key(5), eventDate, null, minor, null,
                        RefundMode.Settlement, null, null, reference, original);
                }
                if (fields[16] == "Cash")
                {
                    Empty(5);
                    return new(row, identity, Key(4), null, eventDate, null, minor, null, RefundMode.Cash,
                        Text(17, 64), Text(18, 128), reference, original);
                }
                throw new ImportInputException("refund_mode", "Choose Settlement or Cash for a refund.");
        }

        string Text(int index, int limit) => ImportFormats.RequiredText(fields[index], limit, Header[index]);
        string Key(int index) => IsKey(fields[index]) ? fields[index]
            : throw new ImportInputException("identity", "Marketplace identities use 1–48 ASCII letters, digits, hyphens or underscores.");
        long Deduction(int index)
        {
            var minor = ImportFormats.Money(fields[index], turkish: true);
            return minor >= 0 ? minor : throw new ImportInputException("amount", "Reported components must be nonnegative.");
        }
        void Empty(params int[] indices)
        {
            if (indices.Any(index => fields[index] != ""))
                throw new ImportInputException("record_fields", "A field does not apply to the selected record type.");
        }
    }
}
