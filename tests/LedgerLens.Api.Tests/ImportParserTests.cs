using System.Net;
using System.Net.Sockets;
using System.Text;
using LedgerLens.Infrastructure.Ingestion;
using Xunit;

namespace LedgerLens.Api.Tests;

public sealed class ImportParserTests
{
    internal const string Header = "AccountId;TransactionId;BookingDate;Amount;Currency;Reference;CounterpartyId;Description";
    private const string XmlPrefix = """<Invoice xmlns="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2" """;
    internal const string Invoice = """
        <Invoice xmlns="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"
          xmlns:b="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"
          xmlns:a="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2">
          <b:UBLVersionID>2.1</b:UBLVersionID><b:CustomizationID>TR1.2</b:CustomizationID>
          <b:ProfileID>TEMELFATURA</b:ProfileID><b:InvoiceTypeCode>SATIS</b:InvoiceTypeCode>
          <b:ID>SYN2026000000001</b:ID><b:UUID>8c8daec0-70d6-447f-b6b3-5ac23ee11f17</b:UUID><b:IssueDate>2026-11-01</b:IssueDate>
          <b:DocumentCurrencyCode>TRY</b:DocumentCurrencyCode>
          <a:AccountingSupplierParty><a:Party><a:PartyIdentification><b:ID schemeID="VKN">0000000000</b:ID></a:PartyIdentification></a:Party></a:AccountingSupplierParty>
          <a:AccountingCustomerParty><a:Party><a:PartyIdentification><b:ID schemeID="TCKN">00000000001</b:ID></a:PartyIdentification></a:Party></a:AccountingCustomerParty>
          <a:PaymentMeans><b:PaymentDueDate>2026-11-15</b:PaymentDueDate></a:PaymentMeans>
          <a:LegalMonetaryTotal><b:PayableAmount currencyID="TRY">123.450</b:PayableAmount></a:LegalMonetaryTotal>
          <a:InvoiceLine><b:ID>L1</b:ID><b:LineExtensionAmount currencyID="TRY">100.99</b:LineExtensionAmount></a:InvoiceLine>
        </Invoice>
        """;

    [Fact]
    public void ReadsNamespaceQualifiedInvoiceWithoutEquatingLineAndPayableTotals()
    {
        var parsed = Xml(Invoice);
        Assert.Empty(parsed.Issues);
        var invoice = Assert.IsType<InvoiceData>(parsed.Invoice);
        Assert.Equal(12345, invoice.Minor);
        Assert.Equal("123.450", invoice.OriginalAmount);
        Assert.Equal("VKN:0000000000", invoice.Issuer);
        Assert.Equal("TCKN:00000000001", invoice.Buyer);
        Assert.Equal(new DateOnly(2026, 11, 15), invoice.DueDate);
        Assert.Equal(10099, Assert.Single(invoice.Lines).Minor);
    }

    [Theory]
    [InlineData("TEMELFATURA", "TICARIFATURA", "profile")]
    [InlineData("TR1.2", "TR1.2.1", "profile")]
    [InlineData(">TRY<", ">USD<", "currency")]
    [InlineData("123.450", "123.451", "amount")]
    [InlineData("123.450", "123.45000000000000000000000000001", "amount")]
    [InlineData("123.450", "92233720368547758.08", "amount")]
    [InlineData("<b:ID>SYN2026000000001</b:ID>", "", "invoice_number")]
    [InlineData("</Invoice>", "</broken>", "xml_invalid")]
    [InlineData("</Invoice>", "<Invoice/></Invoice>", "xml_root")]
    [InlineData("schema:xsd:Invoice-2", "schema:xsd:Unexpected-2", "xml_root")]
    public void RejectsUnsupportedOrInvalidInvoices(string original, string replacement, string code)
    {
        var result = Xml(Invoice.Replace(original, replacement, StringComparison.Ordinal));
        Assert.Null(result.Invoice);
        Assert.Equal(code, Assert.Single(result.Issues).Code);
    }

    [Fact]
    public void RejectsDtdAndEntityDeclarationsAndDoesNotFetchSchemaHints()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var address = $"http://127.0.0.1:{port}/synthetic.xml";
        foreach (var document in new[]
        {
            $"<!DOCTYPE Invoice SYSTEM '{address}'>" + Invoice,
            $"<!DOCTYPE Invoice [<!ENTITY probe SYSTEM '{address}'>]>" + Invoice.Replace("123.450", "&probe;")
        })
        {
            Assert.Equal("xml_invalid", Assert.Single(Xml(document).Issues).Code);
            Assert.False(listener.Pending());
        }

        var hinted = Invoice.Replace(XmlPrefix, XmlPrefix
            + $"xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:schemaLocation=\"urn:test {address}\" ");
        Assert.Empty(Xml(hinted).Issues);
        Assert.False(listener.Pending());
    }

    [Fact]
    public void EnforcesXmlDepthAndByteLimits()
    {
        var deep = Invoice.Replace("</Invoice>", string.Concat(Enumerable.Repeat("<deep>", 40))
            + string.Concat(Enumerable.Repeat("</deep>", 40)) + "</Invoice>");
        Assert.Equal("xml_limits", Assert.Single(Xml(deep).Issues).Code);
        Assert.Equal("file_size", Assert.Single(ImportFormats.Parse(ImportFormat.UblTrXml, new byte[ImportFormats.MaxBytes + 1], TestContext.Current.CancellationToken).Issues).Code);
    }

    [Fact]
    public void ReadsUtf8BomAndTurkishAndIsoDatesWithoutLosingQuotedSeparators()
    {
        var result = Csv("\ufeff" + Header + "\nacct;tx1;29.11.2026;1.234,56;TRY;\"ref;1\";;\"açıklama; test\"\n"
            + "acct;tx2;2026-11-29;-0,01;TRY;;;\n");
        Assert.Empty(result.Issues);
        Assert.Equal(123456, result.Transactions[0].Minor);
        Assert.Equal(-1, result.Transactions[1].Minor);
        Assert.Equal("1.234,56", result.Transactions[0].OriginalAmount);
        Assert.Equal("ref;1", result.Transactions[0].Reference);
        Assert.Equal("açıklama; test", result.Transactions[0].Description);
        Assert.Equal(result.Transactions[0].BookingDate, result.Transactions[1].BookingDate);
    }

    [Theory]
    [InlineData("acct;tx;31.02.2026;1,20;TRY;;;", "date")]
    [InlineData("acct;tx;11/12/2026;1,20;TRY;;;", "date")]
    [InlineData("acct;tx;2026-11-01;1.234;TRY;;;", "amount")]
    [InlineData("acct;tx;2026-11-01;1,234;TRY;;;", "amount")]
    [InlineData("acct;tx;2026-11-01;12.34,56;TRY;;;", "amount")]
    [InlineData("acct;tx;2026-11-01;0;TRY;;;", "amount")]
    [InlineData("acct;tx;2026-11-01;;TRY;;;", "amount")]
    [InlineData("acct;tx;2026-11-01;1,20;USD;;;", "currency")]
    [InlineData("acct;tx;2026-11-01;1,20;TRY", "csv_columns")]
    [InlineData("acct;\"tx;2026-11-01;1,20;TRY;;;", "csv_row")]
    public void RejectsInvalidCsvRows(string row, string code) =>
        Assert.Equal(code, Assert.Single(Csv(Header + "\n" + row).Issues).Code);

    [Fact]
    public void RejectsInvalidHeadersEncodingAndExcessRows()
    {
        Assert.Equal("csv_header", Assert.Single(Csv(Header.Replace("Amount", "Other") + "\n").Issues).Code);
        Assert.Equal("encoding", Assert.Single(ImportFormats.Parse(ImportFormat.BankCsvV1, [0xff, 0xfe, 0x00], TestContext.Current.CancellationToken).Issues).Code);
        var rows = string.Concat(Enumerable.Repeat("acct;tx;2026-11-29;0,01;TRY;;;\n", ImportFormats.MaxRows + 1));
        Assert.Equal("csv_limits", Assert.Single(Csv(Header + "\n" + rows).Issues).Code);
    }

    private static ParsedImport Xml(string input) => ImportFormats.Parse(ImportFormat.UblTrXml, Encoding.UTF8.GetBytes(input));
    private static ParsedImport Csv(string input) => ImportFormats.Parse(ImportFormat.BankCsvV1, Encoding.UTF8.GetBytes(input));
}
