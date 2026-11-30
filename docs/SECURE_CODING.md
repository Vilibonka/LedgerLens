# Secure coding for LedgerLens

## Identity and tenant access

- Put authenticated organization routes under `MapOrganizations` and require the narrowest role with `RequireOrganization`. The React role display helps navigation. The API decides access from live memberships.
- Apply the organization predicate to a direct ID lookup and to each join, projection and export. Use scoped foreign keys so a write cannot link a source from another tenant. Return the existing scoped 404 behavior for resources the caller cannot see.
- Use strict DTOs for privileged requests and derive actor, scope and revision from server-side context and persisted evidence. Keep CSRF validation on all unsafe API verbs. Avoid logging passwords, session cookies, request verification tokens, or full input bodies.

```csharp
var invoice = await db.Invoices.AsNoTracking()
    .SingleOrDefaultAsync(row => row.OrganizationId == organizationId && row.Id == invoiceId, ct);
```

## Imports, outputs and browser

- Accept only supported formats, reserve upload and parser budgets before expensive work, discard supplied paths, and return original source bytes through an authorized attachment response. Keep parser errors about location and format. Preserve raw input separately from normalized data.
- Start XML parsing with `DtdProcessing.Prohibit`, `XmlResolver = null` and input limits. Keep the depth and node checks in `UblInvoiceParser`. Reuse the CSV parser to keep Turkish numbers, UTF-8 validation, and the row and field limits consistent.
- Use ordinary React text expressions for untrusted source descriptions. Keep scripts and styles same-origin. Use `ReportingCsv` for downloads. Quote text cells and neutralize formula prefixes separately from formatting validated numeric cells.

```tsx
<span>{transaction.reference}</span>
```

## Posted money and audit

- Use checked TRY minor units or exact decimals, define the rule's rounding explicitly, and reject out-of-range values. Keep candidate scores and displayed proposals separate from the posting decision.
- Keep authorization and mutable balance checks inside the organization's serialized write transaction. Acquire the existing lock, recheck the observation and revision, preserve idempotency keys, then write the decision, postings and audit events together.
- Append compensating reversals and retain original evidence. Preserve replay and scenario purity. Treat the database role's inability to rewrite history as a control with a privileged-owner boundary.

## Review and self-study

- Trace a new route from its DTO and role check through PostgreSQL privileges, tenant keys, transaction commit and audit. Check the authorized path, denied role, revoked membership, and mismatched tenant using synthetic fixtures.
- For a browser change, inspect the actual response policy and cookie attributes and exercise sign-in, scope changes and logout. For imported text, verify escaped output and safe exported CSV handling.
- For a write change, review rollback, competing operations, duplicate keys and stale evidence. Use real PostgreSQL connections and inspect final balances and audit records.
- Update lockfiles through the relevant package manager, scan direct and transitive dependencies and the image, and review the advisory's affected component and exposure. Keep scanner evidence private until sanitized.
- Reproduce the focused checks in the [assessment](SECURITY_ASSESSMENT.md) and compare one ASVS requirement against the code, tests and its documented limits.

## Project-owner verification

The [Turkish project-owner checklist](M9_OWNER_CHECKLIST.md) provides local setup, exact steps and pass/fail criteria.

Use an isolated local instance, two synthetic organizations and separate Administrator, Finance Analyst, Reviewer and Auditor accounts. Record the commit, date, profile, role and fixture ID for each check. Record the expected and observed result and the outcome. Keep screenshots and response excerpts private and remove emails, cookies, provisioning material, codes and original documents from evidence.

| Check | Expected result and evidence to retain |
|---|---|
| Enroll an authenticator, then verify a new sign-in | The password step keeps financial views behind enrollment or verification. A valid current code completes sign-in. A code that was already accepted or has rolled over keeps a new challenge restricted. Record the screen transitions and status codes with all code values omitted. |
| Sign in with a recovery code and try the same code again | The first use completes sign-in. The second is rejected. Regenerating codes invalidates the previous set. Record outcomes and relevant audit action names with all codes omitted. |
| Replace the authenticator or sign out with another session open | The old session loses protected access. The previous authenticator and recovery codes fail after replacement. Record the order of the events and the two sessions' outcomes. |
| Switch organizations and inspect access with each role | Each role sees only its assigned organization's resources. Only the assigned Reviewer can post a reasoned review decision. Retain a role-by-operation matrix with the permitted and denied outcomes. |
| Review a suggested allocation with the preparer and a separate Reviewer | The preparer is denied. A separate authorized Reviewer can post a valid decision. An amount above the available balance is rejected. Compare balances before and after and record the action and correlation IDs. |
| Inspect the posted decision and a compensating reversal as Auditor | Original evidence and the posting survive the reversal. Balance changes match the compensating entry. Audit links and reason remain available. Record the before and after totals, action names and replay result. |

The project owner deferred the manual assessment and independent third-party assessment to future security assurance. The walkthrough remains available for owner verification. Automated scanning, agent-assisted source review and functional checks have their own evidence in the assessment. [Portfolio scope decision](PLAN.md#m9-portfolio-scope-decision) · [Future security assurance](ROADMAP.md#future-security-assurance) · [Recorded assessment](SECURITY_ASSESSMENT.md)
