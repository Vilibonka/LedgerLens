# Local development and verification

Run commands from the repository root with synthetic records.

## Run locally

Install [Docker Engine and the Compose plugin](https://docs.docker.com/engine/install/ubuntu/), or use the official [rootless Docker instructions](https://docs.docker.com/engine/security/rootless/) if your host supports them. Confirm the engine and plugin with `docker version` and `docker compose version`. Compose supplies PostgreSQL 18.

```sh
umask 077
cp -n .env.example .env
```

Generate a separate hexadecimal value with `openssl rand -hex 24` for each of `POSTGRES_PASSWORD`, `LEDGERLENS_MIGRATOR_PASSWORD`, and `LEDGERLENS_RUNTIME_PASSWORD`. Enter the values in `.env` and keep that file private.

```sh
docker compose config --quiet
docker compose up --build --wait
```

Fresh installations use the patched PostgreSQL 18 Alpine image, the `ledgerlens-alpine` Compose project and its own database volume. To migrate or recover an existing Bookworm volume in isolation, use `docker compose -f compose.yaml -f compose.bookworm.yaml` with its original project name, environment and volume. See the [logical migration and rollback procedure](POSTGRESQL_MIGRATION.md) before moving any data.

PostgreSQL initializes three separate identities on the first start. The one-shot `migrate` service applies the checked-in EF Core migrations before the application starts. To apply migrations on demand after building the images, use `docker compose run --rm migrate`. The migrator must own the database objects, and the runtime login must be named `ledgerlens_runtime`.

### Bootstrap and sign in

Create an organization and its initial administrator with a synthetic email address. The command prompts for a password without echoing it. Choose at least 12 characters and satisfy the Identity password policy.

```sh
docker compose exec app dotnet LedgerLens.Api.dll bootstrap-admin example "Example organization" admin@example.test
docker compose exec app dotnet LedgerLens.Api.dll create-user reviewer@example.test
```

Copy the IDs printed by the commands. Open [the local workspace](http://127.0.0.1:8080). Enter the administrator password, enroll an authenticator on first sign-in and save the recovery codes privately. After verification, select **Members**. To assign the reviewer, send the following from the browser console while signed in as this organization's administrator. Replace the two identifiers with the printed values. Each reviewer, analyst and auditor enrolls their own authenticator at first sign-in. [Authenticator and recovery](../SECURITY.md#authenticator-and-recovery)

```js
const organizationId = "<organization ID>"
const userId = "<reviewer user ID>"
const { token } = await fetch("/api/v1/auth/csrf").then((response) => response.json())
const result = await fetch(`/api/v1/organizations/${organizationId}/members/${userId}`, {
  method: "PUT",
  headers: { "Content-Type": "application/json", "X-CSRF-TOKEN": token },
  body: JSON.stringify({ role: "Reviewer" }),
})
console.log(result.status)
```

A successful assignment returns 204. Refresh **Members** to see the role. Use `FinanceAnalyst`, `Reviewer`, or `Auditor` as the assigned value. To verify organization selection, add that same user to a second organization using its administrator. Sign out and sign in as the assigned user to verify its navigation. See the [authorization matrix](ARCHITECTURE.md#authorization-matrix).

The default API port is 8080 and PostgreSQL is published on port 5433. Both bind to loopback. Configure alternative ports in `.env` if needed. `docker compose down` stops the stack and retains the database volume.

### Try financial ingestion

Generate the synthetic fixtures as described in [Secure financial data ingestion](INGESTION.md). Follow the same membership assignment shown above with `FinanceAnalyst` for the import user. While signed in as the Administrator, register an account using the organization ID printed by bootstrap.

```js
const organizationId = "<organization ID>"
const { token } = await fetch("/api/v1/auth/csrf").then((response) => response.json())
await fetch(`/api/v1/organizations/${organizationId}/bank-accounts`, {
  method: "POST",
  headers: { "Content-Type": "application/json", "X-CSRF-TOKEN": token },
  body: JSON.stringify({ source: "demo-bank", externalKey: "synthetic-try", displayName: "Synthetic TRY account" }),
})
```

Sign in as the Finance Analyst. Open **Data imports**, choose the file format, and upload `invoice-normal.xml` or `bank-main.csv`. Use `demo-bank` as the CSV source. Review the results and confirm the import. Verify the batch under **Import history** and inspect the normalized record under **Invoices** or **Bank transactions**.

### Try deterministic reconciliation

Use a fresh synthetic organization and the same account setup as [financial ingestion](#try-financial-ingestion). Generate the reconciliation inputs and upload the ten XML invoices and the bank CSV as the Finance Analyst.

```sh
python3 tools/generate_import_fixtures.py --suite reconciliation --seed 42 --output /tmp/ledgerlens-m4-fixtures
```

Open **Reconciliation**, select the synthetic account, and enter **2026-11-30** as the business cutoff. Start the run. Inspect the 600 TRY and 400 TRY payments, the 300 TRY outstanding invoice, and the ambiguous or conflicting evidence. Use **Verify saved result** to recompute the stored snapshot. Start again with the same account and cutoff to see previously allocated payments excluded. The [matching contract](MATCHING_ALGORITHMS.md) documents the policy and API.

### Develop outside the application container

Use [.NET SDK 10.0.404](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) and [Node.js 24.22.3 LTS](https://nodejs.org/en/blog/release/v24.22.3/) with its bundled npm. Install Node.js from the official archive or use the pinned `.nvmrc` version with an existing version manager. Python 3 is required only for the Compose smoke check.

Start the database and the API from the repository root.

```sh
docker compose up -d --build --wait db
docker compose build app
docker compose run --rm migrate
set -a
. ./.env
set +a
export ConnectionStrings__LedgerLens="Host=127.0.0.1;Port=${LEDGERLENS_DB_PORT:-5433};Database=ledgerlens;Username=ledgerlens_runtime;Password=${LEDGERLENS_RUNTIME_PASSWORD};Timeout=3"
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/backend/LedgerLens.Api --no-launch-profile --urls http://127.0.0.1:5080
```

In a second terminal, run the Vite server and open the URL it prints.

```sh
npm --prefix src/web ci
npm --prefix src/web run dev
```

The API exposes [liveness](http://127.0.0.1:5080/health/live), [readiness](http://127.0.0.1:5080/health/ready), and the [development OpenAPI document](http://127.0.0.1:5080/openapi/v1.json). Readiness performs a PostgreSQL query and returns HTTP 503 when the database cannot be queried.

## Run the investigation MVP

Start a disposable [local Compose stack](#run-locally) and install Node.js 24.22.3. The verified Chromium script provisions fresh Analyst, Reviewer and Auditor identities with deterministic synthetic invoice and bank data. It performs uploads through the app, checks full and partial automatic postings and alternative exact-reference candidates, applies a one-to-many split and two installments, reverses part of an automatic allocation, retries a decision, and verifies auditor provenance and read-only access.

```sh
npm --prefix src/web ci
(cd src/web && npx --no-install playwright install chromium --only-shell)
python3 tests/smoke/investigation.py
```

To prepare the same files for manual use, run `python3 tools/generate_import_fixtures.py --suite investigation --seed 42 --output /tmp/ledgerlens-investigation`. Register `demo-bank` with account key `synthetic-try`. Use a Finance Analyst account for the imports and choose cutoff `2026-11-30` for the run. Under **Matching review**, open the ambiguous payment and compare the two issuers. As Reviewer, allocate 60.00 TRY and 40.00 TRY to the two issuers. Under **Discrepancies**, use the 70.00 TRY missing-payment case to allocate the 30.00 TRY and 40.00 TRY installments. Sign in as Auditor to read original sources and decision history. Expected values are independently defined in the [golden fixture](../tests/fixtures/investigation/expected.json). The workflow and permissions are documented in [investigations](INVESTIGATIONS.md).

## Marketplace demonstration

Run `python3 tests/smoke/marketplace.py` against a disposable local Compose stack after installing the Chromium browser as shown below. See [marketplace rules and demo](TEMPORAL_FINANCIAL_RULES.md#reproducible-local-demonstration) for the fixtures and historical contract.

## Dashboard and reporting demonstration

Use the [portfolio demo](../README.md#reproducible-demonstration) for a populated Atlas Finance dashboard, plain and signed balances, role-scoped reports and an audited CSV export. The [reporting contract](SPEC.md#m7-operational-metrics) defines the date filters, metrics and permissions. The same browser journey is part of the verification sequence below.

## Verification

```sh
dotnet restore LedgerLens.slnx --locked-mode
dotnet build LedgerLens.slnx --configuration Release --no-restore
dotnet test LedgerLens.slnx --configuration Release --no-build --filter "Category!=PostgreSQL"
npm --prefix src/web ci
npm --prefix src/web run lint
npm --prefix src/web run typecheck
npm --prefix src/web run build
docker compose config --quiet
# Use a disposable project and separate loopback ports.
docker compose up --build --wait
python3 tests/smoke/compose.py
python3 tests/smoke/imports.py
python3 tests/smoke/reconciliation.py
set -a
. ./.env
set +a
export LEDGERLENS_TEST_CONNECTION="Host=127.0.0.1;Port=${LEDGERLENS_DB_PORT:-5433};Database=ledgerlens;Username=ledgerlens_runtime;Password=${LEDGERLENS_RUNTIME_PASSWORD};Timeout=5"
export LEDGERLENS_TEST_MIGRATOR_CONNECTION="Host=127.0.0.1;Port=${LEDGERLENS_DB_PORT:-5433};Database=ledgerlens;Username=ledgerlens_migrator;Password=${LEDGERLENS_MIGRATOR_PASSWORD};Timeout=5"
export LEDGERLENS_TEST_OWNER_CONNECTION="Host=127.0.0.1;Port=${LEDGERLENS_DB_PORT:-5433};Database=postgres;Username=ledgerlens_owner;Password=${POSTGRES_PASSWORD};Timeout=5"
dotnet test LedgerLens.slnx --configuration Release --no-build --filter "Category=PostgreSQL"
dotnet tool restore
dotnet tool run dotnet-ef migrations has-pending-model-changes --no-build --configuration Release \
  --project src/backend/LedgerLens.Infrastructure --startup-project src/backend/LedgerLens.Api
dotnet package list --project LedgerLens.slnx --no-restore --include-transitive --vulnerable
npm --prefix src/web audit --audit-level=high
```

For a Chromium check of upload, preview, confirmation, and source inspection, install the Playwright browser without system changes and run the browser option against that same local test application.

```sh
(cd src/web && npx --no-install playwright install chromium --only-shell)
for suite in imports reconciliation investigation marketplace reporting; do
  docker compose restart app
  docker compose up -d --wait
  case "$suite" in
    imports|reconciliation) python3 "tests/smoke/$suite.py" --browser || break ;;
    *) python3 "tests/smoke/$suite.py" || break ;;
  esac
done
docker compose restart app
docker compose up -d --wait
python3 tests/smoke/investigation.py --advanced
docker compose restart app
docker compose up -d --wait
python3 -B tests/smoke/authentication.py
```

The [M8 benchmark report](BENCHMARKS.md) includes commands for the seeded engine comparisons and separate PostgreSQL and HTTP measurements.

M9 is complete for the owner-approved, synthetic-data portfolio scope using default PostgreSQL Alpine. Its evidence covers security hardening, automated regression and scanner results, authenticated passive ZAP and agent-assisted functional security checks. Authenticated active DAST, owner-led manual assessment, independent third-party assessment and production-topology checks are deferred. Production readiness remains unverified. [Assessment and reproduction commands](SECURITY_ASSESSMENT.md) · [Future security assurance](ROADMAP.md#future-security-assurance) · [HTTPS and Data Protection settings](../SECURITY.md#deployment-settings)

Run all smoke checks and PostgreSQL tests against a disposable local Compose instance. Integration tests create synthetic rows that persist until the test database is retired. The populated-M4 upgrade test creates and drops its own temporary database using the local Compose owner connection. The smoke check queries PostgreSQL, verifies the served frontend, briefly stops the database to test the health contract, and restarts it. CI also uses [Gitleaks](https://github.com/gitleaks/gitleaks) to scan Git history and the checked-out files. To scan an uncommitted local worktree, copy only the files intended for Git into a temporary directory.

```sh
scan_dir=$(mktemp -d)
git ls-files --cached --others --exclude-standard -z |
  tar --null -T - -cf - |
  tar -xf - -C "$scan_dir"
gitleaks git --redact --log-opts=--all .
gitleaks dir --redact "$scan_dir"
rm -rf -- "$scan_dir"
```

## Troubleshooting

- If Compose cannot reach the engine, inspect `docker context show` and `docker info`. In rootless mode select the context or socket for your user daemon.
- If a port is occupied, update the corresponding value in `.env` and restart the local stack. The Vite proxy targets the local API at port 5080.
- If liveness is healthy and readiness returns 503, check `docker compose ps` and the application/database logs. Confirm that the API connection settings match the running database. An existing volume retains the passwords used to initialize it. Reuse those values or create a fresh isolated Compose project with separate ports for a clean installation.
- The local application container can log an optional `libgssapi_krb5.so.2` warning. Verify readiness to check the password-authenticated connection. [Npgsql 10 release notes](https://www.npgsql.org/doc/release-notes/10.0.html)
- Restore the pinned SDK and the Node version in `.nvmrc` when a locked dependency install fails. Regenerate lockfiles as part of an intentional dependency change.

See [architecture](ARCHITECTURE.md), [security policy](../SECURITY.md), and [license](../LICENSE).

### Rootless Docker build networking

If rootless BuildKit cannot resolve package registries while the host can, store the following temporary override outside the repository. It applies host networking to the build steps. The running services use the default loopback ports and Compose network.

```yaml
services:
  db:
    build:
      network: host
      entitlements: [network.host]
  app:
    build:
      network: host
      entitlements: [network.host]
```

```sh
docker compose -f compose.yaml -f /path/to/build-network.yaml build
docker compose up --wait
```

For the synthetic demo, set `LEDGERLENS_BUILD_OVERRIDE=/path/to/build-network.yaml` when running `setup` or `start --build`. The demo still starts services using the base Compose file.

## Direct HTTPS on loopback

Run against the isolated Alpine database after applying the migrations. Build the web bundle first if you want to open the full UI. The commands below copy it into a disposable published app directory. They use the `ConnectionStrings__LedgerLens` value from the [host development setup](#develop-outside-the-application-container).

```sh
umask 077
tls_dir=$(mktemp -d)
openssl req -x509 -newkey rsa:3072 -nodes -days 2 -sha256 \
  -subj '/CN=localhost' -addext 'subjectAltName=DNS:localhost' \
  -keyout "$tls_dir/local.key" -out "$tls_dir/local.pem"
openssl rand -hex 24 > "$tls_dir/pfx-password"
openssl pkcs12 -export -in "$tls_dir/local.pem" -inkey "$tls_dir/local.key" \
  -out "$tls_dir/local.pfx" -passout "file:$tls_dir/pfx-password"
dotnet publish src/backend/LedgerLens.Api -c Release --no-restore -o "$tls_dir/app"
mkdir -p "$tls_dir/app/wwwroot"
cp -R src/web/dist/. "$tls_dir/app/wwwroot/"
(
  cd "$tls_dir/app"
  ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_URLS=https://127.0.0.1:5443 \
    Kestrel__Certificates__Default__Path="$tls_dir/local.pfx" \
    Kestrel__Certificates__Default__Password="$(cat "$tls_dir/pfx-password")" \
    LedgerLens__DataProtection__KeyDirectory="$tls_dir/keys" \
    LedgerLens__DataProtection__CertificatePath="$tls_dir/local.pfx" \
    LedgerLens__DataProtection__CertificatePasswordFile="$tls_dir/pfx-password" \
    dotnet LedgerLens.Api.dll
)
```

From another terminal, use `curl --cacert /path/to/local.pem https://localhost:5443/health/ready` with the certificate generated above. For browser verification trust only this disposable certificate in a local test profile. Store the private key, PFX, password and key ring outside Git. [Secure cookie and deployment settings](../SECURITY.md#deployment-settings)
