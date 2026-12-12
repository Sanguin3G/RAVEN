# RAVEN Status

What works, what was last validated, and what is known to be missing. Earlier checkpoints are in the Git history of this file.

## Integrated

- **Research.** Registry-first identity resolution (MaSoThue before Gemini), provider-routed search (Brave, Exa) and crawling (Crawl4AI Local, Exa Contents), source review, acquisition and evidence storage. Research runs in an in-process background worker, one run at a time.
- **Profiles.** Immutable, evidence-backed Company Profile versions. Only explicit confirmation accepts a profile; targeted improvement and monitoring propose field-level changes for review.
- **Trust layer.** Quote grounding, registry facts that override the model, legal status, Vietnamese tax-code checksum, a namesake guard, and a rule-based Verification panel with no model involved. See [Architecture](ARCHITECTURE.md#verification-and-trust).
- **Spending.** Every structured Gemini call is recorded in a monthly ledger at list prices; an optional limit in Settings refuses further calls once reached. A refused or temporarily failed profile generation leaves the run at its evidence so it can be retried.
- **Investigations and Briefings.** Saved and managed (Exa Agent) research questions; Briefings built from them as immutable versions by a persisted background job. Neither changes the accepted profile.
- **Ask RAVEN.** Company-scoped, server-persisted conversations with citations, optional web search and Deep Research after confirmation, and optional speech input and read-aloud.
- **Workspace.** Dashboard review queue, archive, merge and permanent delete (Admin only), private ASP.NET Core Identity login with Admin and Researcher roles, and Admin-managed provider credentials encrypted with AES-256-GCM.
- **Packaging.** API and frontend Docker images, `backend/deploy/compose.yaml`, an optional private Cloud Run crawler adapter, and a curated seed loaded only with `RAVEN_SEED_DATABASE=true`.

## Accuracy

The [evaluation](../eval/README.md) of 11 Dec 2026 ran fresh research on 28 companies with live Brave, Crawl4AI and Gemini:

- 25 of 28 produced a profile. Of the facts stated, 111 were correct, 8 wrong (7%) and 51 left unknown. Gemini cost about $0.13.
- Identity: the right company first for 22, listed but not first for 1, missed for 3 (Vietjet Air, MoMo, Baemin), and foreign companies correctly kept out of the Vietnamese registry for 2.
- Wrong answers came from a representative office or subsidiary registry page taken for the parent (Vietjet Air, MoMo), a garbled legal name copied from page text (Vinamilk) and the older trungnguyen.com.vn domain instead of the current site (Trung Nguyên).
- No profile: Vạn Thịnh Phát ended on a Gemini 503 "high demand" error; Baemin Vietnam and Alphabet Inc. got no identity candidate, so research never started.
- After the run, discovery started searching the registry by tax code directly. That change has unit tests but has not been re-measured.

## Known limitations

- The evaluation answer set has not been reviewed by a second person (`humanReviewed: false` in `eval/companies.json`).
- Registry lookups cover Vietnam (MaSoThue) only. Foreign companies rely on search and the model's identity suggestion.
- Spend is estimated from Gemini's reported tokens and list prices and has not been reconciled with a Google invoice. Search, crawl and grounding charges are not counted.
- With the local crawler stopped, the System status check usually answers in 2 seconds but occasionally still takes 6.
- Ordinary Ask RAVEN turns are tied to the request: they can be stopped but do not continue in the background. Briefings reuse saved material and do not search again.
- Gemini Live and TTS were not tested against the live provider. Browser speech depends on the browser and device.
- No live deployment has been performed; deployed smoke is an acceptance step for whichever host is chosen. SQLite hosting needs a persistent volume and a single API instance.
- Vector retrieval, embeddings and MCP are not implemented.

## Security

- A Google Maps browser key exists in repository history. Rotate it and restrict it to the Maps Embed API and RAVEN's origins. Production reads the key from authenticated runtime config.
- Set `RAVEN_CREDENTIAL_MASTER_KEY` (Base64, 32 bytes) before storing provider credentials in the workspace. Without it, credential storage is disabled and environment keys still work.

## Latest validation

11 Dec 2026, branch `refactor/review-pass`, not yet merged:

- Backend Release: 410/410 tests passed; the 3 live evaluation tests are explicit and were skipped. EF reports no pending model changes after `RepairMergedProfileSnapshots`.
- Frontend: 119/119 tests across 23 files passed. Production build passed; the main chunk is 384 kB after route-level code splitting.
- A fresh copy of the bundled seed started with the repair migration, and FPT Information System showed its accepted profile again (it had been hidden since a merge).
- README screenshots were taken from that copy in Edge at 1440 × 900.
- Not run: a GitHub Actions run of this branch.

## Compatibility

Historical migrations are unchanged. Legacy provider identifiers are normalized when settings are read, and older research and profile records stay readable.
