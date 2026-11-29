# M4 deterministic reconciliation

## Exact-reference policy

A Finance Analyst starts a run for one registered bank account in the current organization and supplies an inclusive business date cutoff. The snapshot includes that account's bank transactions booked through the cutoff and the organization's invoices issued through the cutoff. Monetary values use exact TRY minor units. Bank amounts are signed. The cutoff filters source eligibility. Starting balances reflect all committed postings visible at capture, including postings from later business dates.

A payment can post when the original amount is positive and unspent, the account and currency agree, an invoice reference matches ordinally, and exactly one date-eligible invoice has that reference. An invoice is date-eligible from its issue date. Candidate ambiguity is evaluated before considering the available invoice balance. A paid invoice can therefore still make a reference ambiguous. The invoice must come from the supported UBL-TR source and have issuer and buyer evidence. When present, a bank counterparty must equal the invoice buyer key, including the identifier scheme. Bank data has no independent issuer field, so two date-eligible invoices with the same reference remain unresolved across issuers.

Distinct bank transactions in the same account with the same reference, booking date, amount, and counterparty are flagged for potential repetition. The cutoff snapshot includes already posted transactions in this check. Equal amounts alone cannot create a match or determine a duplicate. An ambiguous reference, contradictory counterparty, future-issued invoice, suspected repeat, fully paid invoice, or excess payment is left unresolved with evidence. Missing or unknown references are reported as unmatched. Previously posted and outgoing transactions are excluded with explicit reasons.

M4 posts the whole eligible bank payment when it fits the invoice. Independent payments of 600 TRY and 400 TRY against a 1,000 TRY invoice leave 400 TRY and then zero. A 500 TRY payment against an 800 TRY invoice leaves 300 TRY. A 400 TRY payment against that 300 TRY remainder stays completely available for later investigation. Authoritative amounts use checked integers and conservation is checked per record and across the result. Totals use `Int128` to handle multiple signed bigint amounts safely.

## Algorithm and evidence

The engine sorts payments by booking date, ordinal bank transaction identity, and source record ID. It sorts invoices by issue date, reference, issuer, UUID, and source record ID. It groups invoices by exact reference and uses binary search for the upper issue-date boundary in the matching group. At most eight candidate identifiers are retained per payment, alongside the full count of date-eligible candidates. For I invoices and T transactions, expected time is O(I log I + T log T + T log I) and memory is O(I + T) with the fixed evidence limit. There are no candidate-by-candidate database requests. SQL reads use organization, account and date indexes. The API rejects scopes over 2,000 invoices or 2,000 bank transactions before matching.

Each completed run stores its actor, account, organization, request ID, cutoff, capture revision, algorithm version, configuration fingerprint, status, timestamps, correlation ID, and fingerprints for the input and result. The append-only evidence row stores source identifiers, original and available balances, evidence and explanations, invoice balance transitions, allocation amounts, and remaining payment balances. JSON amounts are decimal strings. Canonical financial JSON has stable ordering and excludes run IDs, timestamps and actor metadata. The read-only reproduce endpoint runs the persisted input through the same supported algorithm and configuration and compares the fingerprints. It cannot write allocations.

## Persistence and concurrency

Each run captures one PostgreSQL `Repeatable Read` snapshot and computes after closing the read transaction. Posting uses `Read Committed`. It takes the organization advisory transaction lock used by import confirmation and membership changes, rechecks live membership, then locks the finance-state row. It rejects a changed revision or changed posting balances. Import confirmation advances that revision when it inserts financial records. Reconciliation advances it when it posts allocations. Evidence-only runs and replayed requests leave the revision unchanged.

An allocation links the run, account, bank transaction, and invoice through composite foreign keys. A bank transaction can appear once in the append-only allocation ledger. Balance checks constrain positive postings and mathematical before-and-after values. A fixed PostgreSQL trigger verifies the full positive bank amount and conditionally decrements the protected invoice balance. This aggregate cap is independent of SQL insertion order. The trigger has a fixed search path and uses fully qualified tables. Its function owner maintains the balance row. The runtime role reads that table and appends runs, evidence, allocations and audit rows. It cannot directly modify those records or write balances.

The database commits allocations, balance updates, evidence, completed run and audit event together. A stale capture returns 409 and leaves no run. Lock contention returns a retryable 409 with a two-second lock budget. The client may resubmit the same request ID after a rejected attempt. A successfully committed request ID returns the original run for the same actor, organization, account and cutoff. A different intent reusing that key returns 409. An intentional new run uses a new key. Failed or canceled attempts have no committed run.

```mermaid
flowchart LR
    Import[Confirm imported records] --> Joint[Organization lock]
    Read[Capture scope and revision] --> Calc[Compute exact-reference results]
    Calc --> Joint
    Joint --> Check[Recheck live membership, revision and balances]
    Check --> Commit[Commit ledger, evidence and audit]
    Saved[Saved snapshot] --> Replay[Read-only reproduction]
```

PostgreSQL isolation and advisory-lock semantics are described in the official documentation. [Transaction isolation](https://www.postgresql.org/docs/18/transaction-iso.html) · [Advisory locks](https://www.postgresql.org/docs/18/explicit-locking.html#ADVISORY-LOCKS)

## API and synthetic scenarios

Under `/api/v1/organizations/{organizationId}/reconciliation/runs`, POST accepts only `requestId`, `bankAccountId` and ISO `cutoff`. It requires CSRF and the Finance Analyst role. A successful start returns 201, a committed retry returns 200, and a bounded-scope rejection returns 422. GET lists completed runs with optional `accountId`, `offset`, and `limit`. GET `/{runId}` returns the bounded saved snapshot and outcome. GET `/{runId}/reproduce` compares the canonical fingerprint. Finance Analysts, Reviewers and Auditors can read runs in their organization.

The [independent golden reconciliation fixture](../tests/fixtures/reconciliation/expected.json) covers full and partial payments, excess, issuer ambiguity, contradictory counterparties, outgoing payments, cutoff dates and repeat evidence. The [fixture generator](../tools/generate_import_fixtures.py) keeps the M3 fixture suite available alongside these inputs.

M4 uses one account and one cumulative cutoff per run. It evaluates exact references and leaves unresolved amounts for later work. Review decisions, manual postings, reversals, fuzzy references and historical financial rules have separate milestones.

## Reproducible performance sanity check

```sh
dotnet test LedgerLens.slnx --configuration Release --no-build \
  --filter FullyQualifiedName~SeededDeterminismAndPerformanceSanity \
  --logger 'console;verbosity=detailed'
```

On the verification machine, twenty warm runs on 500 invoices and 1,000 payments took 115.90 ms total. The test checks expected results and stable output after a seed-42 shuffle. See [progress](PROGRESS.md#performance-and-limitations) for hardware and timing boundaries.

## M5 matching and review

The M5 automatic result identifies as `exact-reference-v2`. It retains the M4 evidence gate and reserves previously allocated or restored payment funds for review. A rejected upload that conflicts with an accepted payment identity or a uniquely matched invoice identity also requires review. Past M4 runs retain `exact-reference-v1`, input and result hashes, and read-only reproducibility. The saved M5 investigation observations complement the immutable automatic result. See [candidate scoring, case classification and review](INVESTIGATIONS.md).
