# STRIDE threat model

The test and demonstration boundary is an authorized local LedgerLens instance using synthetic data. Abuse targets include account identity, financial state, imported evidence, audit history, and the build supply chain.

| STRIDE concern | Trust boundary and planned verification |
|---|---|
| Spoofing | At the browser/API boundary, verify session identity, login limits, CSRF protection, logout, and expired-session behavior when M2 introduces Identity. |
| Tampering | At the import/parser and API/database boundaries, check DTO allowlists, scoped writes, XML DTD and external resolution rejection, and transactional failure cases. |
| Repudiation | At financial decisions and audit storage, test actor/decision attribution, required reasons, correlation, and append-only permissions for the application role. Direct DBA and backup access are outside that immutability guarantee. |
| Information disclosure | At organization, browser, and logs boundaries, test object and list isolation, sanitized errors and logging, output encoding, and export safety. |
| Denial of service | At uploads, API, database, and candidate evaluation, verify bounded parsing and computation, timeouts, and rate limits. |
| Elevation of privilege | At membership checks, persistence, and CI, verify role restrictions, tenant constraints, limited runtime/CI privileges, and control of credential access. |

## M2 controls and limits

- Identity password hashes, absolute sessions, per-request stamp validation, logout revocation, and CSRF tokens protect the browser/API boundary. Secure cookies are the deployment default. Login uses an in-process IP window plus Identity account lockout.
- Organization membership and role checks apply to every scoped API operation. List and direct resource queries apply the organization predicate. Composite source and currency keys prevent invalid cross-organization database references.
- The migration role owns database objects. The runtime role has narrow write grants and append-only access to audit and source history. The runtime still controls audit insertion, and database owners or backup operators can modify stored history. Authentication events omit password, email, cookie, and token material.
- Local Compose uses unencrypted Data Protection key storage in a private app volume. Keep the volume private and configure protected key storage for a deployed instance. Direct HTTPS is supported. Forwarded scheme handling requires trusted-proxy deployment configuration.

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

M1 starts dependency auditing and secret scanning, uses loopback bindings, and tests limited health responses. M2 through M8 add security regression tests as each trust boundary is implemented. M9 includes OWASP ZAP baseline and authenticated DAST, controlled manual penetration testing, project-specific Semgrep rules where they add coverage, manual secure code review, and SCA/SBOM. Use the authorized local application with synthetic roles and records.

Record finding classification and severity, affected surface, owner, fix status, the regression check, and remediation verification evidence in project-controlled records. Track a focused [OWASP ASVS 5.0.0](https://asvs.owasp.org/downloads/) control-to-evidence matrix with control ID, scope, test or review artifact, result, and remaining gaps. Scanner results are one source of verification evidence.

## Reporting boundary

PostgreSQL report queries scope every population and evidence join to the organization. The export action requires a Reviewer or Auditor membership, CSRF validation, a bounded query and a successful audit commit. The schema allowlists exported fields. Untrusted text receives spreadsheet formula neutralization separately from validated numeric cells. Responses use `Cache-Control: no-store`, and the organization-scoped React workspace aborts in-flight requests during a tenant change or logout.
