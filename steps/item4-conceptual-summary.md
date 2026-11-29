# Item 4 Conceptual Summary: What Was Done and Why

Audience: the repo owner, who wants to understand the ideas behind the changes before reading the code.
Detailed per-failure-mode table: `item4-review-notes.md`.

---

## 1. The problem in one picture

```
User reserves ticket
  -> API saves ticket in SQL            (1)
  -> API publishes "render request"     (2)  to Service Bus request queue
  -> TicketRenderer picks it up         (3)
  -> renders PNG, uploads to Blob       (4)
  -> publishes "render complete"        (5)  to completion queue
  -> API picks it up, saves image name  (6)
```

The upstream sample works when everything succeeds. Every arrow can fail, and a message broker adds its own behaviors (retries, locks, duplicates). Item 4 asks: **what happens when things go wrong, and can we prove the system copes?**

---

## 2. Key concepts

* **Queue and message:** the API drops a message in a queue; a worker takes it later. Neither side waits for the other.
* **Peek-lock:** a worker receiving a message does not remove it. The broker *locks* it for a period (e.g. 1 minute). The worker then reports the outcome:
  * **Complete** = done, delete it.
  * **Abandon** = failed, make it available again (retry).
  * **Dead-letter** = give up, move it to a side queue (the DLQ) for humans to inspect.
  * If the worker does nothing until the lock expires, the broker makes the message available again.
* **MaxDeliveryCount:** after N failed deliveries the broker dead-letters the message itself, so one bad message cannot loop forever.
* **At-least-once delivery:** a message is delivered *at least* once, never "exactly once". Duplicates can happen.
* **Idempotent consumer:** handling the same message twice gives the same result as handling it once. This is the standard answer to at-least-once delivery.
* **Poison message:** a message that can never be processed (e.g. corrupt JSON). It must go to the DLQ rather than retry forever.
* **Dual write problem:** two actions (write to the DB, send to a queue) cannot be made atomic together. If the process dies between them, one happened and the other did not.
* **Transactional outbox:** the fix. Write a "please send this message" record in the *same database transaction* as the business data, and let a background process send it later.

---

## 3. Gaps found in the original code and what was done

| # | Gap in the original sample | What was done | Concept |
| :-- | :-- | :-- | :-- |
| 1 | **Silent failure.** A failed render returned `null`; the message was auto-completed, so the failure vanished and the ticket never got an image. | Renderer now **throws**. Invalid data throws `PermanentMessageFailureException` (dead-lettered at once). Transient errors (e.g. storage failure) throw normally (retried). | Fail loudly; permanent vs. transient |
| 2 | **Implicit settlement.** The SDK auto-completed messages. | Explicit settlement: complete on success, abandon on transient failure, dead-letter on permanent failure or bad JSON. Logs include MessageId and delivery count. | Peek-lock settlement |
| 3 | **Lock expiry.** A slow render could lose its lock and the broker would hand the message to someone else mid-work. | Lock auto-renewal set explicitly to 10 minutes. A lost lock is logged and tolerated (the broker redelivers). | Lock renewal |
| 4 | **Duplicate delivery** had no defined behavior. | Made safe: the completion message **reuses the request's MessageId**, rendering overwrites the same blob, the API sets the same image name. | Idempotent consumers |
| 5 | **Partial blob upload.** Unclear whether a half-written image could be reported as complete. | Verified ordering: the completion message is published only **after** the upload finishes. A failed upload publishes nothing and the request is retried. | Ordering guarantees |
| 6 | **Completion send fails** after a successful upload. | Handler throws, request is retried and re-rendered, producing the same completion message. Cost: one redundant render. | Retry plus idempotency |
| 7 | **No stable message identity.** MessageId was never set (logs showed "(null)"). | Messages carry a MessageId (`IIdentifiedMessage`) that is set on the Service Bus message. | Traceability |
| 8 | **Dual write in the API.** Saving the ticket and publishing the request were separate steps; a crash or broker outage in between left a ticket that was never rendered. | **Transactional outbox.** Ticket and `OutboxMessage` row are saved in one transaction. `TicketRenderOutboxRelay` publishes pending rows and marks them processed. If the broker is down, rows stay pending and are retried. | Outbox pattern |
| 9 | **No way to handle dead-lettered messages.** | `DeadLetterQueueManager`: list dead-lettered messages with reason, and resubmit them to the queue. | Operability |
| 10 | **Unverified distributed tracing** (the master plan claims `traceparent` is carried across the queue). | Reviewed configuration and added a test showing the consumer's trace connects to the publisher's. It passed; no fix needed. | Observability |

---

## 4. How it was proven

* **Unit tests (fakes):** processor settlement, handler behavior, upload-before-completion ordering, outbox staging and relay. They run anywhere.
* **Emulator tests** (`tests/AsyncTickets.Messaging.EmulatorTests`): run against the real Service Bus emulator, because only a real broker shows delivery counting, dead-lettering and lock expiry. They skip automatically when the emulator is not running. All four pass:
  1. Handler always throws -> retried, then dead-lettered after 3 deliveries.
  2. Lock expires -> message redelivered, stale lock cannot settle.
  3. Trace context flows from publisher to consumer.
  4. Dead-letter inspect and resubmit.
* **Manual end-to-end:** the full local flow with the distributed flag on produced the ticket image.

---

## 5. Open gaps (deliberately not done)

| Gap | Why it is open | Impact |
| :-- | :-- | :-- |
| **Duplicate renders and completions are tolerated, not prevented** (no dedupe store; queue duplicate detection off). | Idempotency makes them harmless; a dedupe store adds state. | Occasional wasted render work. |
| **Outbox relay can publish a row twice** (crash between publish and marking processed, or several API instances polling). | Same MessageId plus idempotent consumers make it harmless. | Rare duplicate message. |
| **Processed outbox rows are never cleaned up.** | Out of scope. | Table grows; a real system needs a retention job. |
| **No alerting on DLQ depth.** | Belongs with Azure Monitor work. | A dead-lettered ticket stays unnoticed until someone looks. |
| **DLQ resubmit is not exposed via API or UI.** | Kept minimal. | Usable only from code or tests. |
| **No poison-outbox handling.** A row that always fails to publish is retried forever and blocks later rows (the batch stops at the first failure). | Not needed for the demo. | A permanently bad row stalls the relay; production needs a max-attempts rule. |
| **API completion handler has no error callback.** | Pre-existing, outside the six failure modes. | Errors there are less visible than in the renderer. |
| **Outbox table is created by raw SQL in `Initialize()`** because the repo's EF migrations are stale and unused. | Replacing the schema approach is a larger change. | Schema changes are not versioned. |
| **Not verified in Azure.** Everything ran locally against emulators. | Azure verification costs money and is a separate profile. | Managed identity, RBAC and real Service Bus settings are untested for these changes. |
| **No load or failure-injection testing at scale.** | Not part of Item 4. | Throughput and recovery under load are unmeasured. |

---

## 6. Where to look in the code

| Concept | Location |
| :-- | :-- |
| Settlement, lock renewal, dead-lettering | `src/AsyncTickets.Messaging/ServiceBus/AzureServiceBusMessageBus.cs` |
| Permanent vs. transient failure | `src/AsyncTickets.Messaging/PermanentMessageFailureException.cs`, `src/AsyncTickets.TicketRenderer/Services/TicketRenderer.cs` |
| Stable MessageId | `src/AsyncTickets.Messaging/Messages/IIdentifiedMessage.cs`, `AzureServiceBusMessageSender.cs` |
| Completion reuses request id | `src/AsyncTickets.TicketRenderer/TicketRenderRequestMessageHandler.cs` |
| Outbox entity and table | `src/AsyncTickets.Web.CallCenter.Api/Services/SqlDatabaseConcertRepository/OutboxMessage.cs`, `ConcertDataContext.cs` |
| Atomic staging | `TicketManagementService.cs`, `DistributedTicketRenderingService.cs` |
| Relay | `src/AsyncTickets.Web.CallCenter.Api/Services/TicketManagementService/TicketRenderOutboxRelay.cs` |
| Dead-letter tooling | `src/AsyncTickets.Messaging/ServiceBus/DeadLetterQueueManager.cs` |
| Emulator tests | `tests/AsyncTickets.Messaging.EmulatorTests/` |
