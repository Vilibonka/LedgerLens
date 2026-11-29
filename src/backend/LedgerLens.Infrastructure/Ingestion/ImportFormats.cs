using System.Globalization;
using System.Text.RegularExpressions;
using LedgerLens.Domain;

namespace LedgerLens.Infrastructure.Ingestion;

public enum ImportFormat
{
    UblTrXml = 1,
    BankCsvV1 = 2,
    MarketplaceCsvV1 = 3
}

public sealed record ImportIssue(int Row, string Code, string Message);
public sealed record InvoiceData(string Number, Guid Uuid, DateOnly IssueDate, DateOnly? DueDate, string Issuer,
    string Buyer, long Minor, string OriginalAmount, IReadOnlyList<InvoiceLineData> Lines);
public sealed record InvoiceLineData(string Key, long Minor, string OriginalAmount);
public sealed record BankRow(int Row, string Account, string Key, DateOnly BookingDate, long Minor, string OriginalAmount,
    string Reference, string? Counterparty, string? Description);
public sealed record ParsedImport(InvoiceData? Invoice, IReadOnlyList<BankRow> Transactions, IReadOnlyList<ImportIssue> Issues)
{
    public IReadOnlyList<MarketplaceRow> Marketplace { get; init; } = [];
}

public static class ImportFormats
{
    public const int MaxBytes = 5 * 1024 * 1024;
    public const int MaxRows = 10_000;
    public const string InvoiceSource = "ubl-tr";

    public const string MarketplaceSource = "marketplace-csv-v1";

    public static string Version(ImportFormat format) => format switch
    {
        ImportFormat.UblTrXml => "ubl-tr-1.2.1-subset-v1",
        ImportFormat.BankCsvV1 => "bank-csv-v1",
        ImportFormat.MarketplaceCsvV1 => MarketplaceSource,
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    public static ParsedImport Parse(ImportFormat format, byte[] content, CancellationToken ct = default)
    {
        if (content.Length is 0 or > MaxBytes)
            return new(null, [], [new(1, "file_size", "An import file must contain between 1 byte and 5 MiB.")]);

        return format switch
        {
            ImportFormat.UblTrXml => UblInvoiceParser.Parse(content, ct),
            ImportFormat.BankCsvV1 => BankCsvParser.Parse(content, ct),
            ImportFormat.MarketplaceCsvV1 => MarketplaceCsvParser.Parse(content, ct),
            _ => new(null, [], [new(1, "format", "Unsupported import format.")])
        };
    }

    internal static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly Regex TrAmount = new(
        @"\A[+-]?(?:[0-9]+(?:,[0-9]{1,2})?|[0-9]{1,3}(?:\.[0-9]{3})+,[0-9]{1,2})\z", RegexOptions.NonBacktracking);
    private static readonly Regex XmlAmount = new(@"\A[+-]?[0-9]+(?:\.[0-9]+)?\z", RegexOptions.NonBacktracking);

    internal static long Money(string raw, bool turkish)
    {
        if (raw.Length > 128)
            throw new ImportInputException("amount", "Invalid or ambiguous monetary amount.");

        var text = raw.Trim();
        var pattern = turkish ? TrAmount : XmlAmount;
        var culture = turkish ? Turkish : CultureInfo.InvariantCulture;
        if (!pattern.IsMatch(text))
            throw new ImportInputException("amount", "Invalid or ambiguous monetary amount.");

        // Remove lexical trailing fraction zeros before decimal parsing. A nonzero sub-kuruş
        // digit must be rejected before decimal.TryParse can round a long input.
        var separator = turkish ? ',' : '.';
        var point = text.IndexOf(separator);
        if (point >= 0)
        {
            text = text.TrimEnd('0');
            if (text[^1] == separator)
                text = text[..^1];
            else if (text.Length - point - 1 > 2)
                throw new ImportInputException("amount", "The amount cannot be represented exactly in kuruş.");
        }

        const NumberStyles styles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands;
        if (!decimal.TryParse(text, styles, culture, out var value))
            throw new ImportInputException("amount", "The amount is outside the supported range.");

        try
        {
            return TryMoney.ToMinorUnits(value, TryMoney.Currency);
        }
        catch (OverflowException)
        {
            throw new ImportInputException("amount", "The amount is outside the supported range.");
        }
    }

    internal static DateOnly Date(string value, bool turkish)
    {
        string[] patterns = turkish ? ["yyyy-MM-dd", "dd.MM.yyyy"] : ["yyyy-MM-dd"];
        if (!DateOnly.TryParseExact(value.Trim(), patterns, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            throw new ImportInputException("date", "Invalid booking or invoice date.");
        return date;
    }

    internal static string RequiredText(string? raw, int length, string field)
    {
        var text = raw?.Trim();
        if (text is null || text.Length == 0 || raw!.Length > length || text.Any(char.IsControl))
            throw new ImportInputException(field, "A required field is missing or invalid.");
        return text;
    }
}

internal sealed class ImportInputException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
