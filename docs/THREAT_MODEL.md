# STRIDE threat model

The test and demonstration boundary is an authorized local LedgerLens instance using synthetic data. Abuse targets include account identity, financial state, imported evidence, audit history, and the build supply chain.

| STRIDE and protected asset | Scenario and boundary | Mitigation and evidence | Remaining risk or disposition |
|---|---|---|---|
| Spoofing, session and request identity | A browser request attempts to use a former session or act without the user's consent. Browser → API → Identity. | Mandatory TOTP or one-time recovery after the password step, transactional consumption of each accepted TOTP step, a separate pending cookie, SameSite and HttpOnly, absolute expiration, per-request stamp validation, logout revocation and antiforgery for unsafe methods. `MultiFactorIntegrationTests`, `SessionIntegrationTests` and `DeploymentSecurityTests`. | Rate limits are per process. TOTP is susceptible to phishing and depends on synchronized clocks. First enrollment relies on the existing password. [Authentication settings](../SECURITY.md#authenticator-and-recovery) |
| Tampering, original evidence | Untrusted XML/CSV crosses the parser boundary or a preview is reused by another identity. Upload → staging → PostgreSQL. | Byte, parsing and preview limits, resolver disabled, strict identity and ownership, transactional import, retained source hashes. `ImportParserTests`, `ImportIntegrationTests`. | The storage lifecycle needs an operating capacity and retention policy. Original downloads remain untrusted files. |
| Tampering, financial state and history | Concurrent or stale actions double-allocate money, overwrite historical rules or mutate a scenario. API → organization lock → finance engine and PostgreSQL. | Exact TRY minor units and protected shared bank capacity. Writes require a lock, revision and action key. Published versions and replay evidence are immutable. `ReconciliationIntegrationTests`, `InvestigationIntegrationTests`, `MarketplaceIntegrationTests`. | Database owner access can alter history. Saved replay is bounded by captured inputs and evidence. |
| Repudiation, review and audit | A decision is denied by its actor or financial state commits without its audit record. Reviewer → transaction → audit store. | Actor attribution, reason, correlation, append-only runtime privileges, atomic decision and audit writes. `FinancialPersistenceTests`, `InvestigationIntegrationTests`. | A compromised runtime can append misleading events. Database owners and backup operators remain privileged. |
| Information disclosure, tenant data and browser context | A user guesses a resource identifier or data leaks through browser embedding, caching, raw exports or logs. Organization → API → browser/download. | Scoped predicates and permissions, no-store API responses, hardened browser response headers, attachment originals and neutralized generated CSV. `OrganizationIntegrationTests`, `ReportingIntegrationTests`, `DeploymentSecurityTests`. | The database enforces tenant relationships. Read isolation relies on application predicates. Raw original CSV can contain spreadsheet formulas. |
| Denial of service, API and finance engine | Untrusted records expand import, search, replay or reporting work. Parser/engine → DB. | Bounded requests, parser limits, candidate and search-state ceilings, deadlines and concurrency policies. `ImportParserTests`, `SubsetMatchingTests`, `ReconciliationIntegrationTests` and the [M8 benchmark](BENCHMARKS.md). | These results cover bounded synthetic workloads. Long-lived storage growth and multi-instance behavior require operations evidence. |
| Elevation of privilege, role and database boundaries | A user elevates membership, reviews their own activity or bypasses financial approval. Organization → live role → database. | Server-side roles and live revalidation, self-approval restrictions, separate runtime and migrations identities and scoped foreign keys. `OrganizationIntegrationTests`, `FinancialPersistenceTests`, `InvestigationIntegrationTests`. | Administrator assignment is organization-local. Direct operator and migrator access remain privileged. |
| Tampering and elevation, container and supply chain | An altered build input, dependency or image reaches runtime, or untrusted code obtains CI credentials. Registry and PR → CI → runtime image. | Locked restores, non-root application identity, read-only checkout credentials, pinned actions, dependency and secret gates, Trivy inventory and SBOMs. [Assessment and finding register](SECURITY_ASSESSMENT.md). | Review upstream image advisories and gate results before release. Hosted execution is pending. |

## M2 controls and limits

- Identity password hashes, absolute sessions, per-request stamp validation, logout revocation, and CSRF tokens protect the browser/API boundary. Secure cookies are the deployment default. Login uses an in-process IP window plus Identity account lockout.
- Organization membership and role checks apply to every scoped API operation. List and direct resource queries apply the organization predicate. Composite source and currency keys prevent invalid cross-organization database references.
- The migration role owns database objects. The runtime role has narrow write grants and append-only access to audit and source history. The runtime still controls audit insertion, and database owners or backup operators can modify stored history. Authentication events omit password, email, cookie, and token material.
- Local Compose persists Data Protection keys in a private app directory. New image directories use owner-only permissions. The deployed profile can protect newly issued keys using a mounted RSA certificate. See [deployment settings](../SECURITY.md#deployment-settings).

## M3 ingestion controls

- The upload route applies membership and CSRF checks before parsing. Context, size, concurrency, row, field, nesting, and preview quotas bound processing. Uploaded paths are discarded.
- Namespace-aware XML parsing prohibits DTDs and external resolution. CSV decoding rejects invalid UTF-8. Parser errors omit raw field values and exceptions.
- Confirmation revalidates membership and record identities inside a serialized PostgreSQL transaction. Source evidence and audit entries commit atomically. Preview ownership applies to lookup and confirmation.
- Confirmed originals are private attachment downloads, and expired previews are cleaned up. Raw CSV evidence can contain untrusted text and should be inspected as data. See [ingestion](INGESTION.md).

## M4 reconciliation controls

- The write route checks Finance Analyst membership, CSRF, the tenant's account and a strict request shape. It rechecks live membership after acquiring the organization lock. The endpoint applies a concurrency limit, and input and candidate limits bound resource use.
- Reconciliation uses exact snapshot and balance evidence. Stale inputs are rejected, and PostgreSQL constraints prevent out-of-scope or repeated postings. A protected balance trigger enforces the aggregate cap.
- Run history, evidence and allocations are append-only to the runtime. The read-only reproduction endpoint recomputes from saved evidence. Audit rows identify the actor, organization, correlation and saved run. See [matching algorithms](MATCHING_ALGORITHMS.md).

## M5 investigation controls

- The case, evidence and original-file routes enforce organization membership and financial read roles. Decision routes recheck live roles under the organization lock, reject self-review and require CSRF and an explicit reason. Server request models reject unknown properties, changed observations and out-of-scope sources.
- The runtime role can append observations, decisions, allocation and reversal entries. It can update only the case projection columns. Protected balance triggers verify bank credit, source links and both aggregate caps, and reverse no more than the original allocation. A posted, reversed or contested payment remains subject to reviewed eligibility.
- Observations, decisions and the original automatic results remain available for audit. Pending locks and stale decisions return a conflict. A deferred persistence failure rolls back the ledger, balances, audit and revision. [Investigation workflow](INVESTIGATIONS.md)

## M6 marketplace controls

The marketplace parser shares import size, record count, CSRF and preview ownership controls. Scoped identities, registered accounts, cumulative refund caps and atomic confirmation prevent conflicting source records from posting. Published terms are append-only. PostgreSQL rejects overlapping intervals and protects the effective projection. Review decisions require an authorized Reviewer, independent evidence, a reason, a current revision and a unique action key. Deposits use the shared protected invoice-reconciliation payment capacity. Replay and counterfactual requests are bounded and read-only. See [marketplace authorization and verification](TEMPORAL_FINANCIAL_RULES.md).

## M8 combined payment controls

- Imported amounts can force many equivalent subsets or repeated near-misses. The existing reconciliation limiter admits eight concurrent requests per process with zero queued requests. The production scope bounds apply before matching. Indexed evidence filtering, a 24-invoice pool, depth four, per-credit and shared state budgets, and bounded returned alternatives limit CPU and retained data. Cancellation and a five-second operational deadline cover investigation evaluation. Timeout responses omit private workload details and commit no data. Limit evidence is visible to scoped financial readers. [Search limits](MATCHING_ALGORITHMS.md#limits-and-fallback)
- A UUID or amount from a proposal grants no posting authority. A reviewer submits a reasoned allocation using the same authenticated, CSRF-protected and organization-scoped action. The server rechecks separation of duties, the retained observation, revision, current source scope and live bank and invoice capacity. The database serializes competing writes and records the result with its audit event.

## Evidence and milestones

M1 starts dependency auditing and secret scanning, uses loopback bindings, and tests limited health responses. M2 through M8 add security regression tests as each trust boundary is implemented. M9 records authenticated passive ZAP, agent-assisted functional checks and source review, project-specific Semgrep rules, and SCA and SBOM evidence for the authorized local application with synthetic roles and records. Active DAST, owner-led manual assessment and independent assessment are deferred. [Portfolio scope decision](PLAN.md#m9-portfolio-scope-decision)

The [M9 assessment](SECURITY_ASSESSMENT.md) records the executed scope and reproduction commands. The [finding register](SECURITY_FINDINGS.md) tracks dispositions and verification. The [ASVS matrix](ASVS_MATRIX.md) links the selected controls to evidence.

## Reporting boundary

PostgreSQL report queries scope every population and evidence join to the organization. The export action requires a Reviewer or Auditor membership, CSRF validation, a bounded query and a successful audit commit. The schema allowlists exported fields. Untrusted text receives spreadsheet formula neutralization separately from validated numeric cells. Responses use `Cache-Control: no-store`, and the organization-scoped React workspace aborts in-flight requests during a tenant change or logout.
