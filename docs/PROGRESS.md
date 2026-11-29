# Progress

Verified on 2026-11-29.

## Completed

- **M0.** The approved product requirements, architecture, plan, roadmap, STRIDE model, competitive sources, and financial invariants are recorded. They include issuer and account matching safeguards, the M5 MVP gate, the M6 differentiators, and the expanded M9 evidence requirements.
- **M1.** The local Git repository, MIT license, modular .NET backend, React workspace, PostgreSQL configuration, health contracts, development OpenAPI, Docker build, Compose, xUnit tests, and CI baseline are in place. All mandatory local acceptance checks passed.

## Verification

| Check | Result |
|---|---|
| `dotnet restore LedgerLens.slnx --locked-mode` | Restored all four projects with pinned dependencies. The API also restored from the lockfiles inside the clean Docker build. |
| `dotnet build LedgerLens.slnx --configuration Release --no-restore` | Succeeded with zero warnings and errors. |
| `dotnet test LedgerLens.slnx --configuration Release --no-build` | Four passed, zero failed or skipped. Covered missing or unreachable PostgreSQL, health response contracts, and development-only OpenAPI. |
| `npm --prefix src/web ci`, `npm run lint`, `npm run typecheck`, and `npm run build` in the web project | Passed. The web client also built in Docker. |
| `docker compose config --quiet`, `docker compose up --build --wait`, and `python3 tests/smoke/compose.py` | Passed on a fresh PostgreSQL volume. PostgreSQL 18.7 returned `1` for `SELECT 1`. The application ran as UID 1654, served its web bundle, and returned 404 for production OpenAPI. |
| Health during PostgreSQL downtime | Liveness remained HTTP 200. Readiness moved from HTTP 200 to HTTP 503 while PostgreSQL was stopped and returned to HTTP 200 after restart. |
| Browser and development checks | Chromium displayed real health state and supported keyboard refresh in both Vite and Compose. The mobile layout fit the viewport. Development OpenAPI and the Vite health proxy responded successfully. |
| NuGet, npm, and Gitleaks | NuGet and npm reported zero known vulnerable dependencies. Gitleaks reported zero findings for the repository files eligible for Git. |
| `actionlint .github/workflows/ci.yaml` | Passed. Execution on a hosted GitHub runner is pending. Git history is empty and history scanning is configured for CI. |

## Environment and known limits

Verified with Ubuntu 24.04.4 x64, .NET SDK 10.0.404, Node 24.22.3, npm 11.19.1, rootless Docker Engine 29.10.1, and Compose 5.8.1. Node, Docker, Compose, Buildx, and scanning tools ran from a temporary user directory. PostgreSQL was supplied by Compose. The [README](../README.md#run-locally) describes the prerequisites for a normal local run.

The local ASP.NET container reports an optional Kerberos library warning from Npgsql. Password-authenticated PostgreSQL queries and the readiness recovery test passed. See [Npgsql 10 release notes](https://www.npgsql.org/doc/release-notes/10.0.html#cannot-load-library-libgssapi_krb5so2-when-kerberos-is-not-installed). There are no open local M1 acceptance blockers.

## Next milestone

M2 is the next approval gate. Its scope is identity, organizations, memberships, bank account ownership, financial source schema, and PostgreSQL integration tests for isolation.
