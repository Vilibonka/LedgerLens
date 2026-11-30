# Progress

Verified on 2026-12-01.

## Milestones

- **M0–M4** are approved. M4 is recorded at `ee53026`. Authentication, ingestion, tenant isolation, source retention, deterministic reconciliation and database readiness remain covered by regression tests.
- **M5** is implemented and verified locally. Finance Analysts prepare investigations, Reviewers post and reverse reasoned allocations, and Auditors inspect sources and decision history. See [matching review and financial investigations](INVESTIGATIONS.md).
- **M6** is implemented and verified locally. Marketplace settlements use immutable temporal rules, traceable source components, reviewed bank and refund decisions, historical balances, deterministic replay and read-only scenarios. See the [marketplace contract and demo](TEMPORAL_FINANCIAL_RULES.md).
- **M7** is implemented and verified locally. The organization workspace adds role-aware navigation, persistent themes, a financial dashboard, seven filterable reports and audited CSV downloads.
- **M8** is implemented and verified locally. Combined payment proposals use a bounded search and the existing review workflow. Engine, PostgreSQL and HTTP benchmark results are recorded with reproduction commands.
- **M9 is complete for the approved portfolio scope.** The project owner approved the narrowed scope on 2026-12-01. The default Alpine gate passed, and review of the vulnerability register found no unresolved confirmed critical or high findings for that configuration. [Scope decision](PLAN.md#m9-portfolio-scope-decision) · [Verification](#m9-portfolio-verification)
- **M10 has not started.** The portfolio acceptance criteria are satisfied. M10 requires separate approval.

## M9 portfolio verification

| Check | Result |
|---|---|
| Default PostgreSQL Alpine | The Trivy gate passed with zero critical and high records. A logical restore from Bookworm matched 33 tables and 1,234 rows. A separate restore with the final MFA build verified all four enrolled roles without re-enrollment, preserved recovery-code consumption and matched two saved replays and four scoped financial views. New installations use their own project and volume. [Rehearsal and rollback](POSTGRESQL_MIGRATION.md) |
| Legacy PostgreSQL Bookworm | The original volume remains on the explicit Bookworm profile. The two environments have different collation and sort behavior. The legacy image still fails the Trivy gate with three critical and 109 high raw records. MiniZip false-positive evidence and the remaining triage are retained. |
| Authenticated passive DAST | ZAP passively inspected 139 exchanges spanning four MFA-authenticated roles and anonymous requests. It reported two informational alert types. [Passive evidence](SECURITY_ASSESSMENT.md#passive-http-and-deployment-evidence) |
| Agent-assisted functional verification | A separate 62-exchange direct TLS check exercised MFA, live role changes, tenant boundaries, audit and CSRF-protected logout. Eighteen focused automated regressions passed. [Controlled verification evidence](SECURITY_ASSESSMENT.md#controlled-verification-and-active-dast-disposition) |
| ASVS | 18 verified, eight partially verified, one not tested and one not applicable. The selected MFA checks include one-time use, the 30-second TOTP lifetime and salted recovery-code storage for new and upgraded records. |
| Static and supply-chain checks | Five Semgrep rule fixtures passed. The strict scan of 102 targets reported zero findings and zero parser diagnostics. Gitleaks found no secrets in the scanned history or intended worktree. NuGet and npm reported no known vulnerable packages. CycloneDX 1.7 inventories passed schema validation. |
| Regression and CI | The restored checkpoint passed 109 .NET tests. Both PostgreSQL profiles and the restored MFA database passed the final 119 tests, including 54 real PostgreSQL tests. The Alpine application passed the six existing Chromium workflows and an additional authenticator and recovery journey. Readiness recovery, direct Kestrel TLS, the encrypted key ring, locked build, frontend lint and type checking, seven security helper tests and workflow syntax passed. Hosted CI execution is pending. |

[Assessment and reproduction commands](SECURITY_ASSESSMENT.md) · [Finding dispositions](SECURITY_FINDINGS.md) · [ASVS matrix](ASVS_MATRIX.md)

Authenticated active DAST, owner-led manual assessment, independent third-party assessment, and verification of production reverse-proxy behavior, distributed rate limiting and production key management remain pending under future security assurance. Production readiness remains unverified. [Acceptance criteria](ROADMAP.md#future-security-assurance) · [Turkish owner checklist](M9_OWNER_CHECKLIST.md)

## M8 verification

The invoice reconciliation run adds bounded, deterministic combined payment proposals to the existing investigation evidence. The search uses post-run TRY capacity, payer and date eligibility, one issuer, and an eligible reference anchor when supplied. It records alternatives, limitations and missing remittance evidence. Reviewers can prepare a reasoned split through the existing allocation dialog. [Matching policy and limits](MATCHING_ALGORITHMS.md#m8-combined-payment-proposals)

| Check | Result |
|---|---|
| .NET Release | 105 passed, 0 failed, 0 skipped. Separate runs passed 61 unit/API tests and 44 real PostgreSQL tests. M8 adds six domain tests and three PostgreSQL tests. |
| Financial and access controls | PostgreSQL verified candidate-only persistence without a revision change, Reviewer and Analyst separation, Auditor and cross-tenant scope, CSRF, altered or over-capacity postings, and concurrent review through independent connections. Only one decision posted the two intended amounts. A forced evaluation timeout wrote no run or financial records and the same key succeeded on retry. The 2,001-transaction scope returned 422. Existing shared marketplace capacity, compensating reversals, and saved result replay passed regression tests. |
| Browser | Six Playwright Chromium journeys passed against Compose and PostgreSQL. The M8 journey showed two 100 TRY alternatives at 390 px, opened the second alternative with the keyboard in dark theme, confirmed the 40/60 TRY split with a reason, and checked Auditor read access. The other journeys covered ingestion, automatic reconciliation, investigated allocations and reversals, marketplace history, and reporting. |
| Build and runtime | Locked .NET restore, Release build, EF model verification, npm install, lint, type checking, Vite build, Compose configuration and clean stack startup passed. Fresh PostgreSQL 18.7 applied the existing migrations. Readiness moved from 200 to 503 during database shutdown and recovered to 200 on restart. Liveness stayed 200. The rootless image build used the documented temporary host networking override. |
| Algorithm comparison | The baseline and advanced strategies ran on 1,000, 10,000 and 100,000 source records. The largest measurement used 100 separate engine batches. The application limits each run to 2,000 invoices and 2,000 bank transactions. Proposal recall rose from 66.67% to 100%, F1 rose from 70.59% to 73.47%, and precision fell from 75.00% to 58.06%. Median execution time and allocated bytes increased at every measured size. Both strategies recorded zero incorrect automatic allocations and zero invariant violations on the synthetic datasets. [Benchmark methodology and results](BENCHMARKS.md) |
| Import and full workflow performance | Across seven measured samples, the 997-row bank import ran at 3,473 rows/s including preview and confirmation. A separate 1,000-record snapshot capture had a 22.37 ms median. The full reconciliation request had a 342.79 ms median, and the reasoned two-line reviewer write had a 37.84 ms median. [Database and HTTP results](BENCHMARKS.md#recorded-postgresql-and-http-results) |
| Local baseline scans | NuGet and npm reported no known vulnerable dependencies. Gitleaks reported no findings in Git history or the worktree. `actionlint` passed. |

M8 reused the existing schema and provided the local baseline for M9. Hosted CI and production behavior remain outside the local verification record.

## M7 verification

The dashboard reads current TRY balances. Account and inclusive booking dates filter eligible inflows, net reconciled amounts and available bank funds. The reconciliation rate divides net reconciled amounts by eligible inflows in that same scope and is unavailable for a zero denominator. Invoice balances, discrepancy aging, marketplace comparisons and import statistics are organization-wide. See the [metric definitions and historical boundaries](SPEC.md#m7-operational-metrics).

The seven reports cover invoice reconciliation, outstanding invoices, unallocated bank funds, open discrepancies, marketplace settlement differences, reconciliation activity and import validation. Exports use the applied filters against a fresh database snapshot. Intervening postings can change the results. See the [report and CSV contract](SPEC.md#m7-reports-and-csv).

| Check | Result |
|---|---|
| .NET Release | 96 passed, 0 failed, 0 skipped. Separate runs passed 55 unit/API tests and 41 real PostgreSQL tests. M7 adds three PostgreSQL tests and extends the existing reversal and marketplace regressions. |
| Reporting integrity | The independent fixture verified 173,000 minor units of eligible credit, 150,000 reconciled, 23,000 available, an 86.71% rate and 270,000 outstanding. The filtered cohort, CSV and dashboard agreed on the available amount. PostgreSQL tests covered inclusive dates, empty cohorts, amounts beyond JavaScript safe integers, current aging, missing values, partial allocations, reversals, cash refunds, settlement deduplication and derivation of import statistics. |
| Access and export | Verified cross-organization denial, lookup of an account outside the tenant, Reviewer and Auditor export permissions, missing CSRF, formula-prefix handling, CSV quoting and embedded newlines, signed minor units, the 5,000-row cap, and audit events on successful exports. Tenant switches remount the organization view and abort its in-flight requests. The browser verified that a delayed response from the previous tenant stayed out of the new view and that logout cleared the view. |
| Browser and visual review | Five Playwright Chromium journeys passed against Compose and PostgreSQL. M7 verified the dashboard, filters, page totals, signed settlement comparisons, an exported file, loading and error recovery, and a read-only Auditor investigation. The browser checked selected text contrast pairs in both themes, keyboard focus, the chart table, scrollable mobile reports, and 1,440, 820 and 390 px viewports. Earlier workflows covered dialog focus and return, and marketplace detail reflow at 440 px. |
| Build and local services | Locked .NET restore, Release build, EF pending-model check, `npm ci`, lint, typecheck, Vite build, `actionlint` and Compose validation passed. Fresh PostgreSQL 18.7 applied all migrations. Readiness became 503 during database shutdown while liveness stayed 200, then readiness recovered to 200. As in M6, the rootless image build used the temporary host networking override. |
| Local baseline scans | NuGet and npm reported zero known vulnerable dependencies. Gitleaks found no secrets in Git history or the source worktree scan. |

The [reporting contract](SPEC.md#m7-operational-metrics) documents the current snapshot, financial populations, coverage, roles and CSV format. Eleven actual Chromium screenshots were reviewed in the local ignored `artifacts/m7-review/` directory. They cover light and dark dashboards, reports, investigations, reconciliation, tablet and mobile layouts, rule history, saved replay and a counterfactual. Accessibility evidence covers the named checks. Hosted CI and formal accessibility conformance remain outside local verification. The local M7 baseline is ready for M8.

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
