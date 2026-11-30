# M8 matching benchmark

## Compared workloads

- **Baseline** runs the production `exact-reference-v2` engine and `investigation-v1` candidate generation. It retains exact-reference automatic and partial allocations, normalized/reference and evidence-supported amount candidates, canonical ordering and conservation checks.
- **Advanced** runs the same baseline followed by `bounded-subset-sum-v1`. It adds combined payment proposals and deterministic search limits. Financial decisions are identical for the same snapshot. The proposals carry evidence for mandatory independent review before any manual allocation.
- **PostgreSQL capture** calls the application's production read queries from a repeatable-read transaction using the loopback runtime login. It includes account lookup, financial revision, scoped invoices, credits and rejected identity evidence, materialization and ordering. Canonical JSON serialization and SHA-256 are timed separately.
- **HTTP** exercises actual authenticated requests against the Release Compose application and PostgreSQL. Bank preview and confirmation, the full reconciliation request, and the reasoned reviewer write are timed separately. Times include session and organization enforcement, CSRF retrieval, transport and response parsing. Setup, identity login, invoice imports, fixture generation, and untimed verification calls are outside the measurements.

## Algorithm selection and workload bounds

Let I be invoices, P be bank transactions, U be remaining bank credits, K be the number of eligible M5 candidates for a credit and C be its advanced candidate pool.

| Approach | Complexity and practical trade-off |
|---|---|
| Existing exact ordinal reference | Hash lookup plus binary search of date-sorted reference groups. Time is O(I log I + P log P + P log(I + 1)) before string costs. Space is O(I + P) with up to eight evidence IDs per payment. The single-invoice rule can consume a whole credit against an invoice that remains partially open. |
| Existing investigation | Reuses ordered invoices and normalized references. Scans all invoices for each open credit and ranks accepted singles. Worst-case time is O(I log I + P log P + U × (I + K log K)). Space is O(I + P) plus persisted evidence, with O(I) transient ranking storage and at most eight candidates per observation. |
| Indexed, bounded DFS (selected) | Adds O(I log I + P log P) preparation for canonical ordering and indices. Buyer cohort lookup is expected O(1), followed by binary search for the date window and filtering of that window. Without budgets, one issuer's search can attempt O(Σₖ₌₁⁴ C choose k) states. Monotonic subtraction prunes amounts above the remaining target. Attempted states are bounded to 4,096 per credit and 100,000 per run. Work space per credit is O(C + depth), excluding up to five returned proposals. The indices and retained observations are linear in the bounded input and output sizes. |
| Sorted amounts and binary lookup | Efficient for pairs after sorting. The cost and tie handling grow when extending to three and four invoices, and same-amount duplicates still need evidence and bounds. Current binary search narrows date cohorts. |
| Value-indexed DP | O(C × target) time and O(target) memory for existence. A TRY target can approach signed 64-bit capacity. Reconstructing alternative groups also needs provenance. Sparse sums can grow combinatorially. |
| Meet-in-the-middle | Classical search takes roughly O(2^(C/2)) time and memory with hash or sorted lookups. Size-limited variants can enumerate pairs. Additional memory and pairing logic were unwarranted for the chosen depth and state bounds. |
| Graph matching or constraint programming | Ordinary bipartite matching models single edges. Groups share bank and invoice capacities and need hyperedges or constraints. A global optimizer could rank financially ambiguous alternatives using a heuristic. The scoped review problem supports bounded DFS without a solver dependency. |

The advanced engine considers exact covers of two to four outstanding invoices from one issuer. Single-invoice suggestions, partial allocations and multiple payments per invoice retain their baseline paths. Multi-issuer groups, partial group covers, global assignment and arbitrary remittance text are outside the advanced policy. The five-second operational deadline and deterministic limits have different outcomes. [Search contract](MATCHING_ALGORITHMS.md#m8-combined-payment-proposals)

After indexing, the upper bound for each credit's candidate filtering is O(log I + W), where W is the number of invoices in its buyer and date window. W can exceed the 24-item search pool when many invoices fail amount or source checks. The existing snapshot bound caps that scan at 2,000 invoices. The new strategy adds at most 20 proposed lines per eligible credit to persisted evidence. An observation is built once and attached to the relevant existing case.

## Dataset and metrics

Generator v1 creates synthetic TRY invoice and payment records plus independent expected tuples directly from scenario recipes. The development seed is 42 and the evaluation seed is 731. Seeds vary amounts, while both use the same scenario recipes. A configurable batch of up to 2,000 total records represents one isolated synthetic organization and bank account. Evaluation uses 1,000 total records per batch to respect both production per-type limits. The 10,000 and 100,000 runs process multiple independent engine batches. There is no cross-batch allocation or application run above the production limit.

The mix covers exact and normalized references, underpayments, installments, no-reference and anchored splits, unrelated equal amounts, ambiguous alternatives, conflicting payers, duplicate-looking independent credits, overpayments, prior balances, simulated reversal-restored capacity, cash refund debits, unmatched records, and repetitive and oversized candidate pools. Prior allocations and reversals are represented by opening balances and history flags. PostgreSQL regression tests separately verify ledger effects. The canonical dataset fingerprint includes seed, generator version, configuration, sources and independent labels.

- **Evaluation unit** is an entire positive bank credit's intended group of invoice IDs and exact minor-unit amounts. An installment is one separate prediction with one line. A split is correct only when every ID and amount agrees. The distribution also counts individual payment-to-invoice relationships.
- **Automatic predictions** are evaluated over positive credits with opening capacity. The oracle's known payments that did not post count as false negatives in this measure. Unresolved credits also include cases with no known correct posting.
- **Proposals** are evaluated only for credits with remaining funds after the automatic pass. Both strategies receive identical snapshots, opening capacities and residual credits. Retained positive-amount singles precede group combinations, following the UI sections. Identical groups on one credit count once. Split recall separately measures exact multi-line groups across the residual population.
- **Precision** is TP divided by all predictions. **Recall** is TP divided by groups with known truth. **F1** is 2TP divided by 2TP + FP + FN. Any zero denominator gives a JSON null. A plausible alternative with no independent truth counts as an FP for precision, alongside actual incorrect proposals. This measures the reviewer's option burden rather than unauthorized posting.
- **FP rate** is the fraction of credits with no known group that have any prediction. **Top-ranked accuracy** is the fraction of credits with a prediction whose first group agrees with truth. **Ambiguous-candidate rate** is the fraction of eligible credits with more than one visible positive proposal. **Unresolved rate** is the fraction still holding available funds after automatic processing. **Search-limit frequency** divides the number of credits with a candidate, state, run or alternative limit by eligible credits. An eligible credit is a positive bank record with opening capacity.
- **Financial invariants** are checked independently outside timing using widened integer arithmetic, both ledger sides, and proposal identity, scope, date, issuer and exact capacity. Incorrect automatic allocations are the automatic false-positive count. Manual acceptance is verified separately in the review journey, outside proposal accuracy.

The generator exercises known counterexamples and hard limits. It has clean synthetic identifiers and repeatable proportions, with no evidence of real industry precision, recall, or import throughput. Ambiguous cases do not have a labelled correct automatic match.

## Reproduction

Use the pinned .NET SDK and Release build. Each algorithm measurement runs in its own process with tiered compilation disabled and the default workstation GC. Dataset preparation, fingerprinting and validation are outside timing. Warm-ups execute the full workflow. A process-wide GC collection runs before samples. Report medians, nearest-rank P95, range, measured allocation bytes, collection counts, state visits and process high-water working set. The latter includes runtime, setup and warm-up memory. The optional stage profile samples the three domain operations separately from the main performance measurement.

```sh
dotnet restore LedgerLens.slnx --locked-mode
dotnet build LedgerLens.slnx -c Release --no-restore
mkdir -p artifacts/m8-benchmarks
benchmark=tools/LedgerLens.Benchmarks/bin/Release/net10.0/LedgerLens.Benchmarks.dll
dotnet "$benchmark" --strategy generate --seed 731 --records 1000 \
  --dataset artifacts/m8-benchmarks/dataset-1000.json
for records in 1000 10000 100000; do
  for strategy in baseline advanced; do
    DOTNET_TieredCompilation=0 dotnet "$benchmark" --strategy "$strategy" \
      --seed 731 --records "$records" --batch-records 1000 --stress-every 2 \
      --warmups 3 --samples 21 --profile true \
      > "artifacts/m8-benchmarks/$strategy-$records.json"
  done
done
```

Use `--seed 42` for development. `--stress-every` controls how frequently the recipe adds large candidate groups while space remains in the batch. JSON includes the scenario counts, fingerprint, all measurements, metric numerators and denominators. Benchmark artifacts and datasets are ignored by Git.

After starting a disposable Compose stack and exporting `LEDGERLENS_TEST_CONNECTION` as described in the README, run the separate persistence and full application benchmark. It provisions fresh synthetic organizations. It respects the existing authentication rate limit and may wait for the window to reset during setup.

```sh
python3 tests/smoke/benchmark.py --warmups 2 --samples 7 \
  > artifacts/m8-benchmarks/postgresql-http.json
```

## Recorded engine results

Ubuntu 24.04.4 LTS, Linux 7.0.0-44-generic, Intel Core i7-8750H, 12 logical CPUs, 15 GiB RAM, x86-64. SDK 10.0.404 and .NET 10.0.15. Each configuration used three warm-ups, 21 measured iterations and a separate process on the same host. CPU affinity and system load were uncontrolled. Identical configurations reproduced the 1,000-record JSON dataset byte-for-byte. Seed 42 ran both strategies separately at 1,000 records and yielded the same metric counts with different amounts.

| Total | Engine batches | Invoices | Bank transactions | Expected groups | Expected relationships | Expected splits | Ambiguous payments | Explicit unmatched payments | Positive payments without a definite group | Unlabelled invoices |
|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 1,000 | 1 | 710 | 290 | 199 | 241 | 42 | 14 | 28 | 77 | 497 |
| 10,000 | 10 | 7,100 | 2,900 | 1,990 | 2,410 | 420 | 140 | 280 | 770 | 4,970 |
| 100,000 | 100 | 71,000 | 29,000 | 19,900 | 24,100 | 4,200 | 1,400 | 2,800 | 7,700 | 49,700 |

Per 1,000 records the transaction mix contains 31 exact, 28 installments, 28 independent duplicate-looking, 7 each state/candidate/result stress, and 14 each underpaid, split, anchored split, normalized, unrelated equal amount, ambiguous, conflicting payer, overpaid, partly allocated, reversal-restored, refund debit, unmatched, and missing payer. The same proportions repeat at the larger sizes. Both strategies used the same fingerprint at every size.

| Total | SHA-256 dataset fingerprint (seed 731) |
|---:|---|
| 1,000 | `b699a467f03c2fb5b8cdd5794853ab7ac14077fba6857ac9666d7a96d85e6037` |
| 10,000 | `7ea792527f68812dcea08fdf86d9f9ac9b99c3e9eed3a5b026381b1c7e7fc29a` |
| 100,000 | `da8a0eb038c7d44deb89671a76a98940be2f6bc90d4281ec06ceac9a067da088` |

| Total | Strategy | Proposal TP / FP / FN | Proposal precision / recall / F1 | Unresolved | Search-limited | Incorrect automatic | Invariant violations |
|---:|---|---|---|---:|---:|---:|---:|
| 1,000 | Baseline | 84 / 28 / 42 | 75.00% / 66.67% / 70.59% | 203 (73.55%) | 0 | 0 | 0 |
| 1,000 | Advanced | 126 / 91 / 0 | 58.06% / 100.00% / 73.47% | 203 (73.55%) | 21 (7.61%) | 0 | 0 |
| 10,000 | Baseline | 840 / 280 / 420 | 75.00% / 66.67% / 70.59% | 2,030 (73.55%) | 0 | 0 | 0 |
| 10,000 | Advanced | 1,260 / 910 / 0 | 58.06% / 100.00% / 73.47% | 2,030 (73.55%) | 210 (7.61%) | 0 | 0 |
| 100,000 | Baseline | 8,400 / 2,800 / 4,200 | 75.00% / 66.67% / 70.59% | 20,300 (73.55%) | 0 | 0 | 0 |
| 100,000 | Advanced | 12,600 / 9,100 / 0 | 58.06% / 100.00% / 73.47% | 20,300 (73.55%) | 2,100 (7.61%) | 0 | 0 |

Per 1,000 records both strategies automatically posted 73 known groups and left 126 known groups unposted. Automatic precision, recall and F1 were 100%, 36.68% and 53.68%. The proposal FP rate rose from 18.18% to 45.45% and top-ranked accuracy went from 75% to 69.57%. The advanced strategy surfaced all 42 labelled splits per batch at 40% split-only precision, with 35 of 276 eligible credits displaying multiple positive choices. The baseline had no multi-line proposals. The advanced search hit seven candidate, seven state and seven result caps per batch. The separate domain test exhausted the run-wide budget. The increase in coverage carried a review cost and did not change automatic posting or financial resolution.

| Total | Strategy | Median / P95 ms | Min–max ms | Records/s | Allocated MiB per run | Peak process MiB | GC 0 / 1 / 2 over 21 samples | States per run |
|---:|---|---|---|---:|---:|---:|---|---:|
| 1,000 | Baseline | 12.06 / 13.77 | 10.92–14.91 | 82,952 | 1.24 | 65.24 | 4 / 0 / 0 | 0 |
| 1,000 | Advanced | 14.15 / 16.34 | 12.79–16.96 | 70,666 | 1.84 | 65.80 | 7 / 0 / 0 | 28,973 |
| 10,000 | Baseline | 122.66 / 137.52 | 118.44–154.98 | 81,527 | 12.37 | 95.96 | 49 / 22 / 6 | 0 |
| 10,000 | Advanced | 140.27 / 152.15 | 132.51–152.49 | 71,290 | 18.44 | 96.51 | 73 / 27 / 8 | 289,730 |
| 100,000 | Baseline | 1,311.65 / 1,396.45 | 1,281.36–1,498.56 | 76,240 | 123.71 | 392.22 | 460 / 173 / 26 | 0 |
| 100,000 | Advanced | 1,832.77 / 2,070.78 | 1,596.81–2,359.10 | 54,562 | 184.40 | 392.09 | 675 / 191 / 28 | 2,897,300 |

The extra pass added 17.39%, 14.36% and 39.73% to measured median latency across the three sizes. The engine throughput uses total source records divided by elapsed time across all batches. At 100,000 records the working-set peak included the complete in-memory dataset and its preparation. The strategy's additional allocations are visible in allocated bytes per run.

The separate 100,000-record stage profile measured 70.13 ms for exact reconciliation and 1,128.55 ms for M5 observations on the baseline path. On the advanced path it measured 91.90 ms for exact reconciliation, 1,352.90 ms for M5 observations and 213.07 ms for subset evaluation including indices. Stage measurement has separate samples and excludes final augmentation of observations, so the medians are reported independently. Repeated single-invoice scans dominate this workload. The seven intentional state-cap cases use 28,672 of the 28,973 subset extensions per batch. These measurements support limiting the search and keeping the existing automatic logic. No baseline query or ranking optimization was applied. Hardware performance-counter samples were unavailable because the host restricts `perf` access.

## Recorded PostgreSQL and HTTP results

Same host as the engine runs, with rootless Docker 29.10.1, Compose 5.8.1, PostgreSQL 18.7, Npgsql EF provider 10.0.4 and the Release ASP.NET Core 10.0.15 image. Node.js 24.22.3 and npm 11.19.1 built the frontend. The application used its usual runtime and GC configuration. Two warm-ups preceded seven measured samples. With seven samples the nearest-rank P95 is the maximum. Each HTTP sample used a fresh organization and captured exactly 3 UBL-TR invoices and 997 bank rows. The independent expected results were one exact automatic allocation and one 40/60 TRY reviewed split, with 995 unrelated credits. The source fingerprint is `28f6ef94522994522cfb976dce2ef138004709ce7cd8554f37fa7aa1e480d49e`.

| Layer and operation | Median ms | P95 ms | Min–max ms |
|---|---:|---:|---:|
| PostgreSQL and EF read, capture the snapshot | 22.37 | 141.32 | 20.75–141.32 |
| Local canonical snapshot JSON and SHA-256 | 5.04 | 9.09 | 4.10–9.09 |
| HTTP bank CSV preview, 997 rows | 26.12 | 33.83 | 23.44–33.83 |
| HTTP bank confirmation, parse and transactional persistence | 257.06 | 377.70 | 220.27–377.70 |
| HTTP reconciliation, capture, matching, persistence and audit | 342.79 | 599.07 | 320.41–599.07 |
| HTTP Reviewer decision, both allocation lines and audit | 37.84 | 40.10 | 30.80–40.10 |

Median paired preview-plus-confirm throughput was 3,473 bank rows/s. The capture loop used a single stable, pre-reconciliation scope. Its canonical input snapshot was 418,239 UTF-8 bytes. The HTTP workflow verified both intended postings and the zero remaining split credit in every sample. Capture and HTTP measurements run at different boundaries and are reported as independent timings. Layer-specific allocation and peak memory for PostgreSQL and the application were unavailable in this setup. The captured sample and throughput describe the stated local fixture and machine.
