# Progress

Verified on 2026-11-29.

## Milestones

- **M0 and M1** are approved and committed as `289c45a`. The modular monolith, status workspace, PostgreSQL readiness, Compose and CI baseline remain in place.
- **M2** is approved and committed as `a0d280a`. Identity sessions, organization and role enforcement, scoped financial persistence, and append-only audit protections remain verified by the regression suite.
- **M3** is implemented and verified locally. Finance Analysts can preview, validate, and confirm UBL-TR XML or bank CSV. Financial readers can inspect invoices and bank transactions, browse import history, and download authorized originals. UI amounts remain exact at signed bigint boundaries.
- **M4** is the next approval gate. It covers deterministic allocation and reconciliation, which use the M3 source records as inputs.

## M3 verification

| Check | Result |
|---|---|
| Locked restore, Release build, and EF migration model check | Passed. Build reported zero warnings and errors. EF reported no pending model differences. |
| `dotnet test LedgerLens.slnx --no-build --configuration Release` | 44 passed, 0 failed, 0 skipped. The 13 PostgreSQL tests cover existing M2 behavior and M3 identity, transaction, and organization constraints. |
| Parser and upload safety | Validated the approved namespace and profile, exact cents, malformed XML and CSV, UTF-8/BOM, DTD and external resource denial, parser size and resource limits, wrong role, CSRF, cross-organization and preview ownership, expiry and cleanup, confirmation after a role change, and exact 5 MiB acceptance plus rejection one byte over the limit. |
| Data integrity | PostgreSQL verified identical file reuse, semantic record duplicates, distinct equal-amount records, issuer and UUID scoping, stale preview conflicts, and concurrent confirmation. A deferred database error rolled back source data, receipt and audit together. An approved retry succeeded. |
| Compose and health | Both M2 and M3 migrations applied on a fresh PostgreSQL 18.7 volume. Rebuild found the database current. During a database stop readiness returned 503 and liveness 200. Readiness returned 200 after restart. |
| Synthetic pipeline | Repeated seed 42 generation was byte-identical. All 17 independently specified golden cases passed via HTTP against the application and PostgreSQL. Source downloads matched original bytes. |
| Frontend | `npm ci`, lint, typecheck, and Vite build passed. Chromium exercised file selection, XML and CSV previews, invalid-row feedback, confirmation, original download, history, source inspection, outgoing filter, exact displayed amounts, and mobile layout. |
| Security baseline | NuGet and npm audits reported no known vulnerable packages. Gitleaks reported no findings in current source or Git history. `actionlint` passed. |

## Environment and limits

Local verification used .NET SDK 10.0.404, Node 24.22.3, rootless Docker 29.10.1, Compose 5.8.1, PostgreSQL 18.7 and Playwright Chromium. See the [ingestion contract](INGESTION.md) for GİB source versions, format limits, storage, cleanup and retention. See the [README](../README.md#try-financial-ingestion) for practice and verification commands.

Confirmed originals and confirmation receipts are retained for the life of the local database. The XML parser verifies the documented subset. Full UBL-TR schema, tax, signature, and GİB compliance are outside that scope. The existing local Data Protection storage and Npgsql Kerberos warning remain as documented. Hosted CI and deployment have not been verified.
