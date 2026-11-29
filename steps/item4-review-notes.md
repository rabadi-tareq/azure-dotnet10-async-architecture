# Item 4 Review Notes: Service Bus & Runtime Reliability Hardening

Delivery model: **at-least-once** (PeekLock) plus **idempotent consumers**. Queue-level duplicate detection stays off on purpose; safety comes from the application.

## Failure modes

| # | Failure mode | Handling | Proof |
| :-- | :-- | :-- | :-- |
| 1 | Poison message (bad JSON) | `JsonException` dead-lettered immediately | `AzureServiceBusMessageBusTests`, renderer integration poison-message test |
| 2 | Render fails | Invalid ticket data throws `PermanentMessageFailureException` (dead-letter). Storage failure throws (abandon, redelivered, dead-lettered by the broker after `MaxDeliveryCount`). The renderer no longer returns null, which previously caused silent auto-completion and loss | Renderer unit tests; emulator test `HandlerThatAlwaysThrows_IsRetriedThenDeadLetteredAfterMaxDeliveryCount` |
| 3 | Lock expiry | Explicit `MaxAutoLockRenewalDuration` of 10 min; a lost lock is logged and tolerated (broker redelivers) | Unit test with fake receiver; emulator test `MessageNotSettledBeforeLockExpires_...` |
| 4 | Duplicate delivery | Completion message reuses the request `MessageId`; rendering overwrites the same blob; the API sets the same image name | Handler tests |
| 5 | Partial blob upload | Completion is published only after the upload finished; failed upload publishes nothing and the message is retried | Handler tests (ordering and failure) |
| 6 | Completion send fails | Handler throws, the message is abandoned and re-rendered, producing an identical completion | Handler test |

## Additional hardening

* **Explicit settlement** (`AutoCompleteMessages=false`): complete, abandon or dead-letter with reason; logs include `MessageId` and `DeliveryCount`.
* **Stable `MessageId`** via `IIdentifiedMessage`.
* **Transactional outbox** (API): `ReserveTicketsAsync` stages an `OutboxMessage` per ticket and commits it with the tickets in a single `SaveChanges`. `TicketRenderOutboxRelay` publishes pending rows (MessageId = outbox Id) and marks them processed; failures record `Attempts`/`LastError` and retry on the next poll. The `OutboxMessages` table is created by `EnsureCreated` or, for existing databases, by an idempotent SQL statement in `ConcertDataContext.Initialize()`.
* **Dead-letter tooling**: `DeadLetterQueueManager` (`PeekAsync`, `ResubmitAsync`), registered with the message bus. Resubmit sends a copy and then completes the DLQ message.
* **Tracing**: Azure SDK activity source switch plus `AddSource("Azure.*")` verified in API and renderer; emulator test checks publisher-to-consumer trace context.

## Accepted trade-offs

* A redelivered request is re-rendered (cheap, idempotent) rather than deduplicated with a store.
* The completion message can be delivered twice; the API handler is idempotent.
* Relay crash between publish and marking processed (or several API instances) can publish a row twice with the same MessageId; consumers tolerate it.
* Processed outbox rows are not cleaned up.
* No alerting on DLQ depth (belongs with Azure Monitor work); the resubmit helper is not exposed through an HTTP endpoint.

## Running the emulator tests

1. Start the local stack (`local\start-local.ps1`); restart the Service Bus emulator so it loads the `reliability-test` queue from `local/servicebus-config.json`.
2. `dotnet test tests\AsyncTickets.Messaging.EmulatorTests`

The tests skip automatically when `localhost:5673` is unreachable. Other test projects: Messaging.Tests, TicketRenderer.Tests, TicketRenderer.IntegrationTests, Web.CallCenter.Api.Tests.
