# LedgerLens specification

## Product

LedgerLens is a portfolio-grade, open-source financial reconciliation and discrepancy investigation workspace. It reconciles synthetic invoices, bank transactions, marketplace settlements, orders, refunds, commissions, fees, and partial payments. TRY is the initial reconciliation currency. The user interface is English and is designed for keyboard use, responsive layouts, dense financial tables, and light and dark themes.

Analysts need to see why a match was suggested, reviewers need source evidence for decisions, and auditors need to reconstruct what happened. M5 is the first complete invoice-to-bank MVP. M6 delivers historical rule reconstruction, reproducible reconciliation, and counterfactual investigation. All application inputs and demonstration records are synthetic. The project scope is offline reconciliation and investigation, with no live banking, government, or payment processing integration and no certification claim.

## Identity and ingestion

- Authenticate with ASP.NET Core Identity and enforce membership and role checks on the backend. Administrators manage members and publish rules. Finance Analysts import and start runs. Reviewers make financial decisions. Auditors have read-only access to records and audits.
- M2 assigns one operating role per membership, supports multiple memberships per user, and checks each scoped request against the live membership. Bootstrap administrators may manage bank accounts and memberships. Only the operator bootstrap creates administrators. The [authorization matrix](ARCHITECTURE.md#authorization-matrix) defines access to actual M2 routes.
- Use a 30-minute absolute Identity session and server-side logout revocation, login throttling and lockout, and same-origin CSRF protection. Provision accounts through the operator command. Preserve session, membership, and account administration audit events.
- Accept a documented Turkish UBL-TR invoice XML subset and a documented bank statement CSV. Add marketplace settlement CSV in M6. Provide deterministic synthetic datasets and an independent golden dataset.
- Use namespace-aware XML parsing and explicit limits on bytes, rows, and fields. Define Turkish date and decimal handling. Preview records and row-level errors before commit. Preserve original values, source location, parser version, and batch history. Approval is transactional and replaying an import is idempotent.
- Start with UBL 2.1, `TR1.2`, `TEMELFATURA`, and `SATIS`. Read the invoice number, UUID, issue date, optional payment due date, issuer and customer identity, document currency, payable amount, and line IDs and amounts. MVP CSV v1 uses UTF-8 and a semicolon delimiter. Require account key, transaction ID, booking date, amount, currency, and reference. Counterparty key and description are optional. Verify each incoming transaction's account against the importing organization. See the [GİB e-Fatura technical documentation and UBL-TR 1.2.1 package](https://ebelge.gib.gov.tr/efaturamevzuat.html).

The [M3 ingestion contract](INGESTION.md) defines the supported source fields, CSV headers, exact amount parsing, preview lifecycle, and identity semantics.

## Reconciliation and investigations

- Start with deterministic exact-reference and one-to-one/partial allocation. Interpret references within organization, issuer, and source context. Scope bank data by organization and account. Conflicting counterparty evidence and unresolved issuer ambiguity require manual review. Confidence scores are explainable heuristics. Automatic allocation requires an independent evidence policy.
- Add normalized reference, counterparty-supported amount matching, date windows, and reviewed one-to-many and many-to-one allocation. Treat an identical imported record according to its source identity. Flag credible duplicate-payment indications across distinct source transaction IDs for investigation.
- Show each candidate's strategy, sources, allocated and remaining amounts, scored evidence, alternatives, and applicable rules. Use stable ordering and bound candidate enumeration. Route an ambiguous or limited result to review.
- Detect missing, underpaid, overpaid, ambiguous, and unmatched transactions and candidate duplicate payments and invoices. Extend detection for incorrect commissions, unexpected fees, refund differences, incorrect rule versions, and unexplained differences. Show expected and actual values, the signed difference, evidence, possible causes, follow-up steps, and review status. Treat a cause as confirmed only when the evidence supports it.
- Support source inspection, notes, accept/reject, evidence requests and resolve/reopen. Historical rule inspection and report export follow their scheduled milestones. Record review decisions and audit events with reason, actor, time, entity, changes, and relevant run/rule versions.

The [M4 reconciliation contract](MATCHING_ALGORITHMS.md) defines the exact-reference policy, idempotency, snapshot evidence and concurrency semantics.

The [M5 investigation contract](INVESTIGATIONS.md) defines evidence scoring, discrepancy identity, reviewed decisions, allocation reversals, and the snapshot cutoff semantics.

## Historical calculations and reporting

- Store effective-dated commission, fixed fee, percentage, processing fee, refund, and rounding rules. Publish immutable rule sets. Reconstruct historical settlement totals and return component-level calculations. Reject overlapping rules within the same applicable scope and open a discrepancy when a required rule is missing.
- Preserve input snapshots, source references, original amounts, starting balances, selected rule versions, configuration, and algorithm versions. Replay a run against those inputs even after new rules are published. Reconstruct invoice, positive bank credit and marketplace payout evidence from business-effective dates and recorded-time cutoffs.
- Support hypothetical commission rates, omitted refunds or settlements, unexpected fees, and alternative allocations as explicit scenarios. Compute and display the impact without creating source facts or writing real allocations. Identify evidence needed to resolve the original case.
- M6 uses the [synthetic marketplace contract](TEMPORAL_FINANCIAL_RULES.md) and [versioned input format](INGESTION.md#synthetic-marketplace-csv-v1). Its bank decision consumes the same protected credit capacity as invoice reconciliation. Cash debits use their own confirmation evidence.
- Derive invoice totals, received and reconciled funds, unmatched and outstanding balances, discrepancy counts and age, run history, and import statistics from persisted records. Define cohorts and calculations. The reconciliation rate is confirmed net allocation divided by eligible incoming funds in the selected bank booking period. Show no rate when the denominator is zero.

## Verification

Test rounding, date boundaries, missing/overlapping rules, partial allocations, idempotent imports, duplicates, ambiguous matches, reversals, determinism, review transitions, concurrent writes, organization isolation, and historical replay. Measure precision, recall, false positives, unresolved rate, time, memory, and import throughput against known labels. Implement security controls progressively and follow the [threat model](THREAT_MODEL.md) and [milestone plan](PLAN.md).
