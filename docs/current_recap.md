# Current Recap

**Position: Item 5 (load testing and observability), early and in progress.** Items 1–4 are COMPLETE in the master plan. The plan still says Item 5 is "NOT STARTED", but that is stale.

## What the staged changes do (21 files)

- **Item 5 tooling:**
  - Adds `loadtest/AsyncTickets.LoadTest`, a console runner. It fires about 450 concurrent purchases and reports status counts, throughput, response-time percentiles, and time-to-image.
  - Adds `loadtest/run-load-test.ps1 -Label flag-on|flag-off`, which clears and checks the outbox around each run. The notes say the script parses but has not been run yet.
- **Audit remediations (API, Web, TicketRenderer):**
  - The flag-off path now works locally. `LocalTicketRenderingService` uses the Azurite connection string when no `Uri` is set.
  - Blob registration prefers `Uri` plus credential over a connection string.
  - `App:UseLocalEmulators` is guarded to Development only.
  - `IntermittentErrorRequestMiddleware` is registered only in Development.
  - The outbox relay skips rows after 10 attempts and deletes processed rows after 7 days.
  - The Web→API retry is disabled for unsafe HTTP methods (e.g. POST) and has a 60 s total timeout.
  - The dead renderer HTTP resilience handler, unused config keys and the `JwtBearer` package are removed.
  - `Api/Program.cs` and `Web/Program.cs` honor `AZURE_CLIENT_ID`.
- **Housekeeping:**
  - Adds `docs/ARCHITECTURE-AUDIT.md`.
  - Moves the item 3 and 4 notes from `steps/` to `docs/`.
  - Adds `steps/item5-session-notes.md` and `steps/MarkdownFile1.md`.
  - Adds the empty `docs/_remediation.tmp.txt`, which looks like a stray file.

## Remaining for Item 5 (from the session notes)

1. Run the local profile and fix any problems with the script (SQL container lookup, `.env` password, `sqlcmd`). Also confirm the Docker profile sets `ASPNETCORE_ENVIRONMENT=Development`, since the new guard throws otherwise.
2. Check one end-to-end trace in the Aspire Dashboard (web → API → Service Bus → renderer → completion).
3. Run the flag-on load test, then the flag-off one.
4. Write `docs/item5-load-test-comparison.md`.
5. Mark Item 5 COMPLETE in the master plan.

## Still open from the audit (not scheduled)

- Messaging library and `AzureSearchConcertSearchService` still use a bare `DefaultAzureCredential`.
- The forwarded-headers question behind Front Door still needs a decision.
- PII in the bus payload.
- Health-endpoint consistency.
- The `item4-handoff.md` idempotency wording (D4).
- Nothing has been verified in Azure for Item 4.

## Before committing

Consider deleting `docs/_remediation.tmp.txt` and `steps/MarkdownFile1.md`. `MarkdownFile1.md` was not opened, so it is assumed to be a scratch file.
