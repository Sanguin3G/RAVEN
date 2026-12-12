# RAVEN

RAVEN researches a company from public sources and turns what it finds into a Company Profile you review before accepting. Every accepted fact keeps the sources it came from, and RAVEN leaves a field unknown rather than guessing.

![Company profile with its sources, coverage and Ask RAVEN](docs/images/company-profile.png)

## How it works

1. **Identify.** RAVEN looks the name up in the Vietnamese business registry before asking a model. A tax code or exact registry match settles the identity; a model is consulted only when the registry has no clear answer, and its pick is checked against the registry again.
2. **Discover and choose sources.** Search results are ranked by source type (official site, registry, directory, news) and you pick which ones to read.
3. **Generate.** Gemini drafts the profile from the acquired pages only. Each fact must quote a stored source; the legal name, tax code, legal status and registered address come straight from the registry page, not from the model.
4. **Review and confirm.** Nothing becomes an accepted profile until you confirm it. Later research proposes changes field by field.

![Research workflow](docs/images/research.png)

## Can you trust it?

Two layers check what the model writes:

- **Before review**, every fact must cite a quote that actually occurs in a stored source. An unsupported legal name, tax code, founding year or employee count is removed; other unsupported values are tagged *Unverified*. Where the model disagrees with the registry page, the registry wins and the conflict is shown for review.
- **On the profile**, a rule-based Verification panel checks the registry status, tax-code check digit, name match, operating history, domain age and independent coverage. No AI is involved; the panel flags risk such as a closed or namesake company, and passing it does not prove a company is genuine.

![Verification panel catching a namesake registry page](docs/images/verification.png)

**Measured accuracy** (December 2026, 28 companies, details in [eval](eval/README.md)): fresh research produced a profile for 25 of them. Of the facts it stated, 111 were correct and 8 wrong (7%); 51 were left unknown. Identity resolution picked the right company first for 22 of 28. The answer set was compiled from the registry and official sites and has not yet been reviewed by a second person.

Model calls are metered against Gemini's list prices, and an optional monthly limit stops new model calls once it is reached.

![Settings with model roles and the monthly AI spending limit](docs/images/settings-ai.png)

## Also in the workspace

- A dashboard of companies needing attention: sparse profiles, stale research, duplicates.
- Investigations and Briefings: saved research questions and reports built from them, kept apart from the accepted profile.
- Ask RAVEN: company-scoped chat that cites the accepted profile and its sources, with optional web search and speech.
- Monitoring and targeted profile improvement, both gated on your confirmation.

![Dashboard](docs/images/dashboard.png)

## Quick start

Install .NET 10, Node.js 26, Docker and Git. From the repository root:

```powershell
docker compose up -d crawl4ai
```

```powershell
cd backend
dotnet run --project src/Raven.Api
```

```powershell
cd frontend
npm install
npm run dev
```

The API listens on `http://localhost:5180` and the frontend on `http://localhost:5173`. Provider keys (Gemini, Brave or Exa, Crawl4AI) go in user secrets or environment variables, never in a committed file; see [Development](docs/DEVELOPMENT.md).

## Stack

React 19, Vite and TypeScript on the frontend; ASP.NET Core 10 minimal APIs, Entity Framework Core and SQLite on the backend. Search, crawl and AI calls sit behind mockable provider interfaces, so the tests run without keys or paid traffic.

## Documentation

- [Architecture](docs/ARCHITECTURE.md): how research, profiles, verification and chat fit together
- [Development](docs/DEVELOPMENT.md): setup, configuration, tests and deployment
- [Status](docs/STATUS.md): what is validated and the known limitations
- [Demo](docs/DEMO.md): a walkthrough with the bundled seed data
- [Accuracy evaluation](eval/README.md): the dataset, the scorer and past results
