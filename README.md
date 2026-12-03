# LedgerLens

LedgerLens is a multi-tenant financial reconciliation and discrepancy investigation workspace for synthetic TRY data. It connects invoices, bank transactions and marketplace statements, explains how balances changed and lets a reviewer reproduce a decision from retained evidence.

**Stack** · ASP.NET Core 10, C#, PostgreSQL 18, EF Core, React, TypeScript and Docker Compose

![Financial overview populated with synthetic bank credits, reconciled amounts and discrepancy aging](docs/screenshots/dashboard.png)

## Why LedgerLens

A bank reference can be incomplete or ambiguous. A single credit can pay several invoices. A marketplace settlement can be correct under an older commission schedule and wrong under today's schedule. LedgerLens keeps the original records, observed evidence, rule versions and decision history together so finance teams can investigate each difference.

- **Evidence before allocation.** A deterministic exact-reference pass can apply supported full and partial payments. Bounded subset-sum surfaces alternative groupings for independent review. The Reviewer records a reason before posting or reversing an allocation.
- **Historical financial rules.** Effective dates and publication times determine which commission, fee and rounding rules applied. Saved calculation inputs and versioned results support SHA-256 replay verification.
- **Counterfactuals.** Evaluate a hypothetical rate, rule or refund against a captured settlement. Scenarios return comparison results and leave the saved calculation and ledger balances intact.
- **Traceable reporting.** Dashboards and seven filterable reports link to source files and investigations. Reviewer and Auditor CSV exports are bounded, audited and protect untrusted text from formula interpretation.

[Grouped matching](docs/screenshots/grouped-matching.png) · [Counterfactual analysis](docs/screenshots/counterfactual.png) · [All screenshots](docs/DEMO.md#application-screenshots)

## Architecture

```mermaid
flowchart LR
    Web["React / TypeScript workspace"] -->|"Same-origin HTTP API"| Api["ASP.NET Core modular monolith"]
    Api --> Domain["Reconciliation and settlement engines"]
    Api -->|"EF Core / restricted runtime role"| Postgres[("PostgreSQL 18 · Alpine")]
    Migrator["One-shot EF migrator"] -->|"Separate schema-owner role"| Postgres
```

The application serves the React 19 and Vite 8 build from ASP.NET Core 10. EF Core and Npgsql persist normalized inputs, bounded snapshots, allocation ledgers, rule versions and audit events. Docker Compose starts the database, applies migrations and waits for readiness. xUnit and Playwright exercise the API, PostgreSQL and browser.

TRY amounts use integer kuruş throughout the ledger. Marketplace components use decimal rates and explicit rounding to minor units. Transaction-scoped locks, live capacity checks and composite foreign keys constrain writes. Membership is checked at the API boundary. Administrator, Finance Analyst, Reviewer and Auditor roles separate duties. Password sign-in requires TOTP enrollment or verification before access to organization data. Reused TOTP steps and redeemed recovery codes are rejected. Recovery codes are individually salted and hashed. [Architecture and permissions](docs/ARCHITECTURE.md) · [Security policy](SECURITY.md)

## Benchmarks

M8 compared the exact-reference and single-invoice baseline with the same baseline plus bounded group suggestions. Totals cover separate 1,000-record engine batches, including **100 batches for the 100,000-record case**.

| Source records | Engine batches | Median baseline → advanced | Allocated MiB baseline → advanced | Search-limited credits baseline → advanced |
|---:|---:|---:|---:|---:|
| 1,000 | 1 | 12.06 → 14.15 ms | 1.24 → 1.84 | 0 → 21 |
| 10,000 | 10 | 122.66 → 140.27 ms | 12.37 → 18.44 | 0 → 210 |
| 100,000 | 100 | 1,311.65 → 1,832.77 ms | 123.71 → 184.40 | 0 → 2,100 |

Candidate recall rose from **66.67% to 100%** and F1 from **70.59% to 73.47%**. Candidate precision fell from **75.00% to 58.06%**, increasing the number of proposals that require reviewer judgment. Recall measures whether the expected group appeared among review proposals on labelled synthetic cases. The automatic pass and unresolved rate were unchanged. The seeded evaluation observed zero incorrect automatic allocations and zero financial invariant violations.

The separate M8 application measurements recorded a **22.37 ms** median PostgreSQL and EF snapshot read and a **342.79 ms** median HTTP reconciliation workflow, which included reads, matching, writes and audit. [Benchmark methodology, limits and samples](docs/BENCHMARKS.md)

## Quick start

Use a local Docker Engine with Compose v2 or later and OpenSSL. PostgreSQL 18 Alpine is the only supported database profile for the v1.0.0 portfolio release. Compose builds the web and API images. Create `.env` from the template once per installation, then put a separate `openssl rand -hex 24` value in each of its three password fields.

```sh
umask 077
cp -n .env.example .env
docker compose config --quiet
docker compose up --build --wait
docker compose exec app dotnet LedgerLens.Api.dll bootstrap-admin example "Example organization" admin@example.test
```

Bootstrap prompts for a password. Open the workspace at [127.0.0.1:8080](http://127.0.0.1:8080), sign in and enroll your authenticator. Keep the recovery codes private. Subsequent starts use `docker compose up --wait`. Stop with `docker compose down` to retain data and the application key ring. PostgreSQL binds to loopback port 5433 by default. The packaged loopback profile uses HTTP. The development guide covers direct HTTPS, host SDKs, role setup and troubleshooting. Existing Bookworm installations require the separate profile and a logical restore to move to Alpine. [Local development](docs/DEVELOPMENT.md) · [Bookworm to Alpine and rollback](docs/POSTGRESQL_MIGRATION.md)

## Reproducible demonstration

Install Node.js 24.22.3, Python 3, OpenSSL, Docker and Compose. The setup command builds a separate local Alpine stack and installs the locked Chromium tooling. Run the demo to follow seven synthetic browser journeys and optionally create an Auditor login for inspection.

```sh
bash tools/portfolio-demo.sh setup
bash tools/portfolio-demo.sh run --inspect
```

The demo prints the loopback URL and synthetic Auditor email. Use the password you entered at the prompt and enroll your own authenticator. The demo keeps its own volumes and uses Docker-assigned loopback ports. Subsequent startup uses `bash tools/portfolio-demo.sh start`. [Demo guide and workflow tour](docs/DEMO.md)

## Verification

The regression baseline covers 119 .NET tests, including 54 with real PostgreSQL, and seven Chromium journeys. The verification guide lists locked restore, build, EF checks, dependency audits and local runtime commands. [Local verification commands](docs/DEVELOPMENT.md#verification) · [Execution record](docs/PROGRESS.md)

The M9 portfolio assessment combined STRIDE threat modelling, AI-assisted source review, five custom Semgrep rules, authenticated passive ZAP, Trivy dependency and image analysis, Gitleaks and CycloneDX inventories. The scoped OWASP ASVS results were **18 verified, 8 partially verified, 1 not tested and 1 not applicable**. Authenticated active DAST, project-owner manual security testing, independent human assurance and production infrastructure verification remain deferred. [Assessment scope and results](docs/SECURITY_ASSESSMENT.md) · [Selected ASVS controls](docs/ASVS_MATRIX.md) · [Findings and remediation](docs/SECURITY_FINDINGS.md) · [Hosted verification](docs/PROGRESS.md#m10-b-private-publication-checkpoint)

## Documentation and scope

| Topic | Guide |
|---|---|
| System design and tenant boundaries | [Architecture](docs/ARCHITECTURE.md), [threat model](docs/THREAT_MODEL.md) |
| Financial behavior and limitations | [Specification](docs/SPEC.md), [matching](docs/MATCHING_ALGORITHMS.md), [investigations](docs/INVESTIGATIONS.md) |
| Operations and local recovery | [Development](docs/DEVELOPMENT.md), [PostgreSQL recovery](docs/POSTGRESQL_MIGRATION.md) |
| Portfolio and release | [CV and interview material](docs/PORTFOLIO.md), [changelog](CHANGELOG.md), [roadmap](docs/ROADMAP.md) |

LedgerLens is a synthetic-data portfolio application. Certified accounting, live banking or marketplace connections, real financial data and production operation are outside the verified scope. Reconciliation supports TRY, UBL-TR invoice XML and the documented CSV formats. Candidate search and report exports have explicit limits. Legacy Bookworm is retained solely for migration and recovery. It still fails its separate security gate, and the owner has granted no risk acceptance for its vulnerabilities. Scanner results describe the scanned revision and advisory data at the time of the run. [Security findings](docs/SECURITY_FINDINGS.md) · [Legacy migration and recovery](docs/POSTGRESQL_MIGRATION.md)

## License

[MIT](LICENSE)
