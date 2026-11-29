# Progress

Verified on 2026-11-29.

## Milestones

- **M0–M3** are approved. The latest preceding checkpoint is `28df29b`. The authentication, ingestion, tenant isolation, source retention and readiness paths remain covered by regression and browser checks.
- **M4** is implemented and verified locally. Finance Analysts can reconcile one selected bank account through a business cutoff. Exact-reference results contain balances, allocations and unresolved evidence. Financial readers can inspect and reproduce saved runs. See the [matching contract](MATCHING_ALGORITHMS.md) for policy, API, transaction boundaries and limits.
- **M5** is the next approval gate for discrepancy investigation and reviewed financial decisions.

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
