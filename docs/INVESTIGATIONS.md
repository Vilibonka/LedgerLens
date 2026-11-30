# Matching review and financial investigations

## Candidates

The [grouped proposal capture](screenshots/grouped-matching.png) shows two exact covers and their missing evidence. The [discrepancy capture](screenshots/investigation.png) shows a source invoice, its current balance and the saved run observation.

A completed run stores its automatic result and versioned investigation observations in the same transaction. `investigation-v1` evaluates the captured sources and the resulting balances after that run's automatic postings. It compares incoming credits with remaining funds against scoped invoices. Each run has one organization, one registered bank source and account, and TRY currency. Invoice identities retain the source, issuer, document number and UUID.

| Strategy | Score | Evidence |
|---|---:|---|
| Exact reference | 100 | The bank field equals the invoice reference ordinally. |
| Normalized reference | 80 | The references agree after uppercasing ASCII letters and removing spaces and `-`, `_`, `.`, and `/`. Other characters make the normalized comparison unavailable. |
| Corroborated amount | 60 | Remaining payment funds equal the invoice balance, the bank counterparty equals the invoice buyer, and the booking date is in the window. |

The window is inclusive from the issue date through day 30 for normalized and corroborated amount suggestions. Exact references remain visible outside that window, including a pre-issue date as contradictory evidence. The M4 automatic rule has its own date rule, which requires issuance on or before booking. Normalization is a comparison only. It never changes an invoice identity or chooses between issuers. Equal top scores flag ambiguity. Stable ordering uses strategy, issue date, ordinal reference, ordinal issuer, UUID and internal ID. A scope holds up to 2,000 invoices and 2,000 transactions. Each observation retains at most eight candidates and the total candidate count. A score is a heuristic, and every suggested allocation requires an independent Reviewer decision.

Candidate evidence identifies the sources, strategy, score, rationale, supporting facts, contradictions, missing data, suggested amount and both resulting balances. The proposed amount is the smaller of the remaining bank funds and invoice balance observed after the automatic run. Confirmation uses that persisted amount and rechecks both live caps. Manual allocation can use independent remittance evidence to support a different split or override. The reviewer gives a reason for every line set and has access to the original accepted file.

Combined payment proposals appear alongside single-invoice candidates and keep the existing case classification. Matching Review includes any case with a visible proposal. The source table includes the original invoices for every alternative and shows live balances separately. The Reviewer can copy one combination into the existing allocation dialog, confirm the line amounts and supply an independent reason. Auditors can inspect the same retained proposals and decision history. Search-limited cases without a proposal remain accessible in Discrepancies. [Combined payment eligibility and limits](MATCHING_ALGORITHMS.md#m8-combined-payment-proposals)

## Discrepancies and recurrence

| Classification | Observation |
|---|---|
| Missing payment | The invoice is outstanding and recorded net allocations are zero. |
| Underpayment | Recorded net allocations are positive and below the payable amount. |
| Overpayment | A unique exact reference with eligible evidence identifies a balance below the available credit. |
| Suspected duplicate payment | Distinct transaction IDs share a nonempty reference, booking date, amount and available counterparty evidence. The observation preserves other payment IDs. Independent evidence is needed to determine whether a duplicate occurred. |
| Unmatched bank transaction | An available credit remains without a settled match. An unknown expectation and signed difference are null. |
| Ambiguous match | Exact-reference identity is ambiguous or multiple alternatives share the best score. |
| Conflicting evidence | Reference timing, counterparty or source identity is contradictory. Rejected upload claims against accepted identities retain a scoped evidence record and never contribute funds. |
| Unexplained difference | A credit remains available with unresolved context, including residual funds after a reviewed posting or reversal. |

Signed difference is actual minus expected when both values have the same financial basis. Invoice-based amounts compare payable with recorded net settlement across accounts. Payment-based overpayment compares the eligible invoice remainder with the available bank credit. A rejected upload's asserted value is shown as a claim separately from accepted financial amounts. Due status is based on the known due date being earlier than the cutoff. An unknown due date leaves due status unknown. Evidence, possible causes and missing evidence have distinct fields.

Identity is organization, bank account, classification and condition key. Invoice conditions use the invoice ID, payment conditions use the transaction ID, and rejected source conflicts use the accepted record identity with a prefix. Each run adds at most one observation to the same case identity. A change in classification is a different condition. A condition can stop appearing while its case remains available for explicit review. Reappearance appends to the existing case and preserves its status and decision history. An authorized Reviewer can reopen a resolved case, including one that was observed again. Historical observations link to immutable run evidence and remain available through the case. A separate allocation review can be opened on a posted automatic allocation even when the run had no discrepancy for it.

## Decisions and duties

Financial readers can list and filter cases by account, classification, status and candidate availability. A case exposes paginated observations, decisions, source selections and the allocation ledger. Source selections come from the original account and cutoff. Source balances display separately from the captured values and the eventual decision amounts.

| State | Action | Result |
|---|---|---|
| Open | Request evidence | Evidence requested |
| Open or evidence requested | Confirm or reject a candidate | Same case state. The candidate receives one decision for that observation. |
| Open or evidence requested | Allocate or reverse | Same case state. The authorized financial entry is appended. |
| Open or evidence requested | Resolve | Resolved |
| Resolved | Reopen | Open |

A Finance Analyst may request evidence, including opening a case tied to a specific automatic posting from a saved run. That case starts in Evidence Requested and supports reversal of the linked allocation, resolution and reopening. A Reviewer can record decisions on an authorized investigation. A user who started its source run or recorded an evidence request for the case cannot subsequently act as its Reviewer after a role change. Auditors have read access to decisions, original accepted sources and audit events. Administrators manage memberships separately from review authority. The API rejects invalid transitions. Resolving, rejecting or reopening a case leaves financial entries unchanged.

Writes require CSRF, a scoped role and a nonblank reason. The server rechecks membership after acquiring the organization lock. A decision must include the most recent observation run ID, case version and organization financial revision. A mismatch returns 409 with `urn:ledgerlens:stale-review`. A committed retry with the same organization, actor, request ID and intent returns the saved decision. Reusing a request ID with changed intent returns 409. Opening an automatic allocation review also looks up the existing case for the same posting.

Manual allocation supports one or up to 20 distinct payment/invoice pairs per decision. Each pair connects to a source on the case. The backend limits each payment and invoice by the remainder after earlier rows in the request. It validates the original source membership and live scope immediately before posting. The UI parses TRY using strings and `BigInt`. The API and PostgreSQL use checked integer minor units. Reasons, actor, versions, timestamp, before/after case state, allocation references and source residuals remain in the decision history.

## Atomicity and migration

The organization advisory lock serializes reconciliation, imports, role changes and review decisions. A separate finance-state row serializes the revision check and advance. A posting or reversal advances the revision once for its decision. Investigation-only decisions advance the case version. An import identity conflict that changes eligibility advances the organization financial revision. Access and organization checks are repeated inside each write transaction.

Each allocation has its own ID. A filtered unique index reserves one automatic posting per bank transaction. Manual postings can share a transaction or invoice while balances remain within both caps. Protected `PaymentBalances` and `InvoiceBalances` are adjusted by PostgreSQL `AFTER INSERT` triggers. The triggers use atomic conditional updates and scoped foreign keys protect organization, account, run, invoice and currency. Runtime has read-only balance access. Failed or skipped insertions have no committed balance effect. The scope, decision, audit, ledger, balance and revision updates commit together. [PostgreSQL trigger semantics](https://www.postgresql.org/docs/18/sql-createtrigger.html) · [PostgreSQL transaction isolation](https://www.postgresql.org/docs/18/transaction-iso.html)

A reversal adds a compensating ledger entry referencing the original allocation. It may restore part or all of the unreversed posting. PostgreSQL serializes updates to the shared payment balance and bounds cumulative reversals per posting. The debit/credit source records and the original posting remain immutable. A reversal restores reconciliation capacity and does not initiate any transfer or refund. Previously posted or reversed payment funds require review before reuse.

The M5 migration assigns IDs to existing M4 allocations and backfills their bank balances from the original transaction amounts and allocations. Invoice balances, run fingerprints, saved inputs, results and audit rows carry forward. Down-migration is refused once M5 history exists. The inclusive business cutoff filters source record dates. Opening balances reflect all allocations visible at capture time. Historical runs remain reproducible with their saved SHA-256 inputs and result. Historical reproduction does not write financial entries. Full historical as-of balance reconstruction and refund processing are outside this MVP.

## Marketplace observations

M6 settlement calculations reuse this case and decision workflow. Market-specific categories retain exact signed component impacts, an unexplained residual, and the evidence needed before assigning a cause. The observation links back to the immutable marketplace calculation. Bank reconciliation and cash confirmation are separate Reviewer decisions that require independent scoped evidence. See [marketplace discrepancies](TEMPORAL_FINANCIAL_RULES.md#arithmetic-and-evidence).
