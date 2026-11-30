# LedgerLens M9 application security assessment

## Scope and environment

Baseline commit `e5b0dcc07c6329f27d9fac519b7d4967df307b36`. Local assessment date 2026-11-30. Runtime was .NET SDK 10.0.404 and ASP.NET Core 10.0.15, Node.js 24.22.3, rootless Docker 29.10.1, Compose 5.8.1, and PostgreSQL 18.7. Application inputs and test identities were synthetic. The non-root API and a disposable migration container used separate database identities. The temporary project had its own network, database, app key volume, randomly assigned ports and generated credentials. Ports were bound to 127.0.0.1. The rootless build used a temporary host networking override for dependency downloads. The runtime services retained their local bindings.

Methods were agent-performed source inspection, static scanning, passive dynamic evidence collection from fixed application journeys, automated PostgreSQL and browser regressions, and dependency and image inventory. The HTTP recorder uses normal authentication with ASP.NET Core Identity, cookies and CSRF. ZAP imports recorded responses in a network-disabled container. Scope is the fixed local origin and explicitly listed paths. The recorder bounds request count and body size, sends at most four requests per second, and fails if a request redirects or a protected request misses its expected status.

Independent human penetration testing, active DAST, systematic fault injection, distributed rate limits, externally terminated TLS, production key custody, and hosted execution are outside the evidence recorded here. The completion gate in the [plan](PLAN.md) remains open.

## Source review and evidence

| Component and surfaces | Reviewed behavior and verification boundary |
|---|---|
| `LedgerLens.Api/Authentication.cs`, `OrganizationAccess.cs`, `OrganizationAdministration.cs`, `OperatorCommands.cs`, `Program.cs` | Identity uses its password hasher and security stamp. Login and account lockout have distinct controls. Group authorization and live scope are required. Bootstrap consumes the password on stdin. Reviewed session and role elevation paths against the [authorization matrix](ARCHITECTURE.md#authorization-matrix). Database integration and passive journeys exercise the main cases. Response policy and cookie scope findings are in the [register](SECURITY_FINDINGS.md). |
| `ImportEndpoints.cs`, `Infrastructure/Ingestion`, `FinancialRecords.cs` | Request limits and preview ownership, strict XML reader and CSV decoding, normalized identities, paths discarded, and original retrieval scoped by tenant. Verified parser tests and PostgreSQL ownership, expiry, rollback and idempotency. Global persisted storage capacity remains an operational concern. |
| `ReconciliationEndpoints.cs`, `InvestigationEndpoints.cs`, `Infrastructure/Reconciliation`, `Domain/Reconciliation` | Read snapshot, serialized writer, request DTOs, live role and revision checks, protected capacities and bounded search. Reviewed independent reviewer, stale inputs, retries, reversals, and domain deadlines with PostgreSQL and engine regressions. The M9 changes leave the matching algorithm and numerical rules untouched. |
| `FinancialRuleEndpoints.cs`, `MarketplaceEndpoints.cs`, `Infrastructure/Marketplace` | Published periods and calculation evidence are retained, and scenario and replay routes compute bounded read-only results. Tests cover temporal overlap, supersession, shared cash capacity, and independent concurrent confirmation. |
| `ReportingEndpoints.cs`, `ReportingCsv.cs`, `Infrastructure/Reporting`, `src/web/src` | Parameterized report data and scoped filters, bounded rows, audited CSV with formula neutralization and React text rendering, request cancellation on scope change. Existing report and browser tests represent the verified paths. |
| `Infrastructure/Persistence/Migrations`, `infrastructure/postgres`, `Dockerfile`, `compose.yaml` | Bootstrap, runtime and migrator identities, guarded balance triggers and qualified `SECURITY DEFINER` search paths. PostgreSQL tests assert restricted source and audit updates and role-sensitive writes. Owners and backups remain privileged. |
| `tests/smoke`, `tools`, `security`, `.github/workflows`, project and web lockfiles | Local test tooling uses argument vectors, verified pinned dependencies, read-only hosted workflow permissions and private runtime artifacts. Review covers syntax and locally executed commands. |

## Static and dependency checks

- Semgrep Community Edition 1.187.0 runs five project rules from `security/semgrep/rules/ledgerlens.yml`. The measured ruleset SHA-256 is `0066a5714720e221a609c75a92fbdef2c44ed02338da34e04edcde689925f4fd`. All five positive and negative fixture groups passed. DTD and resolver rules catch explicit patterns. The raw SQL rule detects direct interpolation and permits constant and parameterized calls. The React rule covers an explicit HTML sink, and the Python rule covers selected shell-enabled subprocess calls. Data flow, query predicates and transaction safety require separate verification.
- Gitleaks 8.30.1 scans all Git refs and the intended source worktree. Reports redact rule matches. Scanner artifacts, generated credentials and certificate files remain local and ignored.
- Trivy 0.76.2 used vulnerability database schema 2, updated 2026-11-30 at 07:04:32 UTC. It checks resolved dependency manifests, Dockerfile configuration and the two Compose runtime images. NuGet and npm provide separate dependency audits. Package-version matches are reviewed in the [register](SECURITY_FINDINGS.md).
- Trivy generated CycloneDX inventories for source dependencies, the application image and PostgreSQL. Managed frontend npm inventory comes from the source lockfile. The deployed JavaScript is bundled and does not have an npm package installation in the runtime image.
- Pull requests run Semgrep, rule and advisory-gate tests, Gitleaks, NuGet, npm, and the existing PostgreSQL and browser regressions. Scheduled and dispatched checks run Trivy/SBOM and isolated passive ZAP. The image scan matrix checks both PostgreSQL build targets independently. Gates fail on high and critical findings, blocked Semgrep rules, detected secrets, unavailable scans, or passive high ZAP alerts. The Trivy gate requires a package inventory even with zero findings. Workflow syntax is verified with actionlint 1.7.12. Hosted verification is pending.

| Check | Observed result |
|---|---|
| Semgrep | Baseline ran on 89 targets with zero matches and two C# partial-parsing warnings. The current intended tree ran on 95 targets with zero matches and zero parser diagnostics under the strict gate. The two equivalent syntax changes kept the calculation and readiness behavior and let the scanner parse their source. |
| Gitleaks | Zero findings in the eight-commit reachable history and intended worktree. |
| NuGet and npm | Zero known vulnerable packages from the configured package sources. Restore remained locked. |
| Trivy repository and application | Zero dependency advisories from the repository scan. Two low `DS-0026` Dockerfile observations. Application image records were 18 medium and six low, with zero high or critical. |
| Trivy PostgreSQL | Upstream Bookworm had four critical and 141 high scanner records. Patched Bookworm has three critical, 109 high, 209 medium, 201 low and 31 unknown records, and its gate exits 1. Patched Alpine has six medium, four low and one unknown, and the repository and image gate for that candidate exits 0. See the [triage](SECURITY_FINDINGS.md#postgresql-image-advisory-triage) for versions, collation results and the Bookworm MiniZip false positive. |
| SBOM validation | CycloneDX 1.7 JSON Schema validated both sets of inventories. Each set lists 154 source and 115 application components. The Bookworm image lists 164 components and the Alpine candidate lists 59. Component identifiers were unique within each file. [CycloneDX JSON reference](https://cyclonedx.org/docs/1.7/json/) |

## Passive HTTP and deployment evidence

The baseline and first remediated OWASP ZAP 2.17.1 captures each covered 49 exchanges. Seven were anonymous, 15 used the Administrator, and nine used each of Finance Analyst, Reviewer and Auditor. Authentication required a 204 from login, the expected identity, the expected live organization role, and a successful call to a role-specific resource. Logout subsequently returned 401 from the session identity endpoint. Recordings took 36.14 seconds at baseline and 31.01 seconds after remediation. The passive queue took 32 seconds per run. Time-based expiration is covered by the integration test clock.

| Profile | Observed behavior |
|---|---|
| Baseline passive | Five alert types. Missing CSP and anti-clickjacking controls produced two medium alerts. Missing MIME sniffing protection produced one low alert type across five instances. Two informational types identified the modern web app and issued session responses. |
| Remediated passive | The two informational types remained. The three security header alerts cleared. A fresh run with the patched Bookworm build repeated the 49 checks in 41.89 seconds and returned only those informational types. The loopback HTTP fixture uses development cookie names and supplies no HSTS. |
| Expanded authenticated passive | The patched Bookworm build recorded 123 HTTP exchanges in 58.42 seconds. The passive queue drained in 69 seconds. ZAP's exported history matched all 123 exchanges. ZAP reported two informational alert types (10109 and 10112) with one instance each and zero low, medium or high alerts. |
| Direct Kestrel TLS fixture | The baseline returned 200 for the UI on HTTP. The patched UI returned 400 on HTTP and 200 on TLS. Health remained available on the private HTTP listener. The TLS response carried HSTS, CSP, framing and referrer controls, and `nosniff`. Kestrel omitted the server identification header. The antiforgery cookie had the Secure, HttpOnly, SameSite Strict, host prefix and root-path properties. |
| Data Protection | A synthetic direct Kestrel run generated an encrypted XML key in a mode 0700 directory. The .NET regression independently reopened the configured ring and decrypted a fixture after rebuilding the app host. A fresh local Compose image also created a mode 0700 key directory. |

The expanded capture recorded seven anonymous exchanges, 38 using the Administrator, 45 using the Finance Analyst, 13 using the Reviewer and 20 using the Auditor. The recorder verified `Cache-Control: no-store` on every API response and checked attachment disposition, media type and `nosniff` on the original statement and the invoice export. Both downloads returned 200. The capture is capped at 128 exchanges, four requests per second and 1 MiB per request or response body. The network-disabled ZAP container imports the archive with request sending disabled. The recorder omits request bodies and redacts cookies and antiforgery tokens from the archive. Before writing the alert summary, the runner compares the source and exported history by HTTP method, URL and status, preserving repeated exchanges and excluding only temporary site-tree entries with no HTTP response. The workflow publishes the sanitized coverage and alert summaries. The runner retains a local scanner engine log and discards raw HTTP archives during cleanup. [ZAP automation import and export](https://www.zaproxy.org/docs/desktop/addons/import-export/automation/)

| Role | Financial journey and check |
|---|---|
| Administrator | Register a synthetic bank account and publish five effective-dated marketplace rules through the normal draft and publication endpoints. |
| Finance Analyst | Preview and confirm UBL-TR invoices, bank CSV and marketplace CSV. Verify import counts, two automatic allocations and the saved historical marketplace calculation. |
| Reviewer | Post the fixture's independent 60.00 TRY and 40.00 TRY allocation decision with a reason and the current financial revision. |
| Auditor | Verify both ledger postings, reproduce the saved reconciliation, compare the downloaded original to the imported bytes, reconcile the CSV export to the postings, inspect audit events, and check that a marketplace counterfactual preserves the saved calculation. |

The extended passive scope covers these fixed product paths. Reversals, marketplace bank decisions and authorization denial cases are covered by the existing integration and browser journeys. Active vulnerability probing and an independent human assessment remain separate exit evidence.

## Regression and assessment exit

- The existing pre-fix unit and API baseline passed 61 checks. The initial isolated PostgreSQL baseline passed 43 of 44 checks and timed out once in an advisory-lock wait. The final Bookworm and Alpine targets each passed all 109 .NET checks with zero skips. Forty-four checks use real PostgreSQL. Four deployment regressions cover headers and HTTP/TLS scheme handling, the loopback profile and persisted key protection.
- Locked restore, Release build, EF pending-model verification, frontend locked install, lint, type checking, frontend build and clean Compose startup passed. Readiness changed from 200 to 503 with the disposable database stopped, liveness stayed 200, and readiness returned to 200 on restart.
- Each final PostgreSQL target passed all six Playwright 1.65.1 Chromium journeys. They verified imports, reconciliation, review and reversal, historical marketplace replay and counterfactuals, reporting and audited export, and combined proposals. The first marketplace run found an ambiguous test selector after the dashboard introduced a similarly named region. Selectors now target the exact organization combobox. The rerun retained the journey assertions.
- The two advisory-gate regression tests passed. Replaying the final reports through the gate returned 0 for Alpine and 1 for Bookworm. Reports without the expected package inventory return 2.
- The four passive-capture regression tests passed. They cover target and size limits, secret redaction, required headers on financial attachments and detection of omitted HTTP exchanges. Each capture has its own output directory. A capture stopped at its earlier request bound left no published alert summary.
- The final Bookworm image preserved the database's GNU libc 2.36 collation and reopened a populated upstream Bookworm volume as the operating-system user `postgres`. It returned the same details and successful replays for three saved reconciliation runs. A fresh Alpine database initialized as `postgres` with a different sort order. Compose for both targets passed liveness and readiness recovery.
- The focused ASVS matrix records 14 Verified, eight Partially Verified, one Failed, one Not Tested and one Not Applicable. The scope covers 25 control rows.
- The remaining image advisory gate and missing active and independent human verification keep M9 open. See the [finding register](SECURITY_FINDINGS.md) and [ASVS matrix](ASVS_MATRIX.md). No material risk acceptance is recorded.

## Reproduce

Run from the repository root using the pinned tool versions above. Keep unredacted reports under an ignored, owner-only directory. For an uncommitted change, run the Semgrep source scan against a private copy of the intended worktree files to include new source and exclude ignored build output.

```sh
export SEMGREP_SEND_METRICS=off SEMGREP_ENABLE_VERSION_CHECK=0
mkdir -p artifacts/m9
python3 -B -m unittest discover -s tests/security
semgrep --test --config security/semgrep/rules security/semgrep/tests
semgrep scan --oss-only --strict --error --metrics off --config security/semgrep/rules \
  --json --output artifacts/m9/semgrep.json src infrastructure tools tests/smoke tests/security security/zap security/check-advisories.py
gitleaks git --redact=100 --log-opts=--all .
bash security/zap/run.sh
docker build -t ledgerlens-security-image .
docker build --target bookworm -t ledgerlens-security-db infrastructure/postgres
bash security/supply-chain.sh
actionlint
```

To repeat the candidate image gate, build the `alpine-candidate` target and supply its tag as the third argument to `security/supply-chain.sh`. To run it with Compose, set the `services.db.build.target` override to `alpine-candidate` in a new disposable project with new volumes and separate loopback ports. This test path uses a different collation provider. A running or previously populated Bookworm volume belongs with the Bookworm build. Where the rootless build network cannot reach dependency repositories, the temporary build-only override sets both `services.app.build` and `services.db.build` to `network: host` with `entitlements: [network.host]`.

The passive ZAP command prints the new report directory for each run under `artifacts/m9/zap`. Read `coverage.json` for the observed requests and `alerts.json` for the verified import count and finding summary. A failed run can contain coverage from its own recorder without a completed alert summary.

Use the [README verification commands](../README.md#verification) for Gitleaks on the intended worktree, locked restore, frontend lint and build, smoke tests and the complete PostgreSQL and Chromium suites. Use a disposable project and separate local ports. Refer to the [ASVS matrix](ASVS_MATRIX.md) for the selected requirements and the [secure coding guide](SECURE_CODING.md) for owner verification exercises.
