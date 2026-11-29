using System.Text;
using CsvHelper;
using CsvHelper.Configuration;

namespace LedgerLens.Infrastructure.Ingestion;

internal static class BankCsvParser
{
    private static readonly string[] RequiredHeaders = ["AccountId", "TransactionId", "BookingDate", "Amount", "Currency", "Reference"];
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static ParsedImport Parse(byte[] content, CancellationToken ct)
    {
        var rows = new List<BankRow>();
        var issues = new List<ImportIssue>();
        var row = 1;
        try
        {
            var decoded = StrictUtf8.GetString(content);
            if (decoded.StartsWith('\uFEFF'))
                decoded = decoded[1..];

            var configuration = new CsvConfiguration(ImportFormats.Turkish)
            {
                Delimiter = ";",
                IgnoreBlankLines = false,
                MaxFieldSize = 4_096,
                ExceptionMessagesContainRawData = false,
                BadDataFound = _ => throw new ImportInputException("csv_row", "Malformed CSV quoting or field structure.")
            };

            using var csv = new CsvReader(new StringReader(decoded), configuration);
            if (!csv.Read())
                throw new ImportInputException("csv_header", "The CSV header is required.");
            csv.ReadHeader();
            var headers = csv.HeaderRecord!;
            var optional = headers.Skip(RequiredHeaders.Length).ToArray();
            if (!headers.Take(RequiredHeaders.Length).SequenceEqual(RequiredHeaders)
                || !(optional is [] or ["CounterpartyId"] or ["Description"] or ["CounterpartyId", "Description"]))
                throw new ImportInputException("csv_header", "The header does not match bank CSV v1.");

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                row++;
                if (!csv.Read())
                    break;
                if (row > ImportFormats.MaxRows + 1)
                    throw new ImportInputException("csv_limits", "At most 10,000 CSV data rows are supported.");
                var fields = csv.Parser.Record!;
                if (fields.Length != headers.Length)
                {
                    issues.Add(new(row, "csv_columns", "The row has an unexpected number of columns."));
                    continue;
                }

                try
                {
                    if (fields[4].Trim() != "TRY")
                        throw new ImportInputException("currency", "Only TRY is supported.");
                    var minor = ImportFormats.Money(fields[3], turkish: true);
                    if (minor == 0)
                        throw new ImportInputException("amount", "Bank transactions must have a nonzero amount.");
                    var counterparty = Array.IndexOf(headers, "CounterpartyId");
                    var description = Array.IndexOf(headers, "Description");
                    rows.Add(new(row, ImportFormats.RequiredText(fields[0], 128, "account"),
                        ImportFormats.RequiredText(fields[1], 128, "transaction_id"),
                        ImportFormats.Date(fields[2], turkish: true), minor, fields[3], Optional(fields[5], 256) ?? "",
                        counterparty < 0 ? null : Optional(fields[counterparty], 128),
                        description < 0 ? null : Optional(fields[description], 1024)));
                }
                catch (ImportInputException error)
                {
                    issues.Add(new(row, error.Code, error.Message));
                }
            }

            if (rows.Count == 0 && issues.Count == 0)
                issues.Add(new(1, "csv_empty", "At least one transaction row is required."));
        }
        catch (DecoderFallbackException)
        {
            issues.Add(new(1, "encoding", "Bank CSV must be valid UTF-8."));
        }
        catch (ImportInputException error)
        {
            issues.Add(new(row, error.Code, error.Message));
        }
        catch (CsvHelperException)
        {
            issues.Add(new(row, "csv_row", "Malformed CSV or a field limit was exceeded."));
        }

        return new(null, rows, issues);
    }

    private static string? Optional(string value, int limit)
    {
        if (value.Length > limit || value.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t')))
            throw new ImportInputException("csv_field", "A field exceeds its length limit or contains an invalid character.");
        return value.Length == 0 ? null : value;
    }
}
