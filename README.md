# LedgerLens

LedgerLens is an open-source financial reconciliation and discrepancy investigation project for synthetic TRY data. The repository currently provides the application foundation and a local workspace that reports live API and PostgreSQL status. See the [current verification record](docs/PROGRESS.md) and the [approved plan](docs/PLAN.md).

## Run locally

Install [Docker Engine and the Compose plugin](https://docs.docker.com/engine/install/ubuntu/), or use the official [rootless Docker instructions](https://docs.docker.com/engine/security/rootless/) if your host supports them. Confirm the engine and plugin with `docker version` and `docker compose version`. Compose supplies PostgreSQL 18.

```sh
cp .env.example .env
```

Set `POSTGRES_PASSWORD` in `.env` to a locally generated hexadecimal value from `openssl rand -hex 24`. Keep the local settings file private.

```sh
docker compose config --quiet
docker compose up --build --wait
```

Open [the local workspace](http://127.0.0.1:8080). The default API port is 8080 and PostgreSQL is published on port 5433. Both bind to loopback. Configure alternative ports in `.env` if needed. `docker compose down` stops the stack and retains the database volume.

### Develop outside the application container

Use [.NET SDK 10.0.404](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) and [Node.js 24.22.3 LTS](https://nodejs.org/en/blog/release/v24.22.3/) with its bundled npm. Install Node.js from the official archive or use the pinned `.nvmrc` version with an existing version manager. Python 3 is required only for the Compose smoke check.

Start the database and the API from the repository root.

```sh
docker compose up -d --wait db
set -a
. ./.env
set +a
export ConnectionStrings__LedgerLens="Host=127.0.0.1;Port=${LEDGERLENS_DB_PORT:-5433};Database=ledgerlens;Username=ledgerlens;Password=${POSTGRES_PASSWORD};Timeout=3"
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/backend/LedgerLens.Api --no-launch-profile --urls http://127.0.0.1:5080
```

In a second terminal, run the Vite server and open the URL it prints.

```sh
npm --prefix src/web ci
npm --prefix src/web run dev
```

The API exposes [liveness](http://127.0.0.1:5080/health/live), [readiness](http://127.0.0.1:5080/health/ready), and the [development OpenAPI document](http://127.0.0.1:5080/openapi/v1.json). Readiness performs a PostgreSQL query and returns HTTP 503 when the database cannot be queried.

## Verification

```sh
dotnet restore LedgerLens.slnx --locked-mode
dotnet build LedgerLens.slnx --configuration Release --no-restore
dotnet test LedgerLens.slnx --configuration Release --no-build
npm --prefix src/web ci
npm --prefix src/web run lint
npm --prefix src/web run typecheck
npm --prefix src/web run build
docker compose config --quiet
docker compose up --build --wait
python3 tests/smoke/compose.py
dotnet package list --project LedgerLens.slnx --no-restore --include-transitive --vulnerable
npm --prefix src/web audit --audit-level=high
```

Run the smoke check only against a disposable local Compose instance. It queries PostgreSQL, verifies the served frontend, briefly stops the database to test the health contract, and restarts it. CI also uses [Gitleaks](https://github.com/gitleaks/gitleaks) to scan Git history and the checked-out files. To scan an uncommitted local worktree, copy only the files intended for Git into a temporary directory.

```sh
scan_dir=$(mktemp -d)
git ls-files --cached --others --exclude-standard -z |
  tar --null -T - -cf - |
  tar -xf - -C "$scan_dir"
gitleaks dir --redact "$scan_dir"
```

## Troubleshooting

- If Compose cannot reach the engine, inspect `docker context show` and `docker info`. In rootless mode select the context or socket for your user daemon.
- If a port is occupied, update the corresponding value in `.env` and restart the local stack. The Vite proxy targets the local API at port 5080.
- If liveness is healthy and readiness returns 503, check `docker compose ps` and the application/database logs. Confirm that the API connection settings match the running database. An existing PostgreSQL volume retains the password used to initialize it.
- The local application container can log an optional `libgssapi_krb5.so.2` warning. Verify readiness to check the password-authenticated connection. [Npgsql 10 release notes](https://www.npgsql.org/doc/release-notes/10.0.html)
- Restore the pinned SDK and the Node version in `.nvmrc` when a locked dependency install fails. Regenerate lockfiles as part of an intentional dependency change.

See [architecture](docs/ARCHITECTURE.md), [security policy](SECURITY.md), and [license](LICENSE).
