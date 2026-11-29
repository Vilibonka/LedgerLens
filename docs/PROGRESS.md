# Progress

Verified on 2026-11-29.

## Milestones

- **M0 and M1.** Approved and committed as `289c45a`. The modular monolith, web shell, health checks, Compose, and CI baseline remain in place.
- **M2.** Implemented and verified locally. Identity provides secure sessions, logout revocation, CSRF protection, account lockout, and throttling. Organization grants use live membership checks. The operator command bootstraps an administrator and creates synthetic test users. The web app provides sign-in, organization selection, member and audit views according to the current role, and service status.
- **M3.** Next approval gate. It adds authenticated and transactional UBL-TR and CSV ingestion, source retention and preview, and deterministic synthetic data generation.

## M2 verification

| Check | Result |
|---|---|
| Locked restore, Release build, and EF migration model check | Passed. Build had zero warnings or errors. EF reported no changes since the checked-in migration. |
| `dotnet test LedgerLens.slnx --configuration Release --no-build` | 14 passed, 0 failed, 0 skipped. Eight used PostgreSQL with the restricted runtime identity. |
| Identity and access | Verified generic failed login, successful login, logout and rejection of the original cookie, absolute session expiry, cookie attributes and HTTPS default, CSRF on session and account actions, throttling, lockout, all four roles, multiple memberships, 401/403/404, and cross-organization lists, resource IDs, and writes. |
| Financial integrity and audit | Real PostgreSQL rejected invalid currency, duplicate financial keys, and invalid organization and source relationships. Exact signed bigint boundaries and source text persisted. Failed writes rolled back both records and audit events. The runtime could append audit records but PostgreSQL denied update, delete, truncate, source edits, and schema creation. |
| Frontend | `npm ci`, lint, TypeScript, and production build passed. Chromium verified operator-provisioned sign-in, organization switching, role-aware member and audit views, logout, the mobile layout, and service-status navigation during a session API error. |
| Compose and migration | The one-shot migration succeeded against a clean PostgreSQL 18.7 volume. A later run found the database up to date. The application served the frontend and readiness ran a real query. During an outage, readiness returned 503 while liveness returned 200. Readiness returned 200 after restart. |
| Security baseline | npm and NuGet reported no known vulnerable packages. Gitleaks reported no findings in Git history or the source worktree. The workflow passed `actionlint`. |

## Environment and limits

Verified with .NET SDK 10.0.404, Node 24.22.3, npm 11.19.1, rootless Docker 29.10.1, Compose 5.8.1, and PostgreSQL 18.7. The separate local M2 volume preserves the M1 volume. See the [README](../README.md#run-locally) for bootstrap and migration steps and the [architecture](ARCHITECTURE.md#authorization-matrix) for the role matrix.

The local key volume stores Data Protection keys without at-rest encryption. Use protected key storage and trusted HTTPS configuration for deployment. The optional Npgsql Kerberos warning still appears on some container connections. The verified database path uses password authentication. Hosted CI and deployment configuration have not been exercised. There are no open local M2 acceptance blockers.
