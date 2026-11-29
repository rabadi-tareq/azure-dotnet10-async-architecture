# Item 5 Hand-off: Load Testing & Observability

## Start here
Read `steps/AsyncTickets Project Master Plan.md` (Item 5 section) first. Then wait for the user's instruction.

## Goal
Compare flag-off (synchronous rendering) and flag-on (`DistributedTicketRendering`, async Service Bus path) under about 400-500 concurrent ticket-purchase requests, and confirm one end-to-end distributed trace (HTTP, queue, worker) in the Aspire Dashboard.

**Azure session:** not needed. Local only, no deployment, no cost. KEDA scale-out stays conceptual.

**Done when:** flag-off and flag-on load test results are compared, and one end-to-end trace is confirmed in the Aspire Dashboard.

## Current state (after Item 4)
- Items 1-4 are COMPLETE. Item 4 changed C# only: explicit message settlement, lock renewal, stable MessageId, dead-letter handling, a transactional outbox with `TicketRenderOutboxRelay`, `DeadLetterQueueManager`, and four Service Bus emulator tests (all passing).
- With the flag on, the API saves the ticket and an `OutboxMessages` row in one transaction. The relay polls about every 2 seconds, so expect up to about 2 s of extra latency before the request is queued. Account for this when reading load results.
- Trace propagation (`traceparent`) across the queue was verified by an emulator test. Not yet seen in the Aspire Dashboard.
- Reading: `steps/item4-conceptual-summary.md`, `docs/outbox-walkthrough.md`, `docs/emulator-tests-guide.md`, `steps/item4-review-notes.md`.
- Known open gaps from Item 4 that can affect load runs: processed outbox rows are never deleted; a permanently failing outbox row blocks the relay batch; no max-attempts rule.

## Working rules
- One issue at a time, minimal communication, make small decisions autonomously.
- Keep load generation in CLI scripts (k6, PowerShell, or a small .NET console). Do not add load-test UI to the web app.
- Never break the local profile. Do not deploy to Azure.
- Do not run or poll long-running local scripts (for example `local\start-local.ps1`); ask the user to run them and report problems.
- Terminal output requests to the user: one command at a time, append `2>&1 | clip`.
- Editor tools may report success without writing to disk. After every file edit, verify with `Test-Path` and `Get-Item <file> | Select-Object Name, Length`; if missing or empty, write it from the terminal (see `.github/copilot-instructions.md`). The terminal rejects multi-line commands, so write in short chunks.
- Save notes in `steps/`; update Item 5 status in the master plan when done.
