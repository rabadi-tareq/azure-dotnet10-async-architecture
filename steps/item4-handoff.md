# Item 4 Hand-off: Service Bus & Runtime Reliability Hardening

## Start here
Read `steps/AsyncTickets Project Master Plan.md` (Item 4 section) first. Then wait for the user's instruction.

## Goal
Understand and guard against application-level failure modes in the async ticket-rendering pipeline (API -> Service Bus request queue -> TicketRenderer -> Blob Storage -> Service Bus completion queue -> API).

**Azure session:** not needed. Local only, with the Docker Compose emulators (Azurite, Service Bus Emulator, SQL Server Linux, Redis, Aspire Dashboard).

**Done when:** each of the six failure modes has a passing local test or a documented, repeatable local procedure.

Infrastructure-level concerns (queue configuration, platform retries, operational tooling) are out of scope. Keep the local profile working.

## Failure modes to cover
1. **Poison message (undeserializable body):** already dead-lettered; keep the existing test passing.
2. **Render throws on a valid message:** message is retried and dead-lettered after `MaxDeliveryCount`; the failure is logged with the `MessageId`.
3. **Lock expires mid-render:** the handler tolerates redelivery of a message that is still being processed.
4. **Duplicate delivery:** the renderer is idempotent, using `MessageId` to avoid repeating work or sending a second completion message.
5. **Partial blob upload:** the blob is fully written before the message is completed, so no corrupt or partial image is ever visible to the API.
6. **Completion message fails to send after a successful render:** retried safely without re-rendering incorrectly.

## Current state (after Item 3)
- Items 1 (local Docker profile), 2 (Managed Redis, keyless) and 3 (security and IAM review) are COMPLETE.
- Item 3 changed only Bicep (see `docs/item3-security-hardening-summary.md`): removed Service Bus `listKeys` secrets and the unused SAS rule, and made storage default to no shared key and no public blob access. No application code changed, and nothing was deployed.
- Item 4 is C# and local test work. Start by reading the code in `src/AsyncTickets.TicketRenderer`, `src/AsyncTickets.Messaging` (Service Bus message bus code) and the API's render-request handling. Check which tests already exist (the poison-message test) before adding any.

## Working rules
- One issue at a time, minimal communication, make small decisions autonomously.
- Understand before changing: for each failure mode, explain the Azure behavior involved (lock duration, delivery count, dead-lettering, complete/abandon) before coding.
- Keep scope minimal: only what each failure mode requires. Ask before adding anything beyond that.
- Never break the local profile; any Azure-specific behavior must be configuration-driven.
- Do not deploy to Azure. Do not run or poll long-running local scripts (for example `local\start-local.ps1`); ask the user to run them and report problems.
- Terminal output requests to the user: one command at a time, append `2>&1 | clip`.
- Non-Markdown edits sometimes do not reach disk through the editor tools. Verify with a terminal check; if missing, write the file from the terminal.
- For deployment code, delete only what is contradictory or made dead by our own changes; flag anything that might be needed later instead of deleting it.
- Save notes in `steps/`; update Item 4's status in the master plan when done.
