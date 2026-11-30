# Architecture

## Runtime and project boundaries

LedgerLens uses one ASP.NET Core application and one PostgreSQL instance. Vite proxies API and health requests to ASP.NET Core in development. In Compose, the API serves the built React application on the same origin. Both published services bind to loopback. The application runs as a non-root user.

| Boundary | Responsibility |
|---|---|
| `src/backend/LedgerLens.Domain` | Exact-reference and bounded subset-sum matching, checked TRY arithmetic, and the temporal settlement engine. |
| `src/backend/LedgerLens.Infrastructure` | EF Core and Npgsql, Identity storage, ingestion, financial queries and writes, reporting, readiness, and migrations. |
| `src/backend/LedgerLens.Api` | Session and organization API, request authorization, audit writes, health, OpenAPI, and operator commands. |
| `src/web` | Sign-in, themed organization workspace, dashboard, paginated reports and existing financial and governance views. |
| `tests` | API contract tests, PostgreSQL integration tests, and Compose smoke checks. |

`GET /health/live` checks API responsiveness. `GET /health/ready` issues `SELECT 1` using the configured PostgreSQL connection. The one-shot Compose migrator must succeed before the application starts. Development OpenAPI is available at `/openapi/v1.json`.

```mermaid
flowchart LR
    subgraph Client["Untrusted client boundary"]
        Browser["React browser · uploads, reports, MFA"]
    end
    subgraph App["Non-root ASP.NET Core · same origin"]
        Identity["Identity · TOTP · CSRF"]
        Policy["Live organization and role check"]
        Modules["Imports · reconciliation · investigations · marketplace · reporting"]
        Domain["Domain · deterministic matching and settlement"]
        Storage["Infrastructure · parsers, EF Core and Npgsql"]
        Policy --> Modules
        Modules --> Domain
        Modules --> Storage
        Identity --> Storage
    end
    Browser -->|"HTTPS by default · explicit loopback HTTP in Compose"| Identity
    Browser -->|"Authorized organization route"| Policy
    Storage -->|"Restricted runtime role"| DB[("PostgreSQL · financial and identity history")]
    Bootstrap["Operator command · password on stdin"] --> Identity
    Migrate["One-shot migrator · schema authority"] --> DB
```

## Session and organization scope

ASP.NET Core Identity handles password hashing, lockout, and sign-in. Sessions expire after an absolute 30 minutes. Protected requests validate the user's security stamp. Logout changes that stamp and clears the cookie, revoking all issued sessions for the account. Cookie and CSRF credentials are confined to same-origin requests. The session cookie is HttpOnly and SameSite Lax. The antiforgery cookie is HttpOnly and SameSite Strict. The frontend and API require HTTPS by default, with internal health probes and explicit loopback development handling. Browser responses carry CSP, framing, referrer and MIME-sniffing policies. See [TLS and Data Protection configuration](../SECURITY.md#deployment-settings).

Obtain a request token from `GET /api/v1/auth/csrf` and send it in `X-CSRF-TOKEN` for unsafe API methods. Refresh the token after the session identity changes. Login allows ten attempts per minute per observed IP per app process. Identity locks an account for fifteen minutes after five failed password checks. Failed and locked accounts receive the same generic authentication response. Operator commands create accounts and bootstrap the only administrator of a new organization using a password supplied on stdin. Account and organization creation, membership changes, and their audit records use transactions.

The password endpoint creates a pending challenge in a separate five-minute cookie. A matching account, challenge nonce and security stamp are required to verify TOTP or redeem a recovery code. An unenrolled account receives only the enrollment workflow. Only completion issues the application cookie with an MFA claim. Identity lockout counts password and factor failures. The factor endpoints also limit requests to 30 per observed IP per minute. PostgreSQL serializes MFA changes on the account row and persists TOTP step consumption, recovery redemption, challenge consumption, credential changes and audit events atomically. Only the current 30-second server UTC step is valid. See [authenticator and recovery](../SECURITY.md#authenticator-and-recovery).

### Authorization matrix

| Operation | Administrator | Finance Analyst | Reviewer | Auditor |
|---|---|---|---|---|
| List own memberships and select an organization | Yes | Yes | Yes | Yes |
| Read bank account registry | Yes | Yes | Yes | Yes |
| Register a bank account | Yes |  |  |  |
| Read members and assign or revoke operating roles | Yes |  |  |  |
| Read invoices, bank transactions, import history, and source originals |  | Yes | Yes | Yes |
| Read dashboard and reports |  | Yes | Yes | Yes |
| Export financial CSV |  |  | Yes | Yes |
| Upload and confirm owned import previews |  | Yes |  |  |
| Start reconciliation |  | Yes |  |  |
| Read and reproduce saved reconciliation runs |  | Yes | Yes | Yes |
| Read investigations, candidates, source balances and decisions |  | Yes | Yes | Yes |
| Request evidence or open an automatic allocation review |  | Yes | Evidence request |  |
| Confirm or reject candidates, post or reverse allocations, resolve or reopen cases |  |  | Yes |  |
| Read organization audit activity |  |  |  | Yes |
| Read financial rule history | Yes | Yes | Yes | Yes |
| Draft and publish financial rules | Yes |  |  |  |
| Calculate marketplace settlements |  | Yes |  |  |
| Read marketplace records, historical balances, replay and evaluate read-only scenarios |  | Yes | Yes | Yes |
| Post a reviewed marketplace bank or refund decision |  |  | Yes |  |

Roles have one value per organization and are looked up on every scoped request. HTTP routes cannot assign or remove the bootstrap administrator. Routes return 401 for unauthenticated access, 403 for a known organization with insufficient permissions, and 404 for missing membership or a missing resource within the authorized scope. Source record and audit queries include the organization predicate. Organization selection changes the client view and sends the chosen organization in the route. PostgreSQL grants and composite foreign keys protect database relationships. Tenant read isolation is enforced by the application.

## Database relationships and deployment

Identity uses the standard user, claim, login, and token tables. Organizations have unique slugs. Memberships are keyed by organization and user with a four-role constraint. Bank account keys are unique within organization and source. Import batch hashes are unique within organization and source. Invoices link to their batch by organization and source. They are unique by scoped issuer/reference and by organization/UUID. Invoice lines link by organization, invoice, and currency. Bank transactions link to both their batch and their bank account by organization and source. Their account link also includes currency, and the transaction identity is unique within the account and organization.

Amounts use signed PostgreSQL `bigint` minor units. Check constraints require TRY, positive invoice totals, nonnegative line amounts, and nonzero bank transactions. Source monetary strings, record locations, hashes, and parser versions preserve provenance. The migration grants the runtime login SELECT and INSERT on source and audit tables. It cannot rewrite or delete these histories or own or create schema objects. Identity credentials and memberships have separately scoped write permissions. Migration history and database ownership remain with the migrator. The container bootstrap superuser provisions those roles.

Audit records contain action, timestamp, actor, organization, resource, correlation, and optional membership role deltas. Login failures have no actor or organization. Successful login and logout have an authenticated actor with no organization. Organization activity is visible only to its Auditor. The database role can append audit events. Database owners, backups, and administrators remain outside the append-only guarantee. M5 audit events point to immutable review decisions.

```mermaid
erDiagram
    ORGANIZATION ||--o{ MEMBERSHIP : scopes
    IDENTITY_USER ||--o{ MEMBERSHIP : has
    IDENTITY_USER ||--o{ IDENTITY_TOKEN : holds
    ORGANIZATION ||--o{ BANK_ACCOUNT : registers
    ORGANIZATION ||--o{ IMPORT_BATCH : retains
    IMPORT_BATCH ||--o{ INVOICE : supports
    IMPORT_BATCH ||--o{ BANK_TRANSACTION : supports
    BANK_ACCOUNT ||--o{ BANK_TRANSACTION : scopes
    BANK_ACCOUNT ||--o{ RECONCILIATION_RUN : captures
    RECONCILIATION_RUN ||--o{ ALLOCATION : records
    INVOICE ||--o{ ALLOCATION : credits
    BANK_TRANSACTION ||--o{ ALLOCATION : funds
    ORGANIZATION ||--o{ RULE_VERSION : publishes
    ORGANIZATION ||--o{ MARKETPLACE_CALCULATION : saves
    ORGANIZATION ||--o{ AUDIT_EVENT : scopes
```

The diagram shows selected logical relationships. Financial constraints use composite organization, source, account and currency keys where applicable. Captured rule versions are embedded in marketplace calculation evidence.

## Financial ingestion and review

M3 extends the source model with private preview and immutable original-file tables. Confirmation reuses the organization transaction lock for membership revalidation and import serialization. See [ingestion](INGESTION.md) for identity and retention. M4 persists bounded capture and result evidence, append-only allocations, and protected invoice balances. Imports and reconciliation share the organization lock and finance revision. See [matching algorithms](MATCHING_ALGORITHMS.md) for execution, concurrency and reproduction. M5 adds protected payment balances, compensating ledger entries, and versioned case observations and decisions. See [investigations](INVESTIGATIONS.md) for scope, transitions and separation of duties. M6 adds effective-dated rules, immutable settlement calculations, temporal balance queries and read-only scenarios. Its reviewed deposits consume the existing protected payment balance. See [marketplace and temporal rules](TEMPORAL_FINANCIAL_RULES.md). See [financial invariants](FINANCIAL_INVARIANTS.md) for the approved balance and reproducibility contracts.

```mermaid
flowchart TD
    Upload["Analyst uploads bounded UBL-TR XML or CSV"] --> Preview["Parse and validate · hash file · classify rows"]
    Preview --> Confirm{"Owned preview confirmed?"}
    Confirm -->|"Yes"| Sources["Revalidate under organization lock · persist sources, provenance and audit"]
    Confirm -->|"Rejected or expired"| Halt["No source posting"]
    Sources --> Capture["Capture sources, opening balances and revision"]
    Capture --> Exact["Deterministic exact-reference pass"]
    Exact --> Supported["Supported full and partial automatic allocations"]
    Exact --> Pending["Remaining funds and discrepancies"]
    Pending --> Candidates["Single and bounded grouped proposals · retain rationale"]
    Candidates --> Review["Reviewer examines sources and records reason"]
    Supported --> Financial["Transactional financial writer"]
    Review --> Financial
    Financial --> History["Ledger, balances and append-only audit"]
    History --> Auditor["Auditor inspects source, decision and replay"]
```

### Financial writes under concurrency

```mermaid
sequenceDiagram
    participant Api as API writer
    participant DB as PostgreSQL
    participant Engine as Domain engine
    Api->>DB: Capture inputs and revision in repeatable read
    DB-->>Api: Stable snapshot
    Api->>Engine: Calculate proposed outcome
    Api->>DB: Start write transaction and lock organization
    Api->>DB: Recheck role, idempotency key, revision and live capacity
    alt New request with valid current evidence
        Api->>DB: Commit result, applicable postings, balance updates and audit
    else Identical recorded request
        DB-->>Api: Return recorded result
    else Stale snapshot or conflicting write
        Api->>DB: Roll back and return conflict
    end
```

Reviewer actions recheck eligible source balances under the same organization lock before committing. Reversals append compensating entries and referenced allocations bound the amount. Marketplace bank decisions share the protected payment capacity with invoice reconciliation.

### Temporal rules, replay and counterfactuals

```mermaid
flowchart TD
    Capt["Capture settlement scope and two cutoffs"] --> Inputs["Visible source records and effective rule catalogue"]
    Inputs --> Select["Select published version by event date and recorded cutoff"]
    Select --> Engine["Evaluate expected components with decimal rates and explicit rounding"]
    Engine --> Saved[("Immutable input, result, engine version and SHA-256")]
    Saved --> Replay["Replay stored input with recorded policy"]
    Replay --> Verify["Compare calculated hash with saved result"]
    Saved --> Scenario["Apply proposed rate, rule or refund to a working copy"]
    Scenario --> Output["Return hypothetical components and difference"]
```

The recorded cutoff limits which facts and publications can be seen. The business cutoff limits which financial events are in scope. Missing or contradictory evidence can leave an outcome unresolved. Historical captures and scenarios do not post a new bank allocation. [Temporal contract](TEMPORAL_FINANCIAL_RULES.md) · [Financial invariants](FINANCIAL_INVARIANTS.md)

## Operational reporting

The organization-scoped reporting endpoints read protected balance projections and retained evidence using composable EF Core and parameterized PostgreSQL queries. The database aggregates totals and returns at most 100 report rows. Overview and report queries read a repeatable-read snapshot and share a bounded concurrency policy. The export endpoint locks the caller's membership row in shared mode through capture and the audit append. It returns the file after the audit transaction commits.

The React shell centralizes navigation and theme selection. The organization-scoped view subtree remounts on tenant changes and unmounts on logout. M7 queries tag responses by request path and abort in-flight requests on unmount. The stored theme preference contains only the selected appearance. Page headers, badges, pagination, scrollable tables and state messages share tokens in `src/web/src/index.css`. Native controls, textual statuses and the exact chart alternative support keyboard and assistive technology use. The browser exercises contrast, focus and reflow against selected [WCAG 2.2](https://www.w3.org/TR/WCAG22/) criteria.

## Combined payment evidence

The domain search reads the captured invoice snapshot and exact-reference outcome before the run opens its write transaction. The application appends its versioned result to the existing investigation evidence JSON. Historical observations allow the optional field to be absent. The candidate flag includes cases with visible combinations in Matching Review filters. This uses the existing schema and leaves financial posting with the existing reconciliation and review writers. [Investigation workflow](INVESTIGATIONS.md#candidates)
