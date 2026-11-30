using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using LedgerLens.Benchmarks;
using LedgerLens.Domain.Reconciliation;

if (args is ["capture", var scopePath])
    return await CaptureBenchmark.RunAsync(scopePath);

var arguments = args.Chunk(2).ToDictionary(pair => pair[0], pair => pair.Length == 2 ? pair[1] : "");
var records = ReadInt("--records", 1_000, 1, 100_000);
var seed = ReadInt("--seed", 731, 0, int.MaxValue);
var batchRecords = ReadInt("--batch-records", 1_000, 100, ExactReferenceEngine.RecordLimit);
var stressEvery = ReadInt("--stress-every", 2, 1, int.MaxValue);
var samples = ReadInt("--samples", 9, 3, 100);
var warmups = ReadInt("--warmups", 3, 1, 20);
var strategy = arguments.GetValueOrDefault("--strategy", "baseline");
var profile = arguments.GetValueOrDefault("--profile", "false") switch
{
    "true" => true,
    "false" => false,
    _ => throw new ArgumentException("Expected true or false for --profile.")
};
if (strategy is not ("baseline" or "advanced" or "generate")
    || arguments.Keys.Except(["--records", "--seed", "--batch-records", "--stress-every", "--samples", "--warmups",
        "--strategy", "--dataset", "--profile"]).Any())
    throw new ArgumentException("Unknown strategy or option.");

var dataset = BenchmarkDataset.Generate(seed, records, batchRecords, stressEvery);
var serialized = ReconciliationEvidence.Serialize(dataset);
var fingerprint = ReconciliationEvidence.Digest(serialized);
if (arguments.TryGetValue("--dataset", out var path))
    File.WriteAllText(path, serialized);

var labels = dataset.Batches.SelectMany(batch => batch.Truth).ToArray();
var distribution = new
{
    Invoices = dataset.Batches.Sum(batch => batch.Snapshot.Invoices.Length),
    Payments = labels.Length,
    ExpectedGroups = labels.Count(label => label.Lines.Length > 0),
    ExpectedRelationships = labels.Sum(label => label.Lines.Length),
    ExpectedSplits = labels.Count(label => label.Lines.Length > 1),
    NoDefiniteMatchPayments = labels.Count(label => label.Lines.Length == 0 && label.Scenario != "refund-debit"),
    ExplicitUnmatchedPayments = labels.Count(label => label.Scenario is "unmatched" or "missing-payer"),
    UnlabelledInvoices = dataset.Batches.Sum(batch => batch.Snapshot.Invoices.Length)
        - labels.SelectMany(label => label.Lines).Select(line => line.InvoiceId).Distinct().Count(),
    Scenarios = labels.GroupBy(label => label.Scenario).OrderBy(group => group.Key, StringComparer.Ordinal)
        .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal)
};

object? performance = null;
object? stageProfile = null;
Evaluation? accuracy = null;
if (strategy != "generate")
{
    using var process = Process.GetCurrentProcess();
    for (var run = 0; run < warmups; run++)
        Run();
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    var readings = new List<Sample>();
    BatchResult[] results = [];
    for (var run = 0; run < samples; run++)
    {
        results = [];
        var gen0 = GC.CollectionCount(0);
        var gen1 = GC.CollectionCount(1);
        var gen2 = GC.CollectionCount(2);
        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var started = Stopwatch.GetTimestamp();
        results = Run();
        var elapsed = Stopwatch.GetElapsedTime(started);
        readings.Add(new(elapsed.TotalMilliseconds, GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore,
            GC.CollectionCount(0) - gen0, GC.CollectionCount(1) - gen1, GC.CollectionCount(2) - gen2));
    }
    process.Refresh();
    var peak = process.PeakWorkingSet64;
    var sorted = readings.OrderBy(reading => reading.Milliseconds).ToArray();
    var median = (sorted[(samples - 1) / 2].Milliseconds + sorted[samples / 2].Milliseconds) / 2;
    performance = new
    {
        MedianMilliseconds = median,
        P95Milliseconds = sorted[(int)Math.Ceiling(samples * 0.95) - 1].Milliseconds,
        MinMilliseconds = sorted[0].Milliseconds,
        MaxMilliseconds = sorted[^1].Milliseconds,
        RecordsPerSecond = 1_000 * records / median,
        MeanAllocatedBytes = readings.Average(reading => reading.AllocatedBytes),
        PeakProcessWorkingSetBytes = peak > 0 ? (long?)peak : null,
        Readings = readings
    };
    accuracy = new Evaluation();
    for (var index = 0; index < results.Length; index++)
        accuracy.Verify(dataset.Batches[index], results[index]);
    if (profile)
    {
        var profileSamples = new List<object>();
        for (var run = 0; run < samples; run++)
        {
            long exactTicks = 0, investigationTicks = 0, subsetTicks = 0;
            foreach (var batch in dataset.Batches)
            {
                var start = Stopwatch.GetTimestamp();
                var outcome = ExactReferenceEngine.Run(batch.Snapshot);
                var end = Stopwatch.GetTimestamp();
                exactTicks += end - start;
                InvestigationEngine.Observe(batch.Snapshot, outcome);
                start = Stopwatch.GetTimestamp();
                investigationTicks += start - end;
                if (strategy == "advanced")
                {
                    SubsetMatching.Find(batch.Snapshot, outcome, out _);
                    subsetTicks += Stopwatch.GetTimestamp() - start;
                }
            }
            profileSamples.Add(new
            {
                ExactMs = Stopwatch.GetElapsedTime(0, exactTicks).TotalMilliseconds,
                InvestigationMs = Stopwatch.GetElapsedTime(0, investigationTicks).TotalMilliseconds,
                SubsetMs = strategy == "advanced" ? (double?)Stopwatch.GetElapsedTime(0, subsetTicks).TotalMilliseconds : null
            });
        }
        stageProfile = profileSamples;
    }
}

Console.WriteLine(ReconciliationEvidence.Serialize(new
{
    dataset.GeneratorVersion, dataset.Seed, dataset.Records, dataset.BatchRecords, dataset.StressEvery,
    Batches = dataset.Batches.Length, Fingerprint = fingerprint,
    Strategy = strategy, Baseline = ExactReferenceEngine.Version + " + " + InvestigationEngine.Version,
    Advanced = SubsetMatching.Version, Distribution = distribution, Performance = performance, Accuracy = accuracy, StageProfile = stageProfile,
    Environment = new
    {
        RuntimeInformation.FrameworkDescription, RuntimeInformation.OSDescription, RuntimeInformation.ProcessArchitecture,
        System.Environment.ProcessorCount, GCSettings.IsServerGC, Warmups = warmups, Samples = samples,
        TieredCompilation = System.Environment.GetEnvironmentVariable("DOTNET_TieredCompilation")
    }
}));
return accuracy?.InvariantViolations > 0 ? 1 : 0;

BatchResult[] Run() => dataset.Batches.Select(batch =>
{
    var outcome = ExactReferenceEngine.Run(batch.Snapshot);
    var states = 0;
    var observations = strategy == "advanced"
        ? InvestigationEngine.ObserveWithCombinations(batch.Snapshot, outcome, out states)
        : InvestigationEngine.Observe(batch.Snapshot, outcome);
    return new BatchResult(outcome, observations, states);
}).ToArray();

int ReadInt(string name, int fallback, int min, int max) => !arguments.TryGetValue(name, out var value) ? fallback
    : int.TryParse(value, out var number) && number >= min && number <= max ? number
    : throw new ArgumentException($"Invalid {name}: expected an integer between {min} and {max}.");

internal sealed record Sample(double Milliseconds, long AllocatedBytes, int Gen0, int Gen1, int Gen2);
