# Architecture

## M1 runtime

LedgerLens uses one ASP.NET Core host and one PostgreSQL instance. React, strict TypeScript, Vite, Tailwind, and shadcn/ui provide the English web shell. Vite proxies health requests to the API in development. In Compose, the API serves the built frontend on the same origin. The API and PostgreSQL publish development ports on loopback. The application container uses the non-root user included in the .NET runtime image.

| Boundary | Responsibility |
|---|---|
| `src/backend/LedgerLens.Domain` | Pure domain project reserved for financial rules and calculations. |
| `src/backend/LedgerLens.Infrastructure` | Npgsql and EF Core registration, PostgreSQL readiness probe, and future persistence and parser adapters. |
| `src/backend/LedgerLens.Api` | Composition root, health routes, development OpenAPI document, structured logging, and static web hosting. |
| `src/web` | Same-origin web shell with a live view of the health endpoints. |
| `tests` | API contract tests and the PostgreSQL-backed Compose smoke checks. |

`GET /health/live` checks API responsiveness without a database dependency. `GET /health/ready` issues `SELECT 1` using the EF Core PostgreSQL connection. Healthy checks return HTTP 200. Failures return HTTP 503 and a generic status. Health responses disable caching. Development OpenAPI is at `/openapi/v1.json`. Connection settings come from `ConnectionStrings:LedgerLens`, exposed as `ConnectionStrings__LedgerLens` in the environment.

## Approved evolution

Use feature boundaries for Identity, Imports, Reconciliation, Investigations, Rules, and Reporting. Keep financial algorithms independent of transport and storage. Share one EF Core migration chain. M2 introduces organizational identity, backend role checks, tenant-scoped queries, composite organizational foreign keys, and the first migration.

Imports store immutable source files and normalized records with provenance. Reconciliation snapshots these sources and baseline balances, computes candidates, and persists financial postings plus evidence under an organization write lock. Investigation records link to sources, candidates, and runs. Rule publications and algorithm versions remain available for historical replay. Reports read from persisted facts and decisions. See [financial invariants](FINANCIAL_INVARIANTS.md) for balance rules and write semantics.
