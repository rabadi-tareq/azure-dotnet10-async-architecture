# Transactional Outbox Walkthrough

Audience: the repo owner. Explains the outbox added in Item 4: the problem, the flow, the failure scenarios, and where each piece lives in the code.
Related: `steps/item4-conceptual-summary.md`, `steps/item4-review-notes.md`.

---

## 1. The problem: the dual write

When the API reserves a ticket, it must do two things:

1. Save the ticket in SQL.
2. Ask the renderer to draw the image (publish a message to Service Bus).

SQL and Service Bus cannot share one transaction. Whatever order you pick, a crash between the two leaves the system inconsistent:

| Order | Crash between the steps | Result |
| :-- | :-- | :-- |
| Save, then publish | Ticket saved, message never sent | Ticket exists but never gets an image. Nobody notices. |
| Publish, then save | Message sent, ticket not saved | Renderer works on a ticket that does not exist. |

The same happens if the broker is simply down at publish time. The original sample used "save, then publish", so it had the first failure mode.

## 2. The fix: write the intent, not the message

Instead of publishing directly, the API writes a row in an `OutboxMessages` table **in the same SQL transaction** as the ticket. Either both rows exist or neither does. A background service later reads the pending rows and publishes them.

```
        ONE SQL TRANSACTION
  +------------------------------------------+
  | INSERT Ticket                            |
  | INSERT OutboxMessage (ProcessedUtc=NULL) |
  +------------------------------------------+
                    |  (later, asynchronous)
                    v
      TicketRenderOutboxRelay (polls ~2 s)
        1. SELECT pending rows, oldest first (max 20)
        2. load the ticket with Concert, User, Customer
        3. publish TicketRenderRequestMessage
           (MessageId = OutboxMessage.Id)
        4. set ProcessedUtc, increment Attempts
                    |
                    v
        Service Bus request queue -> TicketRenderer
```

The guarantee changes from "might silently lose the request" to "the request is delivered at least once, eventually".

## 3. The table

`OutboxMessages` (entity `OutboxMessage`):

| Column | Meaning |
| :-- | :-- |
| `Id` (Guid) | Identity of the request. Reused as the Service Bus `MessageId` and as the request id the renderer echoes in its completion message. |
| `TicketId` | Ticket to render (foreign key to `Tickets`). |
| `CreatedUtc` | Used to publish in creation order. |
| `ProcessedUtc` | `NULL` = still pending. Set when the publish succeeded (or the ticket no longer exists). |
| `Attempts` | Number of publish tries. |
| `LastError` | Last publish error text (max 1000 chars), cleared on success. |

An index on `ProcessedUtc` keeps the "find pending rows" query cheap.

**How the table gets created:** the repo's EF migrations are stale and not applied; the schema comes from `Database.EnsureCreated()`. `EnsureCreated` does nothing when the database already has tables, so `ConcertDataContext.Initialize()` also runs an idempotent `IF OBJECT_ID(...) IS NULL CREATE TABLE` statement on SQL Server. The in-memory test database builds the table from the model.

## 4. Step by step in the code

1. **Staging.** `TicketManagementService.ReserveTicketsAsync` adds the new tickets and asks the rendering service `TryStageTicketImageRequest(ticket)` for each one. The distributed service adds an `OutboxMessage` and returns `true`. The local and mock services return `false`, so for them the old path (`CreateTicketImageAsync` after saving) still runs.
2. **Atomic save.** One `SaveChangesAsync()` writes tickets and outbox rows together. EF Core wraps it in a single transaction.
3. **Relay loop.** `TicketRenderOutboxRelay` (a `BackgroundService`) opens a DI scope, gets the `ConcertDataContext`, and calls `ProcessBatchAsync`. If rows were published it loops again immediately; if not, it sleeps about 2 seconds. It does nothing if no request queue name is configured.
4. **`ProcessBatchAsync`.** For each pending row, oldest first:
   * Ticket not found: mark the row processed with `LastError = "Ticket not found"`.
   * Publish succeeds: `Attempts++`, clear `LastError`, set `ProcessedUtc`.
   * Publish fails: `Attempts++`, store the error, **stop the batch**. The row stays pending and is retried on the next poll.
5. **Downstream.** From the queue onward nothing changed: the renderer renders, uploads the blob, and sends the completion message, which the API handler turns into the ticket's image name.

## 5. Failure scenarios

| Scenario | What happens | Outcome |
| :-- | :-- | :-- |
| API crashes after the commit, before any publish | Row is pending in SQL. The relay publishes it after restart. | No lost request. |
| Service Bus is down | Publish fails, row stays pending with `Attempts` and `LastError`. Retried every poll. | Delivered when the broker returns. |
| SQL transaction fails | Neither ticket nor outbox row is written. | No orphan message. |
| Relay crashes after publishing, before marking processed | Row is published again with the same `MessageId`. | Duplicate. Harmless: consumers are idempotent. |
| Two API instances run the relay | Both may publish the same row. | Same duplicate, harmless. |
| A row can never be published | Retried forever; the batch stops at the first failure, so it blocks rows behind it. | **Open gap.** Needs a max-attempts rule. |

## 6. Why duplicates are acceptable

The pipeline is **at-least-once plus idempotent**: the outbox row id is the request `MessageId`, the renderer reuses it for its completion message, re-rendering overwrites the same blob, and the completion handler sets the same image name again. Processing a request twice ends in the same state.

## 7. Trying it locally

With the local stack and all three apps running and `DistributedTicketRendering` enabled:

1. Reserve a ticket in the UI. The image should appear a few seconds later.
2. Query the local SQL container's `OutboxMessages` table. Processed rows have a `ProcessedUtc`; pending rows have `NULL`.
3. To see retry behavior, stop the Service Bus container, reserve a ticket, and watch the row stay pending with `Attempts` increasing and `LastError` set. Start the container again and the row is published on the next poll.

## 8. Known limits

* Processed rows are never deleted (a real system needs a retention job).
* No max-attempts or dead-lettering for outbox rows.
* Polling adds up to about 2 seconds of latency before the request is queued.
* Raw SQL creates the table for existing databases, so the schema is not versioned.

## 9. Where to look

| Piece | File |
| :-- | :-- |
| Entity | `OutboxMessage.cs` (API project) |
| Table, index, creation SQL | `ConcertDataContext.cs` |
| Staging contract | `ITicketRenderingService.cs` (`TryStageTicketImageRequest`) |
| Staging implementation | `DistributedTicketRenderingService.cs` |
| Atomic save | `TicketManagementService.cs` (`ReserveTicketsAsync`) |
| Relay | `TicketRenderOutboxRelay.cs` |
| Registration | `ServiceCollectionExtensions.cs` |
| Tests | API test project (`DistributedTicketRenderingServiceTests`, `TicketRenderOutboxRelayTests`) |
