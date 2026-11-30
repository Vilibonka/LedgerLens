# LedgerLens portfolio

## Project summary · English

LedgerLens is a synthetic-data fintech project for reconciling TRY invoices, bank credits and marketplace settlements. It retains the sources and reasons behind each financial decision, replays calculations using historical rules and lets a reviewer compare hypothetical scenarios without changing recorded balances. It combines back-end financial controls, a role-aware React workspace and scoped security evidence. This is a personal portfolio project developed with AI assistance. The verification record distinguishes automated checks, agent-assisted review and deferred human assurance.

## Proje özeti · Türkçe

LedgerLens, sentetik TRY verileriyle faturaları, banka tahsilatlarını ve pazaryeri ödemelerini karşılaştıran bir fintech portföy projesidir. Finansal kararların kaynak belgelerini ve gerekçelerini saklar, geçmiş hesaplamaları yürürlükteki kurallarla yeniden üretir ve kayıtlı bakiyeleri değiştirmeden alternatif senaryoları karşılaştırır. Proje, finansal veri bütünlüğünü, rol bazlı React arayüzünü ve kapsamı belgelenmiş güvenlik doğrulamasını bir araya getirir. Geliştirme yapay zekâ desteğiyle yürütüldü.

## English CV entry

**LedgerLens · Financial reconciliation and investigation · Personal portfolio project**

ASP.NET Core 10, C#, PostgreSQL, EF Core, React, TypeScript, Docker Compose, xUnit, Playwright

- Built auditable invoice-to-bank reconciliation with idempotent imports, exact TRY arithmetic, reviewer-approved allocations and PostgreSQL capacity checks.
- Implemented versioned marketplace rules, SHA-256 historical replay and read-only counterfactuals to explain payout discrepancies.
- Evaluated bounded subset-sum proposals on 100 independent batches totaling 100,000 synthetic records. Candidate recall rose from 66.67% to 100%, precision fell from 75.00% to 58.06%, and zero incorrect automatic allocations were observed.
- Verified tenant and role boundaries, mandatory TOTP with replay prevention, salted recovery-code storage and audited CSV exports with PostgreSQL and Chromium regressions.

## Türkçe CV kaydı

**LedgerLens · Finansal mutabakat ve fark inceleme · Kişisel portföy projesi**

ASP.NET Core 10, C#, PostgreSQL, EF Core, React, TypeScript, Docker Compose, xUnit, Playwright

- İdempotent içe aktarma, kuruş cinsinden kesin hesaplama, incelemeci onayı ve PostgreSQL bakiye kontrolleriyle denetlenebilir fatura-banka mutabakatı geliştirdim.
- Pazaryeri ödeme farklarını açıklamak için sürümlü finansal kurallar, SHA-256 ile geçmiş hesaplama doğrulaması ve salt okunur karşıolgusal senaryolar uyguladım.
- Sınırlandırılmış subset-sum önerilerini toplam 100.000 sentetik kayıttan oluşan 100 bağımsız grupta değerlendirdim. Aday recall değeri %66,67’den %100’e çıktı, precision %75,00’ten %58,06’ya düştü ve hatalı otomatik tahsis gözlenmedi.
- Organizasyon ve rol sınırlarını, tekrar kullanımı önleyen zorunlu TOTP’yi, salt ile hash’lenen kurtarma kodlarını ve denetim kaydı üreten CSV dışa aktarımını PostgreSQL ve Chromium testleriyle doğruladım.

## Role-specific variants

### Backend Software Engineer

- Built an ASP.NET Core modular monolith with a deterministic domain engine, PostgreSQL transaction boundaries and an EF Core persistence layer.
- Made import and reconciliation retries idempotent. Serialized organization-scoped financial writes and revalidated balances before committing postings and audit events.
- Tested concurrent writes, stale revisions, transaction rollback and tenant isolation against PostgreSQL.

### Fintech Software Engineer

- Modeled exact TRY balances and compensating reversals so allocations conserve money on the invoice and bank sides.
- Reconstructed marketplace payouts from source events and published temporal rules. Persisted replay evidence and isolated hypothetical fee or refund changes from ledger writes.
- Measured how bounded group proposals increased candidate recall while reducing precision and increasing compute and review costs.

### Application Security Engineer

- Documented STRIDE threats and mapped selected OWASP ASVS controls to evidence. Results were 18 verified, eight partially verified, one not tested and one not applicable.
- Implemented mandatory TOTP, transactional replay prevention, salted recovery hashes, live membership checks and Analyst/Reviewer separation.
- Used AI-assisted source review, five custom Semgrep rules, authenticated passive ZAP, Trivy, Gitleaks and CycloneDX. Verified selected remediations with automated regressions. Independent assurance and active DAST remain deferred.

## LinkedIn project description

I built LedgerLens as a personal fintech portfolio project to explore a question behind payment reconciliation. Can a reviewer explain why the system applied a payment and reproduce the result later?

The application reconciles synthetic TRY invoices and bank records, shows the source evidence behind unmatched payments and reconstructs marketplace settlements using the rule versions available at the time. I used integer kuruş, PostgreSQL transaction locks and separate Analyst, Reviewer and Auditor permissions to protect the ledger. Historical replay checks a saved result hash, and a counterfactual can evaluate an alternative commission without changing a saved result or balance.

On a labelled synthetic evaluation of 100 independent engine batches totaling 100,000 records, adding bounded grouped proposals raised candidate recall from 66.67% to 100% and F1 from 70.59% to 73.47%. Precision fell from 75.00% to 58.06%, so reviewers saw more alternatives. Execution time and allocated memory increased. The evaluation observed zero incorrect automatic allocations or financial invariant violations.

The project includes reproducible browser journeys and a documented security assessment with scoped ASVS evidence. Development used AI assistance. Authenticated active DAST, owner-led manual testing, independent assurance and production verification remain deferred.

## Technical interview preparation

**Why a modular monolith?** The API owns session, role and transaction boundaries, the domain handles deterministic financial decisions, and infrastructure owns parsers, EF Core, PostgreSQL queries and persistence. A same-origin web build and one database simplify local operation and make a financial posting, its balance changes and its audit entry one transaction.

**How does the ledger represent and conserve money?** TRY values convert to signed 64-bit kuruş with explicit validation. Rules multiply a minor-unit basis with decimal rates and round each component according to its version. Allocations consume capacity on both sides. Reversals append compensating entries, and live capacity checks prevent overspending or reversing more than was posted. The database and domain reject invalid ranges and overflow. [Financial invariants](FINANCIAL_INVARIANTS.md)

**How do reconciliation and retries stay deterministic?** The engine uses stable source order, validated reference and counterparty evidence, versioned inputs and opening balances. Requests have scoped idempotency keys and intent checks. Imports compare file hashes and stable source identities. A write transaction rechecks current membership, revision and balances before committing. [Matching model](MATCHING_ALGORITHMS.md) · [Ingestion](INGESTION.md)

**What is the grouped matching search, and what happens at a limit?** The search examines two-to-four invoice exact covers using post-run outstanding balances, one issuer and eligible payer and reference evidence. Combinatorial growth is bounded by 24 candidates, 4,096 extensions per credit, 100,000 per run and five returned alternatives. The engine records deterministic limit outcomes as evidence. A five-second operational timeout aborts the run without financial writes. Reviewers determine what can post. [Search contract](MATCHING_ALGORITHMS.md#m8-combined-payment-proposals)

**How should I interpret precision and recall?** The unit is a residual credit's complete invoice group and exact amounts. Extra plausible alternatives can count as false positives against the independent labels. Recall measures whether the labelled group appeared. F1 improved by 2.88 percentage points while precision fell by 16.94 points. Automatic postings stayed identical. The 100,000 records span 100 independent engine batches. [Benchmark evaluation](BENCHMARKS.md)

**What prevents two concurrent requests from consuming the same funds?** A repeatable-read snapshot supports evaluation. The writer then acquires an organization-scoped advisory transaction lock, checks current role and intent, locks the financial revision and checks the live capacities. The allocation, balance update, decision and audit commit together. PostgreSQL tests exercise stale captures, racing writers and forced audit failure. [Concurrency design](ARCHITECTURE.md#financial-writes-under-concurrency)

**Where are the tenant boundaries enforced?** Protected routes check current membership and role against the organization in the URL. Queries filter that scope. Composite foreign keys prevent cross-organization, source, account and currency links for financial rows. PostgreSQL privileges constrain the runtime role. Administrators manage members and publish rules. Analysts import and investigate. Reviewers approve reasoned financial decisions. Auditors read the history and can export scoped reports. [Authorization matrix](ARCHITECTURE.md#authorization-matrix)

**How do MFA and account recovery handle replay?** Password success starts a short account-bound challenge. A full session follows TOTP enrollment or factor verification. TOTP accepts the current 30-second UTC step. The database serializes account updates and records the last step, so concurrent reuse fails. Recovery codes use separate salted Identity password hashes and are consumed once. A credential change revokes other sessions. TOTP is susceptible to phishing. [Authenticator policy](../SECURITY.md#authenticator-and-recovery)

**What did the security tools establish?** Semgrep checks known source patterns with five locally tested rules. ZAP passively analyzed 139 recorded authenticated and anonymous exchanges. Trivy inventoried dependencies and runtime images and applied an advisory gate. Gitleaks checked history and files, and CycloneDX preserved the dependency inventory. Regression tests verified selected fixes including cookie and key-ring settings, export safety and MFA replay handling. Active DAST, owner-led manual tests and independent assurance remain deferred. [Security assessment](SECURITY_ASSESSMENT.md) · [Findings](SECURITY_FINDINGS.md)

**How do historical rules, replay and counterfactuals interact?** Business dates select which events and rules apply. The recorded cutoff determines which facts and published versions were known. A saved snapshot retains inputs, decisions and rules under a recorded engine policy. Replay recomputes and compares the fingerprint. Counterfactuals apply hypothetical changes to captured inputs and return derived values without updating the snapshot or financial tables. [Temporal rules](TEMPORAL_FINANCIAL_RULES.md)

**Why use logical PostgreSQL migration between Bookworm and Alpine?** The images differ in libc and collation. The restore uses a separate target volume, rebuilds indexes under the target rules and verifies all table fingerprints, schema privileges, MFA state and replay. Bookworm remains available for rollback with its original volume. Writes on the target require reconciliation before any rollback to the old source. Older backups can contain unhashed recovery codes. [Migration and rollback](POSTGRESQL_MIGRATION.md)
