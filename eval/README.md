# Accuracy evaluation

`companies.json` holds 28 hand-checked companies: 22 active Vietnamese companies, 4 closed or inactive ones, and 2 foreign companies that have no Vietnamese registration. Each entry lists the tax code, legal and English names, registry status, province, founding years and website that a correct profile would give. Every registry fact links to the MaSoThue page it was read from. Entries stay `humanReviewed: false` until a person has checked them.

The scorer (`backend/tests/Raven.Api.Tests/Evaluation`) marks every produced field as correct, wrong, or left unknown. Leaving a field unknown is acceptable. A wrong value is what matters, including any Vietnamese tax code or status given for a foreign company, which can only come from a namesake or be invented. Its unit tests run with the normal test suite.

## Running it live

The live runs call a running API with real providers, so they are explicit tests that never run in CI. Start the API with provider keys configured (see `docs/DEVELOPMENT.md`), set a spending limit in Settings, then from `backend`:

```powershell
$env:RAVEN_EVAL_EMAIL = "<workspace user>"
$env:RAVEN_EVAL_PASSWORD = "<password>"
# optional: $env:RAVEN_EVAL_API = "http://localhost:5180"; $env:RAVEN_EVAL_ONLY = "Masan Group,Uber Vietnam"
dotnet test --solution Raven.sln -c Release --filter-class "*LiveAccuracyEvaluation" --filter-method "*Identity" --explicit only
```

| Method | What it does | Cost |
|---|---|---|
| `Identity` | Resolves each name and checks whether the right registry entry comes first. | One search per name, plus a Gemini call when the registry has no exact match. |
| `Existing` | Scores accepted profiles already in the database (the demo seed). | None. |
| `Full` | Researches each company as a careful user would: picks the right identity when offered, acquires the recommended sources, generates a profile. Creates companies. | Searches, crawls and one or more Gemini calls per company. |

Each run writes `results/<date>-<method>.md`.

## Results so far

| Run | Outcome |
|---|---|
| [Identity, before fixes](results/2026-12-11-identity-before.md) | Right company first for 21 of 28 |
| [Identity](results/2026-12-11-identity.md) | Right company first for 22 of 28; 3 missed |
| [Existing](results/2026-12-11-existing.md) | 4 seeded profiles: 9 correct, 3 wrong, 11 unknown |
| [Full](results/2026-12-11-full.md) | 25 of 28 profiles; 111 correct, 8 wrong (7% of answers), 51 unknown; about $0.13 of Gemini |
