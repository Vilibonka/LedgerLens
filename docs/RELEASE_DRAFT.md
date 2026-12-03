# LedgerLens v1.0.0 portfolio release · proposed

LedgerLens is a financial reconciliation and investigation workspace for synthetic TRY records. It explains how invoices, bank payments and marketplace statements produced a balance, preserves the inputs and rule versions behind decisions, and gives reviewers a traceable path from evidence to posting.

## What is included

- UBL-TR and CSV import with preview, source retention and duplicate detection.
- Deterministic exact-reference reconciliation, partial payments and bounded grouped candidates for independent review.
- Reasoned reviewer allocations and reversals, historical rule selection, saved calculation replay and read-only counterfactuals.
- Financial dashboards, filterable reports, audited CSV exports and original-source links.
- Separate tenant roles, mandatory TOTP, replay protection, salted recovery code hashes and transactional audit evidence.

The ASP.NET Core and React application uses PostgreSQL with checked integer TRY balances, decimal fee rates and scoped transaction locks. The seeded M8 evaluation increased candidate recall from 66.67% to 100% and F1 from 70.59% to 73.47%. Candidate precision fell from 75.00% to 58.06%, and latency and allocated memory increased. The 100,000-record case used 100 independent engine batches. The evaluation observed zero incorrect automatic allocations or financial invariant violations. [Benchmark report](BENCHMARKS.md)

## Install and inspect

Use a local Docker Engine, Compose and OpenSSL. The default stack builds the ASP.NET Core and React application and initializes PostgreSQL Alpine. The optional Chromium demo also needs Node.js 24.22.3 and Python 3. Read the [quick start](../README.md#quick-start), [demo](DEMO.md) and [migration and rollback procedure](POSTGRESQL_MIGRATION.md).

## Scope and limitations

LedgerLens is a software engineering portfolio application for synthetic TRY financial data. Reconciliation supports the documented file formats and bounds search, request, upload and export scopes. LedgerLens carries no accounting software certification. Production banking and marketplace operation remain unverified. PostgreSQL Alpine is the only supported database profile for v1.0.0. Bookworm is retained solely for legacy migration and recovery, still fails its separate security gate and has no owner-approved vulnerability risk acceptance.

Scoped security hardening and authenticated passive DAST are complete for the isolated Alpine portfolio configuration. The reported Alpine BusyBox and OpenSSL advisories were remediated and the subsequent hosted scan passed. Scanner results apply to the revision and advisory data used in each run. The selected ASVS controls include 18 verified, eight partially verified, one not tested and one not applicable. Authenticated active DAST, project-owner manual security assessment, independent human assurance and production infrastructure verification remain deferred. [Security assessment](SECURITY_ASSESSMENT.md) · [Hosted findings](SECURITY_FINDINGS.md#hosted-alpine-package-update)

Version v1.0.0 is proposed. Public publication and release require separate owner approval. [Hosted verification](PROGRESS.md#m10-b-private-publication-checkpoint) · [MIT license](../LICENSE)
