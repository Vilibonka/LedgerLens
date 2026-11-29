using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace LedgerLens.Infrastructure.Ingestion;

internal static class UblInvoiceParser
{
    private static readonly XNamespace InvoiceNs = "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2";
    private static readonly XNamespace Basic = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";
    private static readonly XNamespace Aggregate = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";
    private static readonly Regex InvoiceNumber = new(@"\A[A-Z0-9]{3}[0-9]{13}\z", RegexOptions.NonBacktracking);
    private static readonly XmlReaderSettings Settings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = ImportFormats.MaxBytes,
        MaxCharactersFromEntities = 1024
    };

    public static ParsedImport Parse(byte[] content, CancellationToken ct)
    {
        try
        {
            using var stream = new MemoryStream(content, writable: false);
            using (var probe = XmlReader.Create(stream, Settings))
            {
                var nodes = 0;
                while (probe.Read())
                {
                    ct.ThrowIfCancellationRequested();
                    if (++nodes > 60_000 || probe.Depth > 32 || probe.AttributeCount > 32)
                        throw new ImportInputException("xml_limits", "The XML nesting, node, or attribute limit was exceeded.");
                }
            }

            stream.Position = 0;
            using var reader = XmlReader.Create(stream, Settings);
            var root = XDocument.Load(reader).Root!;
            if (root.Name != InvoiceNs + "Invoice" || root.Descendants(InvoiceNs + "Invoice").Any())
                throw new ImportInputException("xml_root", "Expected one namespace-qualified UBL Invoice.");
            if (Text(root, Basic + "UBLVersionID", "profile") != "2.1"
                || Text(root, Basic + "CustomizationID", "profile") != "TR1.2"
                || Text(root, Basic + "ProfileID", "profile") != "TEMELFATURA"
                || Text(root, Basic + "InvoiceTypeCode", "profile") != "SATIS")
                throw new ImportInputException("profile", "Expected UBL 2.1, TR1.2, TEMELFATURA and SATIS.");
            if (Text(root, Basic + "DocumentCurrencyCode", "currency") != "TRY")
                throw new ImportInputException("currency", "Only TRY is supported.");

            var number = Text(root, Basic + "ID", "invoice_number");
            if (!InvoiceNumber.IsMatch(number))
                throw new ImportInputException("invoice_number", "Expected a 16-character UBL-TR invoice number.");
            if (!Guid.TryParseExact(Text(root, Basic + "UUID", "uuid"), "D", out var uuid) || uuid == Guid.Empty)
                throw new ImportInputException("uuid", "Expected a nonempty UUID.");
            var issueDate = ImportFormats.Date(Text(root, Basic + "IssueDate", "issue_date"), turkish: false);
            var deadlines = root.Elements(Aggregate + "PaymentMeans").SelectMany(value => value.Elements(Basic + "PaymentDueDate"))
                .Select(value => ImportFormats.Date(Leaf(value, "due_date"), turkish: false)).Distinct().Take(2).ToArray();
            if (deadlines.Length > 1)
                throw new ImportInputException("due_date", "The invoice contains conflicting due dates.");

            var seller = Party(root, "AccountingSupplierParty");
            var buyer = Party(root, "AccountingCustomerParty");
            var payable = Amount(One(One(root, Aggregate + "LegalMonetaryTotal", "payable"), Basic + "PayableAmount", "payable"));
            if (payable.Minor <= 0)
                throw new ImportInputException("amount", "PayableAmount must be positive.");

            var lines = new List<InvoiceLineData>();
            var uniqueKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var line in root.Elements(Aggregate + "InvoiceLine"))
            {
                ct.ThrowIfCancellationRequested();
                if (lines.Count >= 2_000)
                    throw new ImportInputException("xml_limits", "At most 2,000 invoice lines are supported.");
                var key = Text(line, Basic + "ID", "line_id");
                if (!uniqueKeys.Add(key))
                    throw new ImportInputException("line_id", "Invoice line identifiers must be unique.");
                var amount = Amount(One(line, Basic + "LineExtensionAmount", "line_amount"));
                if (amount.Minor < 0)
                    throw new ImportInputException("amount", "Invoice line amounts cannot be negative.");
                lines.Add(new(key, amount.Minor, amount.Raw));
            }

            if (lines.Count == 0)
                throw new ImportInputException("lines", "At least one invoice line is required.");

            return new(new(number, uuid, issueDate, deadlines.Length == 1 ? deadlines[0] : null, seller, buyer,
                payable.Minor, payable.Raw, lines), [], []);
        }
        catch (XmlException)
        {
            return new(null, [], [new(1, "xml_invalid", "Malformed XML or a prohibited XML declaration.")]);
        }
        catch (ImportInputException error)
        {
            return new(null, [], [new(1, error.Code, error.Message)]);
        }
    }

    private static string Party(XElement root, string name)
    {
        var party = One(One(root, Aggregate + name, "party_id"), Aggregate + "Party", "party_id");
        var ids = party.Elements(Aggregate + "PartyIdentification").SelectMany(value => value.Elements(Basic + "ID"))
            .Where(value => (string?)value.Attribute("schemeID") is "VKN" or "TCKN").Take(2).ToArray();
        if (ids.Length != 1)
            throw new ImportInputException("party_id", "Each party requires one VKN or TCKN identifier.");
        var key = Leaf(ids[0], "party_id");
        var scheme = (string)ids[0].Attribute("schemeID")!;
        if (key.Length != (scheme == "VKN" ? 10 : 11) || !key.All(char.IsAsciiDigit))
            throw new ImportInputException("party_id", "The party identifier has an invalid format.");
        return scheme + ":" + key;
    }

    private static (long Minor, string Raw) Amount(XElement element)
    {
        if ((string?)element.Attribute("currencyID") != "TRY")
            throw new ImportInputException("currency", "Each supported amount must specify TRY.");
        _ = Leaf(element, "amount");
        return (ImportFormats.Money(element.Value, turkish: false), element.Value);
    }

    private static XElement One(XElement parent, XName name, string field)
    {
        var matches = parent.Elements(name).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : throw new ImportInputException(field, "A required XML field must occur exactly once.");
    }

    private static string Text(XElement parent, XName name, string field) => Leaf(One(parent, name, field), field);

    private static string Leaf(XElement element, string field) => !element.HasElements
        ? ImportFormats.RequiredText(element.Value, 128, field)
        : throw new ImportInputException(field, "Expected a scalar XML field.");
}
