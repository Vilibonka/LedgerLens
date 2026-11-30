using System.Xml;

public static class LedgerLensRuleFixture
{
    public static void Xml()
    {
        var settings = new XmlReaderSettings();
        // ruleid: ledgerlens-xml-dtd-processing
        settings.DtdProcessing = DtdProcessing.Parse;
        // ruleid: ledgerlens-xml-url-resolver
        settings.XmlResolver = new XmlUrlResolver();

        // ok: ledgerlens-xml-dtd-processing
        settings.DtdProcessing = DtdProcessing.Prohibit;
        // ok: ledgerlens-xml-url-resolver
        settings.XmlResolver = null;
    }

    public static void Sql(dynamic database, string reference)
    {
        // ruleid: ledgerlens-interpolated-raw-sql
        database.ExecuteSqlRaw($"SELECT {reference}");
        // ruleid: ledgerlens-interpolated-raw-sql
        database.FromSqlRaw($"SELECT {reference}");

        // ok: ledgerlens-interpolated-raw-sql
        database.ExecuteSqlRaw("SELECT 1");
        // ok: ledgerlens-interpolated-raw-sql
        database.ExecuteSqlInterpolated($"SELECT {reference}");
    }
}
