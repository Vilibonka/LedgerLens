# LedgerLens

- Use synthetic financial data. The supported reconciliation currency is TRY.
- Use integer minor units or exact decimals for financial arithmetic. Define rounding and reject overflow.
- Preserve original amounts, source records, import batches, rule versions, and algorithm inputs. Imports must be idempotent and reconciliation must be deterministic.
- Enforce organization, issuer, source, account, and currency boundaries. Conflicting evidence or ambiguity requires review. Confidence scores cannot authorize allocation.
- Prevent duplicate and over-capacity allocations. Bound partial payments and reversals. Keep financial writes, review decisions, and audit events atomic under retries and concurrent operations.
- Require a reason and an audit event for manual overrides. Treat imports as untrusted and keep audit history append-only.
- Use the PostgreSQL integration path for financial writes and isolation tests. Use authorized isolated local environments and synthetic data for security testing.

See [SPEC](docs/SPEC.md), [financial invariants](docs/FINANCIAL_INVARIANTS.md), and [threat model](docs/THREAT_MODEL.md).

Run `dotnet test LedgerLens.slnx`, `npm --prefix src/web run lint`, and `npm --prefix src/web run typecheck`. Use the [README](README.md) for the full validation sequence.
