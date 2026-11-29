# Emulator Tests Reading Guide

Audience: the repo owner. Explains why the emulator tests exist, how to run them, and what each test proves.
Project: `tests/AsyncTickets.Messaging.EmulatorTests`. Related: `steps/item4-conceptual-summary.md`.

---

## 1. Why a separate test project

Most reliability logic can be tested with fakes. But some behavior belongs to the **broker**, and a fake can only repeat what you told it to do:

* delivery counting and dead-lettering after `MaxDeliveryCount`
* lock expiry and redelivery
* the real dead-letter sub-queue
* trace context carried in message properties

These tests run against the **real Service Bus emulator** from the local Docker Compose stack. They are kept apart from the unit tests so the normal test run stays fast and needs no containers.

## 2. Running them

1. Start the Docker Compose stack. The apps do not need to run.
2. If the emulator was already running before the `reliability-test` queue was added to `local/servicebus-config.json`, restart it so it loads the queue.
3. Run: `dotnet test tests\AsyncTickets.Messaging.EmulatorTests`

If `localhost:5673` is unreachable, every test is **skipped** (not failed). That is what `[EmulatorFact]` does, so a whole-solution `dotnet test` stays green without containers. Override the connection string with the environment variable `SERVICEBUS_EMULATOR_CONNECTION_STRING`.

## 3. The test queue

The tests use a dedicated queue, `reliability-test`, defined in `local/servicebus-config.json` with:

* **LockDuration 10 seconds** (lock expiry shows in about 12 seconds; real queues use 1 minute)
* **MaxDeliveryCount 3** (dead-lettering shows after three tries; real queues use 10)

Each test first drains the queue and its dead-letter queue so leftovers cannot affect the result.

## 4. The four tests

### 4.1 Handler that always throws is retried, then dead-lettered

**Question:** if a handler keeps failing, does the message retry a bounded number of times and then land in the dead-letter queue?

**How:** subscribe through the real `AzureServiceBusMessageBus` with a handler that always throws and counts calls. Publish one message, then read the dead-letter sub-queue.

**Asserts:** same `MessageId` in the DLQ, `DeadLetterReason` is `MaxDeliveryCountExceeded`, handler ran exactly 3 times.

**Proves:** the bus abandons on failure instead of silently completing, and the broker's limit stops infinite retry (failure mode 2).

### 4.2 Unsettled message is redelivered and a stale lock cannot settle

**Question:** what happens when work outlasts the message lock?

**How:** send, receive, and do nothing for 12 seconds (longer than the 10-second lock).

**Asserts:** completing with the old lock throws `ServiceBusException` (`MessageLockLost`); the same `MessageId` is redelivered with `DeliveryCount` 2.

**Proves:** a stale lock cannot settle a message and redelivery happens. That is why handlers must be idempotent (failure mode 3). It uses the raw client because it demonstrates broker behavior; our handling is covered by unit tests.

### 4.3 Trace context flows from publisher to consumer

**Question:** does one distributed trace connect publisher and consumer across the queue?

**How:** start an activity, publish through our sender, capture `Activity.Current` inside the consumer's handler.

**Asserts:** the consumer's trace id equals the publisher's, or it has a link to it.

**Proves:** `traceparent` survives the queue, so one trace can show API, queue wait and renderer. It relies on `Azure.Experimental.EnableActivitySource=true`, as in the API and renderer.

### 4.4 Dead-lettered message can be inspected and resubmitted

**Question:** can an operator see what was dead-lettered and why, and put it back?

**How:** send, dead-letter explicitly with a reason, then use `DeadLetterQueueManager`.

**Asserts:** `PeekAsync` lists one message with the right `MessageId` and reason; `ResubmitAsync` returns 1 and empties the DLQ; the message is back on the main queue with the same `MessageId` and body.

**Proves:** the minimal DLQ tooling works against a real broker.

## 5. Shared pieces

| Piece | Purpose |
| :-- | :-- |
| `EmulatorFactAttribute` | Skips a test when the emulator is unreachable. |
| `EmulatorSettings` | Connection string and queue name. |
| `BuildProvider()` | DI container with the real `AddAzureServiceBusMessageBus`, pointed at the emulator. |
| `DrainAsync()` | Empties the queue and DLQ before each test. |

## 6. Troubleshooting

| Symptom | Likely cause |
| :-- | :-- |
| All tests skipped | Emulator not reachable on `localhost:5673`. Check the containers. |
| Timeouts waiting for the queue | Emulator not restarted after `reliability-test` was added to the config. |
| `ServiceBusClient only implements IAsyncDisposable` | A test used `using var provider` instead of `await using var provider`. |
| Unexpected message in a test | Leftover from a failed run; `DrainAsync` should clear it, run again. |
| Lock-expiry test is slow | By design: about 12 seconds of waiting. |

## 7. What these tests do not cover

* Real Azure Service Bus (different limits, managed identity, `disableLocalAuth`). Nothing here was run in Azure.
* Load, throughput, or broker outages mid-run.
* The outbox relay (covered by unit tests with a substituted sender).
