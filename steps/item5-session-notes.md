# Item 5 Session Notes: Load Testing & Observability

Branch: `item-5`. Scope: local only, no Azure, no cost.

## Done in this session
- Read the master plan and `steps/item5-handoff.md`.
- Agreed how to handle the open Item 4 gaps (no code fixes; they are out of scope):
  - Relay delay (up to about 2 s with the flag on): accepted, and reported as a separate "time to image" number.
  - Processed outbox rows are never deleted: `OutboxMessages` is cleared before each run.
  - A failing outbox row blocks the relay batch: checked after each flag-on run. Unprocessed rows make the run invalid.
  - `traceparent` not yet seen in the Aspire Dashboard: manual check with one request, before any load run.
- Findings that shaped the tooling:
  - `DistributedTicketRendering` is `true` in `appsettings.json` and `appsettings.Development.json`, so the local profile runs flag-on by default.
  - The flag can be switched without code changes by setting the env var `FeatureManagement__DistributedTicketRendering=false` before `local\start-local.ps1`.
  - Locally the API uses `LocalDevAuthenticationHandler`, so no token is needed for `POST api/Ticket/Purchase`.
- Created `loadtest/AsyncTickets.LoadTest/` (console runner, builds with 0 warnings and 0 errors, not part of `AsyncTickets.sln`):
  - Fires N (default 450) concurrent purchases with unique users against the first upcoming concert.
  - Reports status counts, throughput, and response time p50/p95/max.
  - Polls `api/Ticket/ForUser/{userId}` until every ticket has an image, then reports time to image p50/p95/max.
- Created `loadtest/run-load-test.ps1 -Label flag-on|flag-off`:
  - Clears `OutboxMessages` before the run and checks the outbox after it.
  - Flag-on: exit code 3 if any rows stay unprocessed. Flag-off: warns if outbox rows exist.
  - The script parses without errors but has not been run yet.
- No application code, Bicep or config was changed.

## Left to do
1. Run the local profile and confirm the script works (SQL container lookup, `.env` password, `sqlcmd` path). Fix any problems.
2. Check one end-to-end trace in the Aspire Dashboard (http://localhost:18888) after one flag-on purchase: web app, API, Service Bus publish, renderer, completion. If it is split, investigate and fix before the load runs.
3. Flag-on run: `.\loadtest\run-load-test.ps1 -Label flag-on`.
4. Restart with `$env:FeatureManagement__DistributedTicketRendering='false'`, then run `.\loadtest\run-load-test.ps1 -Label flag-off`.
5. Write the comparison (response time, throughput, errors, time to image) in `docs/` (for example `docs/item5-load-test-comparison.md`).
6. Update Item 5 status in the master plan (`steps/AsyncTickets Project Master Plan.md`) from NOT STARTED to COMPLETE.

## Notes
- Possible issue to watch: 450 concurrent requests may exceed local SQL or API capacity in the flag-off run. That is part of the comparison, so record it, do not tune it away.
- Not covered by the script: dead-letter depth. Check it manually if the outbox check looks fine but images do not all arrive.
