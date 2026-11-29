# Progress

Verified on 2026-11-29.

## Milestones

- **M0–M4** are approved. M4 is recorded at `ee53026`. Authentication, ingestion, tenant isolation, source retention, deterministic reconciliation and database readiness remain covered by regression tests.
- **M5** is implemented and verified locally. Finance Analysts prepare investigations, Reviewers post and reverse reasoned allocations, and Auditors inspect sources and decision history. See [matching review and financial investigations](INVESTIGATIONS.md).
- **M6** is implemented and verified locally. Marketplace settlements use immutable temporal rules, traceable source components, reviewed bank and refund decisions, historical balances, deterministic replay and read-only scenarios. See the [marketplace contract and demo](TEMPORAL_FINANCIAL_RULES.md).

## M6 verification

| Check | Result |
|---|---|
| .NET Release test suites | 93 passed, 0 failed, 0 skipped. The total includes 55 unit/API tests and 38 real PostgreSQL tests, also run with separate category filters. M6 adds 8 unit cases and 6 PostgreSQL cases, and extends the existing migration test. |
| PostgreSQL persistence and concurrency | Independent connections verified GiST overlap rejection, competing Reviewer deposit decisions and concurrent refund import confirmation, stale revisions, shared bank capacity, atomic rollback after a deferred audit error, and append-only rule permissions. Persisted balances showed that cash refunds leave original bank credits consumed. Cross-organization and role checks, CSRF, unknown request fields and the 2,000-record workload bound were exercised. |
| Migration and history | A fresh Compose database applied all migrations through `20261129202720_TemporalMarketplaceM6`. A separate populated upgrade applied M5 and then M6, preserving original sources, run snapshots and hashes, postings, a native M5 reversal, review observation, decision, audit, and their balances. M4 replay still verified. M6 history independently reconstructed source visibility, posted balances and later restorations at distinct cutoffs. |
| Playwright and golden evidence | Four Chromium journeys passed against the Compose application and PostgreSQL. M3 verified 17 import fixtures. M4 verified 15 payment decisions and 10 invoice balances. M5 verified reviewed splits, partial reversal and audit. M6 verified publication, marketplace ingestion, five payout scenarios, component attribution, deposit and cash confirmation, replay after supersession, a counterfactual, and unchanged balances and Auditor evidence. |
| Build and security baseline | Locked .NET restore, Release build, EF pending-model check, `npm ci`, lint, TypeScript check, Vite build and `actionlint` passed. NuGet and npm listed no vulnerable dependencies. Gitleaks reported no findings in Git history or the worktree scan. |
| Local Compose | Rootless Docker 29.10.1, Compose 5.8.1, Node 24.22.3 and PostgreSQL 18.7. The checked-in Dockerfile built with the temporary host networking override described below. PostgreSQL answered `SELECT 1`. Readiness returned 503 during database shutdown, liveness stayed 200, and readiness recovered to 200 after restart. |

M6 covers the synthetic TRY contract. The bank decision supports one full credit per positive settlement. Business and recorded cutoffs use retained application evidence and event timestamps. Exact PostgreSQL commit visibility and history outside the retained ledger are outside that contract. The local Data Protection and Npgsql warnings described under M5 were also present. Hosted CI and deployment are outside local verification. The verified local baseline is ready for M7.

## M5 verification

| Check | Result |
|---|---|
| .NET Release test suites | 79 passed, 0 failed, 0 skipped. The aggregate includes all 32 real PostgreSQL tests. Filtered runs passed 47 unit/API tests and 32 PostgreSQL integration tests separately. M5 adds 8 unit cases and 11 PostgreSQL cases to the M4 baseline. |
| PostgreSQL concurrency and authorization | Independent connections verified manual/manual, automatic/manual, competing approvals, and allocation/reversal with version conflict responses and final database assertions. Tests covered role changes after evaluation began, self-review, tenant scope, CSRF, request fields and amount validation, posting caps, idempotent retries and deferred audit rollback. |
| Migration | Clean Compose applied all migrations through `20261129194911_ReviewedReconciliationM5`. The PostgreSQL migration test seeded two M4 postings and reproduced their legacy SHA-256 result after upgrading. A separate Compose upgrade from the previous M4 application image preserved 3 runs, 3 canonical evidence records, 6 allocations, 4 invoice balances and 3 run audit events. It backfilled 6 payment balances. |
| Compose and regression fixtures | Compose configuration and clean startup passed on PostgreSQL 18.7. Executing `SELECT 1` succeeded. Readiness returned 503 during shutdown while liveness remained 200. Readiness returned to 200 after restart. All 17 import fixtures and the M4 comparison of 15 payment decisions and 10 invoice balances passed. |
| Automated browser verification | Three Chromium journeys passed against the running Compose application and PostgreSQL. M3 verified import and provenance. M4 verified the saved run, partial payments and replay. M5 verified Analyst imports, automatic and partial matches, candidate evidence, both split directions, a partial reversal, an idempotent retry, and Auditor source download, decision history and denied write. No manual browser session was included. |
| Build and static checks | Locked .NET restore, Release build, EF pending-model check, `npm ci`, lint, TypeScript check, Vite production build and `actionlint` passed. NuGet and npm reported no known vulnerable dependencies. Gitleaks found no leaks in the worktree scan or repository history. |

M5 supports reviewed one-to-many and many-to-one allocations with protected bank and invoice balances. A reversal appends a compensating entry and restores up to the unreversed amount on both sides. The business cutoff filters source dates. Opening balances reflect the state at snapshot capture, so historical reproduction verifies the saved result using those captured balances. See the [allocation and snapshot contract](INVESTIGATIONS.md#atomicity-and-migration).

The local rootless Docker bridge could not reach NuGet. Clean image verification used the checked-in Dockerfile with a temporary Compose override setting `services.app.build.network` to `host` and `services.app.build.entitlements` to `[network.host]`. Runtime services retained the loopback Compose bindings. Local startup retained the existing Data Protection key storage and Npgsql Kerberos warnings. Hosted CI and deployment were outside local verification.

## M4 verification

| Check | Result |
|---|---|
| Locked restore, Release build and EF model check | Passed. Release build had zero warnings and errors. EF reported no pending model changes. |
| `dotnet test LedgerLens.slnx --no-build --configuration Release` | 60 passed, 0 failed, 0 skipped. This total includes 21 PostgreSQL integration tests. All 21 also passed when rerun with `--filter "Category=PostgreSQL"`. |
| Financial results | Exact reference, multiple independent payments, 1,000 TRY closure and 300 TRY partial remainder passed. Equal amounts, ambiguous issuers, contradictory counterparties, outgoing payments, excess and previously posted payments were verified. Unit tests checked signed bigint boundaries, conservation and canonical ordering. |
| PostgreSQL transactions | Independent connections and controlled advisory lock waits proved one committed allocation for competing runs and retry keys. A concurrent import invalidated a previously captured revision. A change to the requesting user's role prevented posting. Cross-account and cross-organization relationships, duplicate postings, and aggregate caps were rejected by PostgreSQL. A deferred audit failure rolled back run evidence, allocations, balances and revision. |
| Compose | A clean PostgreSQL 18.7 volume applied M2, M3 and `20261129190603_DeterministicReconciliationM4`. Actual readiness returned 503 during database stop while liveness returned 200. Readiness recovered after restart. |
| Golden and browser workflows | All 17 M3 import cases passed through the running application. M4 verified 15 cutoff decisions and 10 invoice balances against independent expectations, including retries, later cutoff, authorized audit and isolation. Chromium exercised import, account and cutoff selection, allocation, unresolved evidence, balances, reproduce, rerun and auditor access in a mobile viewport. |
| Frontend and security baseline | `npm ci`, lint, typecheck and Vite build passed. NuGet and npm audits reported no known vulnerable packages. Gitleaks reported no findings in source or Git history. `actionlint` passed. |

## Performance and limitations

The Release domain-only sanity test used 500 invoices and 1,000 payments with 20 warm runs on x86-64 Intel Core i7-8750H, 12 logical CPUs and 15 GiB RAM. The measured total was 115.90 ms, about 5.80 ms per run. It excludes database reads and writes, JSON persistence and HTTP. See the [reproduction command](MATCHING_ALGORITHMS.md#reproducible-performance-sanity-check).

M4 uses one bank account per run and bounds each scope to 2,000 invoices and 2,000 transactions. The inclusive cutoff filters invoice issue dates and transaction booking dates. Starting balances reflect all allocations visible in the captured PostgreSQL snapshot, including allocations from later business dates. Reproduction uses the saved inputs and cannot post new allocations. Automatic postings use exact TRY minor units. A whole eligible bank payment can partially settle an invoice, and ambiguous, conflicting or excess payments remain unresolved. Local verification used .NET 10.0.404, Node 24.22.3, rootless Docker 29.10.1 and Compose 5.8.1. The existing local key-storage and Npgsql Kerberos limitations remain. Hosted CI and deployment have not been verified.
