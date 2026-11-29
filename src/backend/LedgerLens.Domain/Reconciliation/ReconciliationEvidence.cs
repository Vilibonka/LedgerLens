using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LedgerLens.Domain.Reconciliation;

public static class ReconciliationEvidence
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public static readonly string LegacyConfigurationFingerprint = Digest(Serialize(new
    {
        invoiceSource = ExactReferenceEngine.InvoiceSource,
        currency = TryMoney.Currency,
        exactOrdinalReference = true,
        requireIssueDateOnOrBeforeBooking = true,
        matchCounterpartyToBuyerWhenSupplied = true,
        rejectAmbiguity = true,
        rejectRepeatFingerprint = true,
        rejectExcess = true,
        recordLimit = ExactReferenceEngine.RecordLimit,
        evidenceLimit = ExactReferenceEngine.EvidenceLimit
    }));

    public static readonly string ConfigurationFingerprint = Digest(Serialize(new
    {
        previous = LegacyConfigurationFingerprint,
        reservePreviouslyAllocatedFundsForReview = true,
        requireReviewForRejectedIdentityConflicts = true
    }));

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T Deserialize<T>(string value) => JsonSerializer.Deserialize<T>(value, Options)
        ?? throw new InvalidOperationException("The stored reconciliation evidence is invalid.");

    public static string Digest(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
