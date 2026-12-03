# PostgreSQL logical restore and rollback

Use this procedure with two disposable, loopback-bound Compose projects and synthetic data. Keep any existing installation and its Bookworm volume intact. PostgreSQL 18.7 logical archives can be restored into another PostgreSQL 18.7 cluster. Source and target use separate volumes because GNU libc and musl produce different collation behavior. The restore rebuilds indexes under the target rules. Never mount a Bookworm data directory into Alpine.

Alpine is the only supported v1.0.0 database profile. Bookworm is retained solely for legacy migration and recovery. It remains outside the approved secure deployment scope, fails its separate security gate and has no owner-approved vulnerability risk acceptance. [Hosted findings](SECURITY_FINDINGS.md#hosted-alpine-package-update)

## Prepare the source and target

1. Build both pinned images. Use `-f compose.yaml -f compose.bookworm.yaml` for the source and `-f compose.yaml` for the target. Use distinct project names beginning with `ledgerlens-m9-rehearsal-`, distinct loopback ports and independently generated credentials. Keep the database name `ledgerlens` and the three packaged role names. PostgreSQL initialization creates the roles and database-level grants. The dump will preserve ownership and object grants. Keep the target application and migration service stopped until the restore finishes.
2. Launch the source stack with Bookworm. Populate it with the synthetic reconciliation, investigation, marketplace and reporting journeys from the [README](DEVELOPMENT.md#verification). The investigation and marketplace journeys include a reversal and a verified refund. Save the invoice and marketplace replay responses and hashes from a synthetic Auditor account. Record its private credentials outside Git for the rehearsal.
3. Stop the source application and any other writers. Start only the target database with the Alpine profile and an empty volume. Check server version, UTF-8 encoding, locale provider, locale settings and installed extensions. The source used GNU libc 2.36 and the Alpine target used musl, both with `en_US.utf8`. The measured sort order for the Turkish and mixed-case sample differs. Identifier normalization is application-defined and separate from display sorting.

## Back up and restore

Define `source_compose` and `target_compose` as shell functions running `docker compose` with each project's own file options, project name, loopback ports and protected environment. Use an owner-only scratch directory outside the repository. PostgreSQL archives contain original records, password hashes, authenticator keys and recovery-code hashes. Keep both the archive and its checksum private.

```sh
umask 077
backup_dir=$(mktemp -d)
source_compose exec -T db pg_dump --username=ledgerlens_owner --dbname=ledgerlens \
  --format=custom > "$backup_dir/ledgerlens.dump"
(cd "$backup_dir" && sha256sum ledgerlens.dump > ledgerlens.sha256)
target_compose exec -T db pg_restore --list < "$backup_dir/ledgerlens.dump"
(cd "$backup_dir" && sha256sum --check ledgerlens.sha256)
target_compose exec -T db pg_restore --username=ledgerlens_owner --dbname=ledgerlens \
  --exit-on-error --single-transaction < "$backup_dir/ledgerlens.dump"
```

Review the archive table of contents for the expected tables and data before restoring. The target uses its own database role credentials. Restore into the database created by the Alpine initialization. Omitting `--create` keeps its collation and omitting `--no-owner` and `--no-acl` preserves object ownership and grants. A source with extra roles, tablespaces, extensions or changed database-level grants requires separate inventory and a reviewed target configuration. The packaged role script defines the supported configuration.

## Verify and roll back

Before starting any target writers, run `python3 -B tests/smoke/postgres_migration.py SOURCE_PROJECT TARGET_PROJECT` with Compose interpolation variables available. It compares all public tables by row count and SHA-256 using byte-ordered row serialization. It compares owners, privileges, keys, validated constraints, indexes, triggers and routines, then checks encoding, case distinction and Unicode normalization. Two named checks might deparse the same PostgreSQL array cast differently after restore. The comparator canonicalizes that cast only.

Start the target app and migrate service. Use the same synthetic Auditor account to compare saved invoice and marketplace replay results and hashes, reporting totals, original imports and audit events. Run the full PostgreSQL test suite against the restored target. It checks protected capacities, competing allocations, reversals, audit immutability, cross-tenant and role restrictions, composite foreign keys and uniqueness. Run the standard browser and readiness checks on a separate clean Alpine project to verify fresh installation.

The 2026-11-30 rehearsal matched all 33 public tables and 1,234 rows, including one allocation reversal, two marketplace bank and refund decisions, 258 audit events, 17 reconciliation runs and nine marketplace calculations. Both PostgreSQL 18.7 profiles used UTF-8. Each profile distinguished Turkish dotted and dotless I from ASCII upper- and lower-case I and normalized the decomposed sample to NFC. The restored app matched the two saved replay responses and four application views. The dashboard comparison used a fixed cutoff and compared every field except its response-generation timestamp. A separate restored target passed all 109 checkpoint .NET tests. A clean Alpine project passed the readiness recovery exercise and the six checkpoint Chromium journeys.

### Enrolled MFA accounts

For the MFA continuity rehearsal, enroll synthetic Administrator, Finance Analyst, Reviewer and Auditor identities on the source. Keep their test credentials and unused recovery codes in protected temporary state. Redeem one recovery code before the dump. Add `--require-mfa` to the table comparison command to require enrolled users, authenticator keys, accepted TOTP steps and protected recovery sets on both sides. The report contains counts only. After starting the target, use fresh browser sessions or HTTP clients. Verify the restored roles, reject the recovery code redeemed on Bookworm and verify an unused code issued before the dump.

The 2026-11-30 MFA rehearsal used the final MFA application build on both images. All 33 tables and 180 rows matched before target startup, including four users and their 12 MFA token records. The three TOTP sign-ins used the original authenticators. The Auditor used a recovery code issued on Bookworm. All four identities retained their organization roles. The consumed code stayed unusable. Two saved replay responses and four scoped financial views matched after authentication. The target used its own application key volume and issued new sessions.

On 2026-12-01, all 119 .NET tests passed against that restored Alpine database, including 54 PostgreSQL tests. EF Core detected no pending model changes.

If a rehearsal restore or verification fails, stop the failed target. For isolated recovery, reopen the original Bookworm source with its original volume and credentials. Keep the source restricted to the migration or recovery environment. Any live cutover or reconciliation of writes made after cutover requires separate authorization and verification. Remove rehearsal archives and disposable synthetic volumes when their evidence is recorded.

## Default Alpine restore rehearsal

On 2026-12-01, the M10-A rehearsal used two disposable PostgreSQL 18.7 Alpine projects and the final release-candidate application image. The source was populated by the synthetic portfolio demo. The target used independently generated database credentials and its own database and application key volumes. The archive and SHA-256 check stayed in private local storage. The logical restore ran in a single transaction before the target application or migrator started.

The comparator matched **33 tables and 3,602 rows** by byte-ordered SHA-256 and row count. It also matched the schema, owners, grants, constraints, indexes and routines. The data included 24 organizations, 76 memberships, 74 enrolled MFA accounts, 231 import batches, 72 reconciliation allocations, three reversals, 32 rule publications, 38 saved invoice runs, 14 marketplace calculations and 754 audit events. On the target, an Auditor's previously used recovery code failed, an unused pre-backup code opened a fresh session, and the invoice and marketplace replays matched their saved result hashes. Dashboard, imports, bank transactions, financial rules and scoped audit data matched the source. The demo's stop/start cycle reopened the original synthetic volume and reproduced the two original results again.

For a same-profile rehearsal, use the dump and restore commands above with two separate Alpine projects. Use a `ledgerlens-m10-rehearsal-*` target name and pass `--require-mfa` to the comparison script. Keep the target stopped until the restore and catalog checks finish. If verification fails, stop the target and resume the original stack with its original volume and key ring. A database archive does not include the application's Data Protection key ring. Plan for fresh sessions when using a new ring. Protect archives as credential material. Older archives may contain unhashed recovery codes. [Deployment settings](../SECURITY.md#deployment-settings)

References [PostgreSQL SQL dump](https://www.postgresql.org/docs/18/backup-dump.html), [pg_restore](https://www.postgresql.org/docs/18/app-pgrestore.html), [collation support](https://www.postgresql.org/docs/18/collation.html) and the [official PostgreSQL image](https://hub.docker.com/_/postgres).
