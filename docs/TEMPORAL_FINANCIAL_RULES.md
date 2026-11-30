# Marketplace settlements and temporal financial rules

LedgerLens supports the synthetic marketplace contract `synthetic-try-v1`. A settlement can contain many orders and refunds. The marketplace statement and the matching bank statement are source facts. Fees estimated from published terms and discrepancy explanations are calculations. A reviewer records a separate bank decision when independent evidence supports it.

## Effective dates and publication

A rule is identified by organization, marketplace, component and version ID. The Administrator creates an immutable draft and publishes it in a separate operation. The original interval, rate or fixed amount, basis, rounding, reason, original actor, publication actor and timestamp stay available in version history. Drafts never apply to a calculation. Only Administrators see unpublished drafts. Finance Analysts, Reviewers and Auditors can inspect published versions.

The interval is `[start, end)`. An omitted end is open. A PostgreSQL GiST exclusion constraint on a protected effective-interval projection prevents two applicable versions for the same organization, marketplace and component, including concurrent publication. The publication, projection change, finance revision and audit event commit together. A publication can replace the tail of an existing interval with the same end, or replace that interval whole by using its original start. A supersession references the immediately preceding published version. A predecessor can have one successor. For two prospective intervals, use consecutive bounded versions or split the open tail. To correct a historical interval, publish a new version with its actual publication timestamp and an effective start in the past. The original version, timestamp and complete terms remain immutable. Replay uses its captured rule identities and terms.

A fresh calculation uses the versions published by its recorded cutoff. A rule is selected by the relevant source event date. Any required missing rule produces an unresolved result. Zero fees are expressed through explicit published zero rules.

| Component | Event date | Basis |
|---|---|---|
| Commission | Order sale date | Gross minus the adjusted refunds assigned to the same settlement |
| Payment processing | Order sale date | Same basis as commission, calculated independently |
| Fixed transaction fee | Order sale date | One fixed fee per order with a positive post-refund basis |
| Settlement-funded refund | Refund event date | Imported refund amount multiplied by the rule rate |
| Other deduction | Settlement date | One fixed deduction per settlement |

## Arithmetic and evidence

Inputs are exact signed 64-bit TRY minor units. Sale and refund amounts are positive. Reported component deductions and rule fixed amounts are nonnegative. A net settlement may be positive, zero or negative. Percentage rates are exact decimals between 0 and 1 with up to eight fractional digits. Each percentage component is rounded to kuruş with its own `AwayFromZero` or `ToEven` midpoint rule. All authoritative calculations use checked integers or exact decimals. Overflow produces unresolved evidence.

The engine first calculates settlement-funded refund adjustments. It then computes commission, processing and the fixed fee per order. A later payout can deduct a refund for a prior order without recalculating the previous payout's fees. The expected payout is gross minus refunds, commission, processing, fixed fees and the supported other deduction. Reported components and reported net are retained independently, including mismatches in their arithmetic.

For a 10,000 TRY sale, a 12% commission and 1% processing result in 1,200 TRY commission, 100 TRY processing and an expected payout of 8,700 TRY. A reported net of 8,100 TRY gives `actual − expected = −600 TRY`. If reported commission is 1,600 TRY and all other source components agree, the observed commission delta accounts for −400 TRY. The unexplained residual is −200 TRY. This identifies the differing source component. Establishing its root cause requires the contract and payout itemization.

The discrepancy routes reuse the M5 case identity, append-only observation history and reasoned review decisions. Marketplace cases use account, scope, external settlement ID and category to group observations. Reviewers can resolve and reopen, and Analysts and Reviewers can request evidence. The investigation links directly to the saved calculation. The component signed impacts plus the residual equal the total signed discrepancy. Bank discrepancies compare independent bank evidence to the reported payout and carry their own status. An explicit recorded-time capture remains historical evidence and cannot open or update live cases or support a new bank decision.

## Bank reconciliation and refunds

A settlement deposit is reviewed. The confirmed source payout and eligible bank credit must have equal positive amounts, the exact `MKT/<marketplace>/<merchant>/<settlement>` reference, merchant counterparty, currency, registered account and bank source. The booking falls from settlement date through 14 days later, inclusive. A booking date provided by the source must equal the bank booking date. Duplicated references, contradictory source facts, unavailable amounts and missing evidence remain unresolved. The original calculation and current source evidence must both support the decision. Reviewers provide a reason and use an idempotency key and current financial revision.

Each deposit consumes the same protected `PaymentBalances` capacity used by invoice reconciliation. PostgreSQL accepts a marketplace deposit only when it can reserve the original bank amount from a previously unused transaction. Only a single settlement can reference that credit. A later invoice allocation cannot spend the credit again. A fully reversed invoice allocation remains historical usage and requires further investigation before a marketplace deposit could be considered. This version supports one full deposit per settlement and does not post negative marketplace settlements or partially allocate deposits.

A marketplace refund is scoped to an existing original sale. Partial and full refunds are possible up to the original gross across both funding modes. PostgreSQL serializes aggregate refund cap changes through a protected order total. An imported refund is either a settlement deduction or a cash refund candidate. The cash candidate becomes confirmed only when a Reviewer associates a distinct fully matching bank debit with `REF/<marketplace>/<merchant>/<refund>`, the account and merchant match, and there is a previously reconciled original settlement. The cash refund never changes the original credit's available balance. The cash workflow retains the debit as separate evidence. The positive receipt and confirmed outflow are available separately in history. Reconciliation reversals continue to use the M5 compensating allocation ledger and restore capacity up to the unreversed original allocation. Marketplace deposit reversal is outside the synthetic policy.

## Historical reconstruction and replay

```mermaid
flowchart LR
    Source[Imported facts and source dates] --> Capture[Capture with business and recorded cutoffs]
    Rules[Published rule versions] --> Capture
    Ledger[Append-only decisions and reversals] --> Capture
    Capture --> Saved[Versioned snapshot and SHA-256 result]
    Saved --> Replay[Read-only replay]
    Saved --> Scenario[Read-only scenario]
```

Business cutoff is inclusive and uses invoice issue dates, bank booking dates, sale and refund dates, and the source settlement date. An allocation takes effect on the later of the invoice issue date and bank booking date. Its reversal corrects the same business-effective entry. Recorded cutoff is inclusive and uses the batch recording timestamp, rule publication, automatic allocation run completion, reviewer decision, and reversal decision timestamps. Omitting recorded cutoff uses the capture clock. A late import can appear in the earlier business period when examined at a later recorded cutoff. A later reversal leaves recorded cutoffs before its decision unaffected.

The history endpoint returns organization invoice balances, positive payment capacity for a selected account, and that account's marketplace receivables and confirmed cash outflows. Open receivables use the positive reported settlement amount, with confirmed deposits subtracted. Cash refunds are displayed separately. The query reads immutable events inside a repeatable-read capture and never reads live balance values as historical inputs. Recorded timestamps denote durable application events once committed, so this contract cannot answer which rows were visible to another transaction at a particular PostgreSQL commit instant. Additional source amendments, opening balances or historical dates absent from the ledger cannot be reconstructed. An inconsistent retained ledger returns `unsupported-history`. M4 and M5 retain their original snapshot semantics. A saved M4 or M5 replay still uses exactly the opening balances captured at that run's creation.

M6 persists the ordered snapshot and outcome in the same reconciliation evidence tables. The snapshot includes observed source identities, batch hashes, business and recorded cutoffs, applicable rule terms and identities, and opening capacity. Ordering is by semantic dates and ordinal keys. Money is serialized as base-10 minor-unit strings. Snapshot and result fingerprints use UTF-8 SHA-256. The financial result fingerprint excludes generated rule identifiers and execution metadata. The full replay also compares the stored detailed outcome byte-for-byte, including applied rule IDs. The run retains the algorithm version and configuration fingerprint. Replay returns an explicit unsupported status if the version or configuration is unavailable and performs no ledger writes. A capture has a maximum of 2,000 marketplace records, 2,000 publications and 2,000 candidate bank rows. A historical balance query bounds each record set to 2,000. Replay and scenario requests share the bounded reconciliation concurrency limiter.

## Counterfactuals and authorization

An Analyst, Reviewer or Auditor can ask a saved calculation to substitute a commission or processing rate, apply a different published rule from the same marketplace, add a hypothetical settlement refund within the order's recorded refundable gross, or exclude the other deduction. An alternate version deliberately supplies its terms to the matching component outside its original dates if selected. The result reports original evidence, the explicit changes, component recalculation, signed change and residual, plus missing evidence. Scenarios are transient and do not create imports, publish rules, change decisions or modify balances. A scenario that fits is a possible explanation. Additional source evidence is needed to confirm it.

| Operation | Administrator | Finance Analyst | Reviewer | Auditor |
|---|---|---|---|---|
| Draft and publish financial rules | Yes | | | |
| Read published rule history | Yes | Yes | Yes | Yes |
| Upload and confirm marketplace sources | | Yes | | |
| Capture and save a settlement calculation | | Yes | | |
| Inspect sources, refund status, calculations, history and replay | | Yes | Yes | Yes |
| Evaluate a read-only counterfactual | | Yes | Yes | Yes |
| Confirm a deposit or cash refund | | | Yes | |
| Audit activity | | | | Yes |

The organization is required on each query and each relationship. Unsafe routes require CSRF. Request bodies reject unknown financial fields. Runtime database grants allow appending version, source, calculation, decision and audit rows. Projection tables and balance maintenance are available only to tightly scoped database functions. The M6 migration is additive except for expanding import format checks. It preserves existing evidence and hashes. The migration guards downgrade when marketplace evidence exists.

## Reproducible local demonstration

The [portfolio demo](DEMO.md) includes this journey and captures of the [historical calculation](screenshots/historical-calculation.png), [rule versions](screenshots/financial-rules.png) and [counterfactual result](screenshots/counterfactual.png). To run just the marketplace journey, start a disposable local Compose instance and run the following commands.

```sh
npm --prefix src/web ci
(cd src/web && npx --no-install playwright install chromium --only-shell)
python3 tests/smoke/marketplace.py
```

The program provisions a synthetic organization and the four roles. It publishes rules, imports orders, settlements, bank rows and refunds, reconciles a credit and validates a debit, publishes the 15% successor, compares five payout scenarios with independent fixtures, verifies replay and runs a hypothetical scenario as Auditor. It asserts the stored balances and historical amounts before and after the read-only operations. For manual exploration, generate the source files and consult the published expected outcomes [fixture](../tests/fixtures/marketplace/expected.json).

```sh
python3 tools/generate_import_fixtures.py --suite marketplace --seed 42 --output /tmp/ledgerlens-marketplace-demo
```
