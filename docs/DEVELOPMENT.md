# RAVEN Development

How to run, configure and test RAVEN. How it works is in [ARCHITECTURE.md](ARCHITECTURE.md).

## Requirements

.NET 10 SDK, Node.js 26, Docker Engine and Git. Live research also needs server-side keys for Brave (or Exa) and Gemini, and a Crawl4AI token if you run the local crawler.

## Run locally

From the repository root, start the crawler (optional: Exa Contents can fetch pages instead):

```powershell
docker compose up -d crawl4ai
```

Create the first Admin once, before the first start against an empty database. Bootstrap runs only while there are no users and never overwrites an account. The password needs 12+ characters with upper and lower case, a digit and a symbol.

```powershell
# from backend; replace the placeholders locally and never commit the values
dotnet user-secrets set RAVEN_BOOTSTRAP_ADMIN_EMAIL "admin@example.com" --project src/Raven.Api
dotnet user-secrets set RAVEN_BOOTSTRAP_ADMIN_PASSWORD "<strong temporary password>" --project src/Raven.Api
```

Start the API from `backend` and the frontend from `frontend`:

```powershell
dotnet run --project src/Raven.Api --launch-profile http
```

```powershell
npm install
npm run dev
```

Open `http://localhost:5173` and sign in. The API listens on `http://localhost:5180`; in development it serves the endpoint reference at `/openapi/v1.json`. Add Researcher accounts under **Settings → Workspace access**.

To start with the curated demo companies instead of an empty workspace, set `RAVEN_SEED_DATABASE=true` before the first start; it copies `backend/src/Raven.Api/seed/raven.seed.db` only when no database exists yet.

## Configuration

Secrets live in environment variables or user secrets on the server, never in the browser, `ResearchEvents`, telemetry, or Git. RAVEN does not load `.env` files.

| Capability | Variables |
| --- | --- |
| Brave Search | `BRAVE_SEARCH_API_KEY` |
| Exa Search, Contents and Agent | `EXA_API_KEY` |
| Gemini | `GEMINI_API_KEY` (models are chosen per role in Settings) |
| Crawl4AI | `CRAWL4AI_LOCAL_BASE_URL`, `CRAWL4AI_API_TOKEN`; `CRAWL4AI_CLOUD_RUN_AUDIENCE` for a private Cloud Run crawler |
| Google Maps Embed (browser-visible) | `GOOGLE_MAPS_EMBED_API_KEY` |
| SQLite | `ConnectionStrings__Raven` (default `backend/src/Raven.Api/raven.db`) |
| First Admin | `RAVEN_BOOTSTRAP_ADMIN_EMAIL`, `RAVEN_BOOTSTRAP_ADMIN_PASSWORD` |
| Workspace credential encryption | `RAVEN_CREDENTIAL_MASTER_KEY` (Base64 of 32 random bytes) |
| Starter data and demo notice | `RAVEN_SEED_DATABASE=true`, `RAVEN_DEMO_MODE=true` |

An Admin can also enter provider keys under **Settings → Provider credentials**. They are stored AES-256-GCM encrypted in SQLite and need the master key; without it the API keeps using the environment keys and refuses to store new ones. Losing the master key makes stored overrides unreadable, so back it up apart from the database. To create one:

```powershell
$keyBytes = [byte[]]::new(32)
[Security.Cryptography.RandomNumberGenerator]::Fill($keyBytes)
dotnet user-secrets set RAVEN_CREDENTIAL_MASTER_KEY ([Convert]::ToBase64String($keyBytes)) --project src/Raven.Api
```

The Google Maps key is deliberately sent to the browser: restrict it to the Maps Embed API and RAVEN's origins in Google Cloud.

Set a monthly AI spending limit under **Settings → AI & models** before live use.

## Database

SQLite is the source of record. API startup applies EF Core migrations and switches the file to WAL mode. Never rewrite a committed migration.

```powershell
# from backend
dotnet ef migrations add <MigrationName> --project src/Raven.Api --startup-project src/Raven.Api
```

`backend/DemoSeed` rebuilds the public seed from a reviewed allowlist (`backend/DemoSeed/demo-selection.json`). It reads the source database read-only, removes everything not allowlisted, strips users and credentials, validates the result and refuses to overwrite outputs:

```powershell
dotnet run --project backend/DemoSeed -- --inventory <source.db>
dotnet run --project backend/DemoSeed -- --source <source.db> --manifest backend/DemoSeed/demo-selection.json --output backend/raven.demo.db --public-seed backend/src/Raven.Api/seed/raven.seed.db
```

## Tests and checks

CI (`.github/workflows/ci.yml`) runs these on pull requests and pushes to `main`, plus a container build and smoke test. None need provider keys.

```powershell
# from backend
dotnet test --solution Raven.sln -c Release
```

```powershell
# from frontend
npm test
npm run build
```

Tests use fakes or fixtures for Search, Crawl, AI and speech. Browser end-to-end checks run in Microsoft Edge:

```powershell
# from frontend
npx playwright test --project=msedge
```

The accuracy evaluation against 28 hand-checked companies is an explicit, opt-in live run; see [eval/README.md](../eval/README.md).

## Deployment

The API and frontend ship as containers; see [backend/deploy/README.md](../backend/deploy/README.md) for Compose, persistent storage, secrets, TLS and backups. The frontend container proxies `/api` to `RAVEN_API_ORIGIN`, so cookies stay same-origin. Background research, monitoring and Briefing workers run inside the API process: run one API instance and keep it running, and treat a scale-to-zero host such as Cloud Run as a resettable demo.

## Git workflow

Use `main` plus short-lived feature branches and small pull requests. Coordinate before changing shared contracts, `Program.cs`, frontend routing, Docker Compose, migrations or `STATUS.md`. Merge only when the relevant tests are green.
