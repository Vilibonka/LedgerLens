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

### Combined payment proposals

An invoice reconciliation run can propose covering the remaining balance of a bank credit with two to four open invoices. The bank payer must match each invoice buyer. The invoices must share an issuer and fall within the 30 days ending on the booking date. A supplied reference must uniquely identify an eligible invoice in the combination. The run uses TRY balances after automatic postings and considers prior ledger activity, rejected import conflicts and duplicate-looking credits.

Matching Review includes cases with a combined proposal. The investigation shows the captured source records, each amount, proposed total, remaining bank balance, supporting and missing evidence, alternatives and any search limitation. An independent Reviewer can use a proposal to populate a reasoned allocation through the existing review workflow. The authorized decision validates the current case, financial revision and balances. See [search policy and bounds](MATCHING_ALGORITHMS.md#m8-combined-payment-proposals).

## Historical calculations and reporting

- Store effective-dated commission, fixed fee, percentage, processing fee, refund, and rounding rules. Publish immutable rule sets. Reconstruct historical settlement totals and return component-level calculations. Reject overlapping rules within the same applicable scope and open a discrepancy when a required rule is missing.
- Preserve input snapshots, source references, original amounts, starting balances, selected rule versions, configuration, and algorithm versions. Replay a run against those inputs even after new rules are published. Reconstruct invoice, positive bank credit and marketplace payout evidence from business-effective dates and recorded-time cutoffs.
- Support hypothetical commission rates, omitted refunds or settlements, unexpected fees, and alternative allocations as explicit scenarios. Compute and display the impact without creating source facts or writing real allocations. Identify evidence needed to resolve the original case.
- M6 uses the [synthetic marketplace contract](TEMPORAL_FINANCIAL_RULES.md) and [versioned input format](INGESTION.md#synthetic-marketplace-csv-v1). Its bank decision consumes the same protected credit capacity as invoice reconciliation. Cash debits use their own confirmation evidence.
- Derive invoice totals, received and reconciled funds, unmatched and outstanding balances, discrepancy counts and age, run history, and import statistics from persisted records. Define cohorts and calculations. The reconciliation rate is confirmed net allocation divided by eligible incoming funds in the selected bank booking period. Show no rate when the denominator is zero.

### M7 operational metrics

One repeatable-read PostgreSQL snapshot supplies each overview and report response. All money is TRY. PostgreSQL sums integer amounts as exact numeric values. The API encodes integral minor units as strings, and the UI inserts the decimal point without floating-point conversion.

| Dashboard metric | Population and calculation |
|---|---|
| Total invoice amount | Original payable amounts across organization TRY invoices. |
| Outstanding invoices | Current invoice balance, defaulting to the original payable amount for invoices without a posting. Outstanding aging uses source due dates and the current UTC day. Buckets are due today or later, 1–30, 31–60, 61+ days overdue and unknown due date. |
| Eligible inflows | Positive TRY credits linked to the registered account, currency and bank source. The optional account and inclusive booking-date range filter this population. |
| Net reconciled | Eligible credit amount minus current available capacity. The shared bank projection combines invoice allocations, compensating reversals, and confirmed settlement deposits. Cash refunds are separate debits. Settlement-funded refunds affect the payout calculation. |
| Unallocated funds | Remaining eligible credit capacity. A credit without a posting contributes its full amount. |
| Reconciliation rate | Net reconciled divided by eligible inflows in the same cohort, rounded to two decimal places for display with ties to even. A zero denominator yields unavailable. |
| Received vs. reconciled | Current bank balances grouped by credit booking month. The chart shows observed months within the selected cohort and a window of up to 12 calendar months ending on the selected through date or current UTC day. The exact amounts are available in the chart table. |
| Open discrepancies | One count per unresolved case in the current workflow, including evidence requests. Age uses the first opening UTC date and buckets of 0–7, 8–30 and 31+ days. |
| Outstanding on open invoice cases | Current outstanding balances of distinct invoice IDs identified by the latest observation of an open case. Multiple observations, accounts and related cases referencing the same invoice contribute at most one balance. Bank-only or unidentified cases remain in the count. |
| Marketplace settlement exposure | Sum of absolute reported-minus-expected gaps for source settlements with a known comparison. Each imported settlement contributes once through its most recent saved live calculation matching the retained source, marketplace, merchant and account. Historical captures and hypothetical scenarios stay outside this metric. Coverage is shown next to the amount, and zero comparable settlements yields unavailable. |
| Import validation | Confirmed batch count and inserted and duplicate rows from retained statistics. Older batches missing statistics are counted separately. Reused identical files retain the original batch, and rejected previews are outside the batch population. |

The account and booking filters apply to the bank metrics only. Invoice, discrepancy, marketplace and import metrics on the overview show the whole organization. A booking range selects source credits whose balances are observed in the current database snapshot. M6 historical reconstruction remains available through Marketplace under Historical balances, with explicit business and recorded-time cutoffs.

### M7 reports and CSV

| Report | Inclusive date field | Additional filters and scope |
|---|---|---|
| Invoice reconciliation | Source issue date | Open, partial or paid current balances. |
| Outstanding invoices | Source issue date | Open or partial invoices with a positive remaining balance. |
| Unallocated bank funds | Source booking date | Bank account and unallocated or partial eligible credits with available funds. |
| Open discrepancies | First opened UTC day | Account, type and current open or evidence-requested status. Expected, observed and signed values come from the latest case evidence. Case monetary totals are suppressed because cases can describe the same financial event. |
| Marketplace settlement differences | Source settlement date | Account, exact marketplace key and comparison status. The source supplies the reported amount. Saved live evidence supplies the expected and signed values when available. Amount totals disclose how many values are known. |
| Reconciliation activity | Run completion UTC day | Account and saved run outputs, including historical captures. Business cutoff is a separate column. Activity counts describe individual run results. |
| Import validation | Batch recorded UTC day | Status distinguishes batches with retained statistics from older batches with unavailable statistics. |

The organization route selects the tenant. A supplied account must belong to that organization. Reports offer oldest and newest ordering with a stable ID tie-breaker. Totals cover the full filtered result across pages. A report request captures current state. A later export runs the same filters in its own database snapshot, so intervening postings may change the results. Unknown amounts appear as unavailable and export as empty cells.

Reviewers and Auditors can export up to 5,000 filtered rows per request. Files are UTF-8 without a BOM, with a comma delimiter, a header, and CRLF record endings. Date cells are ISO dates. Monetary columns contain signed, base-10 integer minor units with no grouping characters. CSV text is quoted, embedded quotes are doubled, and formula-like text gains a visible `Text: ` prefix. The check covers whitespace and invisible format characters before a formula marker, and leading tabs and line breaks. Text markers and quotes within a field remain inside the quoted field. Spreadsheet clients can round large integers on import. Import monetary columns as text when the viewer must retain every digit. Each successful export appends an audit event with report type, organization, actor, optional account and request correlation. See the [CSV risk reference](https://owasp.org/www-community/attacks/CSV_Injection).

## Verification

Test rounding, date boundaries, missing/overlapping rules, partial allocations, idempotent imports, duplicates, ambiguous matches, reversals, determinism, review transitions, concurrent writes, organization isolation, and historical replay. Measure precision, recall, false positives, unresolved rate, time, memory, and import throughput against known labels. Implement security controls progressively and follow the [threat model](THREAT_MODEL.md) and [milestone plan](PLAN.md).
