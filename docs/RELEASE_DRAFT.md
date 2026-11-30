# Initial LedgerLens portfolio release · draft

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

This release is for synthetic-data portfolio use. Reconciliation supports TRY and the documented file formats. Search, request, upload and export scopes are bounded. The legacy Bookworm advisory gate remains open. Production readiness, certified accounting and live banking integration are outside the verified scope.

Local security evidence includes STRIDE, AI-assisted source review, five Semgrep rules, authenticated passive ZAP, Trivy, Gitleaks and CycloneDX. The selected ASVS controls include 18 verified, eight partially verified, one not tested and one not applicable. Authenticated active DAST, project-owner manual security testing, independent human assurance and production infrastructure verification remain deferred. [Security assessment](SECURITY_ASSESSMENT.md)

A version, tag and publication date are pending the separate publication decision. Hosted GitHub Actions verification is pending. MIT license.
