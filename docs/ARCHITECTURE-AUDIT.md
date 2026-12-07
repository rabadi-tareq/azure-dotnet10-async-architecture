# Architecture Audit: azure-dotnet10-async-architecture

Reviewer stance: Principal Cloud Architect. Scope: `steps/`, `docs/`, `infra/`, `local/`, `.github/workflows/`, and `src/` on branch `item-5`.

---

## 1. Objective Cohesion & Architectural Drift

### 1.1 Documentation vs. code

| # | Claim in docs | Reality in code | Severity |
|---|---|---|---|
| D1 | Master plan lists 10–11 Azure services and an "Azure profile that grows per item". | `infra/azure-profile.bicep` deploys **only Managed Redis** (`deployRedis` is the only toggle). Service Bus, SQL, Storage, App Config, Key Vault, ACR, Container Apps, App Service, App Insights, Front Door exist only in the orphaned upstream modules (`infra/modules/application-*.bicep`, `hub-network.bicep`, `spoke-network.bicep`, `shared-frontdoor.bicep`), which nothing references since `main.bicep` was removed. | High (portfolio narrative) |
| D2 | Item 3 "storage defaults: no shared key, no public blob access". | `infra/core/storage/storage-account.bicep`: `allowSharedKeyAccess = false` is correct, but `enablePublicNetworkAccess` defaults to `true`; the caller sets `!isNetworkIsolated`. "No public access" is only true for network-isolated deployments. | Medium |
| D3 | Item 3 keyless everywhere. | API Blob registration (`Api/Extensions/ServiceCollectionExtensions.cs` ~184-196) prefers a **connection string over the credential**; if one is ever injected in Azure it fails at runtime (shared key disabled) instead of using MI. Same ordering in `TicketRenderer/Extensions.cs`. | Medium |
| D4 | Item 4: idempotent consumers. `item4-handoff.md` says the renderer "uses MessageId to avoid repeating work"; master plan says "tolerated, not prevented, no dedupe store". | Code matches the **master plan**: renderer overwrites the blob (`AzureImageStorage.cs` `overwrite: true`) and echoes `request.MessageId` on the completion; no dedupe store. The handoff wording is inaccurate. | Low (doc fix) |
| D5 | Item 2 plan mentions a Redis private endpoint / `privatelink.redis.azure.net`. | `azure-profile.bicep` does not pass `privateEndpointSettings`; the dev Redis is public (Entra-only). Acceptable for cost, but document it. | Low |
| D6 | Item 5 = NOT STARTED. | `loadtest/` project and `run-load-test.ps1` exist on `item-5`. | Low (status) |
| D7 | Docs reference `azure.yaml`, `main.bicep`, azd hooks. | Deleted; `docs/prod-deployment.md`, `troubleshooting.md`, `assets/slo-calculation.md` ("Azure Cache for Redis") are stale. | Low |
| D8 | Master plan cites `steps/item1-step7-summary.md` as Item 1 evidence. | File not present in `steps/`. | Low |

### 1.2 Half-implemented hardening / dead code

- **Outbox poison row (Item 4 gap, confirmed):** `TicketRenderOutboxRelay.cs` selects unprocessed rows with no `Attempts` cap and `break`s on the first publish failure. One permanently failing row blocks the whole outbox forever (head-of-line blocking). No cleanup of processed rows, so the table grows unbounded.
- **Outbox schema via raw SQL:** `ConcertDataContext.Initialize()` uses `EnsureCreated()` + `IF OBJECT_ID ... CREATE TABLE OutboxMessages`, while a `Migrations` folder also exists without an Outbox migration. Two schema strategies coexist; `EnsureCreated` and migrations are mutually exclusive in EF.
- **`DeadLetterQueueManager`** is registered in DI but only used by emulator tests. No API/UI resubmit and no DLQ-depth alert.
- **Renderer HTTP resilience is dead:** `TicketRenderer/Program.cs` `ConfigureHttpClientDefaults(...AddStandardResilienceHandler)` — the renderer has no HttpClient consumers. It also reads `App:Resilience`, which is absent from every appsettings.
- **`AzureImageStorage` `IsError` check** is unreachable (the SDK throws on non-success).
- **`TicketManagementService` "unstaged" loop** is unreachable in distributed mode (`TryStageTicketImageRequest` always returns true).
- **`IntermittentErrorRequestMiddleware`** (upstream retry demo, "not intended for production") is wired **unconditionally** in `Api/Program.cs`. It reads `Api:App:RetryDemo` (unset → inert), but it is a latent fault injector in the production pipeline.
- **Unused config/packages:** Web `App:StorageAccount:EventQueueName`, Web `App:AzureSearch:AdminKey` (secret-shaped placeholder), API `Microsoft.AspNetCore.Authentication.JwtBearer` package (Identity.Web is used).
- **`LocalTicketRenderingService` (flag-off path)** reads `App:StorageAccount:Uri` and hardcodes `new DefaultAzureCredential()`. Locally only `ConnectionString` (Azurite) is set → the **flag-off path likely fails locally**, which directly blocks the Item 5 flag-off load test. Verify before the run.
- **Orphaned infra** (keep, but flag): all of `infra/modules/*` except what `azure-profile.bicep` uses, `infra/scripts/predeploy|postprovision`, jumpbox, firewall, bastion, DDoS, budget modules. Also `application-container-apps.bicep` sets `ingressExternal: true` on a queue worker that needs no public ingress.

### 1.3 Conflicting security / reliability implementations

1. **Stacked retries on the render path.** Outbox relay (2 s poll, unbounded attempts) → Service Bus SDK retry (`MessageBusOptions`: 3 tries, 60 s TryTimeout) → broker redelivery (`MaxDeliveryCount` 10) → Blob SDK retry (`ResilienceOptions`: 5 tries, 90 s network timeout). Worst case per message is ~10 deliveries × 5 blob retries = 50 upload attempts before DLQ. `ResilienceOptions` doc claims it is shared with Service Bus; it is not (defaults differ: 5/90 s vs 3/60 s).
2. **Lock vs. timeout budget.** Queue `LockDuration` = PT1M (local JSON and Azure default); processor `MaxAutoLockRenewalDuration` = 10 min; Blob retry budget can exceed several minutes. Renewal makes it work, but the budgets are not derived from each other. Lock loss is only logged; handlers pass `null` error callbacks.
3. **Non-idempotent POST retried.** Web → API `AddResilienceHandler("api-resilience")` retries 3× on 5xx/transient, including `POST api/Ticket/Purchase`, with no idempotency key. A timeout after the API committed = **duplicate purchase + duplicate outbox row**. No per-attempt or total timeout is configured (HttpClient default 100 s × 4 attempts). Circuit breaker counts 404 as failure.
4. **EF `EnableRetryOnFailure` + commit-ack loss.** `SaveChanges` with execution-strategy retries can re-apply a batch whose commit succeeded but whose ack was lost → duplicate tickets/outbox rows. No user transaction exists today (good, otherwise it would throw), but any future `BeginTransaction` must be wrapped in `CreateExecutionStrategy().ExecuteAsync`.
5. **Auth bypass has no environment guard.** `App:UseLocalEmulators=true` swaps in `LocalDevAuthenticationHandler` granting Administrator in both apps. Nothing prevents it being set in App Configuration in Azure. Add a hard `IsDevelopment()` check.
6. **Credential selection is inconsistent.** API services honor `App:AzureCredentialType` + `AZURE_CLIENT_ID`; `Api/Program.cs` and `Web/Program.cs` (App Config / Key Vault), the messaging library, and `LocalTicketRenderingService` use bare `DefaultAzureCredential()`. With a **user-assigned** MI this can pick the wrong identity or fail.
7. **Forwarded headers trusted from anywhere** (Web `ForwardedHeadersOptions` without `KnownProxies/KnownNetworks`) — behind Front Door this permits client IP/scheme spoofing if the origin is reachable directly.
8. **Downstream API bound to `GraphBeta` section** (`AddDownstreamWebApi("asynctickets-api", GetSection("GraphBeta"))`) while purchases use `App:AsyncTicketsApi:AttendeeScope`. Confusing upstream remnant.
9. **PII in messages and images.** Relay serializes the full `Ticket` incl. `Customer.Email` into the bus payload; renderer prints and logs the email.
10. **Health endpoints inconsistent** (`/healthz` in API/Web with zero checks; `/health` in renderer with Blob + Service Bus checks).
11. **Sync-over-async in DI** (`ConnectionMultiplexer...GetAwaiter().GetResult()` for Redis in both web apps) — blocks startup if Entra token acquisition is slow.

---

## 3. Plain-English "Senior Engineer" System Walkthrough

### 3.1 The story in one paragraph
A call-center agent buys tickets in a Razor Pages web app. The web app calls a backend API with an Entra-issued token. The API reads concert data through Redis (cache-aside) backed by SQL. On purchase, the API writes the tickets **and** an outbox row in the same SQL transaction, then returns immediately. A background relay publishes the outbox row to a Service Bus queue. A containerized worker in Container Apps (scaled by KEDA on queue depth) renders the ticket image, uploads it to Blob Storage, and sends a completion message back on a second queue. The API consumes that completion and marks the ticket's image as ready. Every hop authenticates with managed identity; nothing holds keys. Configuration and the feature flag come from App Configuration; residual secrets from Key Vault; telemetry flows to App Insights (Azure) or the Aspire dashboard (local).

### 3.2 Service interaction sequence

| Step | From → To | Protocol / auth | Notes |
|---|---|---|---|
| 0 | User → **Front Door (WAF)** → **App Service (Web)** | HTTPS, OIDC sign-in with Entra | Front Door is upstream-only, not in azure-profile yet. |
| 1 | Web/API startup → **App Configuration** (+ Key Vault refs) → **Key Vault** | Managed identity, `disableLocalAuth: true` | Feature flag `DistributedTicketRendering`. |
| 2 | Web → **App Service (API)** | HTTPS + bearer token (on-behalf-of user scope) | Polly retry + circuit breaker. |
| 3 | API → **Managed Redis** → (miss) **Azure SQL** | Redis: Entra token (`accessKeysAuthentication: Disabled`, TLS 1.2). SQL: Entra-only | Cache-aside for concerts; Redis also backs session/token cache. |
| 4 | API → **Azure SQL** (tickets + `OutboxMessages`, one `SaveChanges`) | Entra MI | Closes the dual-write gap. |
| 5 | Outbox relay (API hosted service) → **Service Bus** `ticket-render-requests` | MI, `disableLocalAuth: true` | Stable `MessageId` = outbox Id; `traceparent` propagated. |
| 6 | **Container Apps** KEDA scaler watches queue (messageCount 10, 0–5 replicas) | KEDA uses the app's MI | Image pulled from **ACR** via MI (admin user disabled). |
| 7 | Renderer → **Blob Storage** | MI, `allowSharedKeyAccess: false` | SkiaSharp render, overwrite upload. |
| 8 | Renderer → **Service Bus** `ticket-render-completions` → API completion handler → **SQL** | MI | Sets `ImageName`. |
| 9 | Web → API → **Blob** (image read) | MI | `TicketImageService`. |
| ∞ | All three apps → **Application Insights** / OTLP | Connection string (ingestion only) | Distributed trace across HTTP and Service Bus. |

### 3.3 Hardening patterns: What / Where / Why / Trade-off

**1. Keyless authentication (Managed Identity + `disableLocalAuth`)**
- *What/where:* `application-resources.bicep` (Service Bus `disableLocalAuth`), `core/config/app-configuration.bicep`, `core/database/azure-managed-redis.bicep` (`accessKeysAuthentication: 'Disabled'`, per-identity access policies), `core/storage/storage-account.bicep` (`allowSharedKeyAccess: false`), `listKeys` removed; code uses `TokenCredential` via `GetAzureCredential` and `Microsoft.Azure.StackExchangeRedis`. Docs: `docs/keyless-authentication.md`.
- *Why:* Keys are long-lived bearer secrets; a leaked connection string = full data-plane access with no identity in audit logs. MI tokens are short-lived, scoped by RBAC and auditable.
- *Trade-off:* Emulators don't support Entra, so you need a dual path (`UseEntraAuth`, connection strings locally) — the exact place drift creeps in (D3, conflict 6). RBAC propagation delay (minutes) causes flaky first deployments; token acquisition adds startup latency.

**2. Strangler-fig feature flag**
- *What/where:* `FeatureFlags.cs`, `FeatureDependentTicketRenderingServiceFactory.cs`, `Microsoft.FeatureManagement`, flag in App Configuration / appsettings.
- *Why:* Lets you migrate from in-process rendering to async rendering without a big-bang cutover and roll back without redeploying.
- *Trade-off:* Two code paths to test and keep alive; the flag-off path currently has a config gap locally.

**3. Transactional outbox + relay**
- *What/where:* `OutboxMessage.cs`, `ConcertDataContext.cs`, `DistributedTicketRenderingService.cs`, `TicketRenderOutboxRelay.cs` (batch 20, 2 s poll, `Attempts`/`LastError`). Docs: `docs/outbox-walkthrough.md`.
- *Why:* Without it, "save to DB then publish" can crash between the two steps → paid ticket with no image forever (or a message for a rolled-back ticket).
- *Trade-off:* At-least-once (duplicates on crash after publish, before marking processed), up to ~2 s added latency, polling load on SQL, table growth, and head-of-line blocking without an attempts cap.

**4. Explicit message settlement + DLQ**
- *What/where:* `AzureServiceBusMessageBus.cs` — `AutoCompleteMessages=false`, complete on success, dead-letter on `JsonException`/`PermanentMessageFailureException`, abandon on transient; `MaxDeliveryCount` 10; `DeadLetterQueueManager`.
- *Why:* Separates poison messages (never retry) from transient failures (retry), so one bad message doesn't loop forever or get silently dropped.
- *Trade-off:* Classification must be right — the `JsonException` catch also dead-letters handler-internal JSON errors. A DLQ without alerting/resubmit is a silent data-loss bucket.

**5. Lock renewal & concurrency control**
- *What/where:* `MaxAutoLockRenewalDuration` 10 min, `MaxConcurrentCalls` 1, `PrefetchCount` 0.
- *Why:* Prevents a slow render from losing its lock and being processed twice concurrently; prefetch 0 avoids locks expiring in a local buffer.
- *Trade-off:* Throughput per replica is 1 message at a time — scale comes only from KEDA replicas (cold starts from 0).

**6. Idempotent consumers**
- *What/where:* Deterministic blob name + overwrite; completion handler re-sets the same `ImageName`; stable `MessageId` end-to-end.
- *Why:* At-least-once delivery guarantees duplicates; idempotency makes them harmless.
- *Trade-off:* Cheap but only valid while side effects are naturally idempotent; any non-idempotent step (email, charge) would need a dedupe store or Service Bus duplicate detection.

**7. Client-side resilience (Polly / SDK retries / EF retry)**
- *What/where:* Web `AddResilienceHandler` (retry 3, exponential+jitter, breaker 30 s); `MessageBusOptions`; `ResilienceOptions`; EF `EnableRetryOnFailure(5, 3 s)`; Redis `AbortOnConnectFail=false`.
- *Why:* Cloud dependencies have transient faults (throttling, failovers, SNAT); retry with jitter absorbs them, breaker prevents retry storms.
- *Trade-off:* Retry amplification when layered (conflict 1), duplicate writes on non-idempotent operations (conflicts 3–4), and longer tail latency without timeouts.

**8. Event-driven autoscaling (KEDA)**
- *What/where:* `application-container-apps.bicep` `azure-servicebus` rule, messageCount 10, 0–5 replicas, identity-based.
- *Why:* Pay-per-use and backlog-proportional capacity; scale-to-zero for a bursty workload.
- *Trade-off:* Cold-start latency; maxReplicas caps throughput; KEDA needs `Manage`/`Listen` rights scoped correctly.

**9. Supply-chain/container hardening**
- *What/where:* Renderer `Dockerfile` — chiseled runtime, non-root `USER $APP_UID`; ACR admin user off; image pull via MI.
- *Why:* Smaller attack surface, no shell, no root, no registry password.
- *Trade-off:* Harder debugging (no shell), and no `HEALTHCHECK` in the image.

**10. Edge protection (Front Door + WAF) and network isolation** — upstream only, not deployed in the dev profile by design (cost). Be explicit about this in interviews.

---

## 4. Prioritized Action Plan

Cross-referenced against Item 4 "open gaps" and Item 5 "left to do".

### P0 — Correctness / safety (do before calling anything "done")
1. **Fix the flag-off local path:** make `LocalTicketRenderingService` use the registered `BlobServiceClient` (honors connection string/credential) instead of `App:StorageAccount:Uri` + `new DefaultAzureCredential()`. Blocks Item 5 step 4.
2. **Cap outbox attempts:** skip rows with `Attempts >= N` (mark failed / move aside) and `continue` instead of `break`, so a poison row cannot block the queue (Item 4 gap).
3. **Stop retrying non-idempotent POST:** restrict the Web retry predicate to idempotent methods (or add an idempotency key on purchase); add attempt and total timeouts to the resilience pipeline.
4. **Guard the local auth bypass:** only honor `App:UseLocalEmulators` when `IsDevelopment()`.
5. **Gate `IntermittentErrorRequestMiddleware`** behind Development / explicit flag, or remove it.

### P1 — Finish Item 5 (as documented)
6. Run local profile; verify `run-load-test.ps1` (SQL container lookup, `.env`, `sqlcmd`).
7. Capture one end-to-end trace in Aspire (web → API → SB publish → renderer → completion).
8. Flag-on run, then flag-off run (`FeatureManagement__DistributedTicketRendering=false`). Check DLQ depth manually.
9. Write `docs/item5-load-test-comparison.md`; mark Item 5 COMPLETE in the master plan.

### P2 — Cohesion & consistency
10. Unify credential creation: one `GetAzureCredential(config)` used by Program.cs (App Config/Key Vault), messaging library, and renderer default branch (honor `AZURE_CLIENT_ID`).
11. Make Blob registration prefer the credential when `Uri` is set (connection string only for emulator).
12. Align retry budgets: one documented table (SB TryTimeout, Blob NetworkTimeout, LockDuration, renewal max, MaxDeliveryCount); fix the `ResilienceOptions` doc comment; remove the dead renderer `ConfigureHttpClientDefaults`.
13. Pick one schema strategy: add an `OutboxMessages` EF migration and drop the raw DDL (or delete stale migrations and document `EnsureCreated`).
14. Add outbox cleanup (delete processed rows older than N days).
15. Strip PII from the bus payload (send `TicketId` only; renderer loads what it needs) or document it as accepted.
16. Set `KnownProxies/KnownNetworks` (or Front Door header validation) for forwarded headers.
17. Standardize health endpoints (`/healthz` everywhere) and add SQL/Redis/Service Bus checks to the API.
18. Wire non-null Service Bus error callbacks (log + metric).

### P3 — Documentation & portfolio polish
19. Correct `item4-handoff.md` idempotency wording; note "no private endpoint in dev" for Redis; note storage public network access depends on `isNetworkIsolated`.
20. Update stale docs (`prod-deployment.md`, `troubleshooting.md`, `assets/slo-calculation.md`); restore or de-reference `steps/item1-step7-summary.md`.
21. Add an "Implemented vs. Designed" table to the README: which services are deployed by `azure-profile.bicep` (Redis only) vs. present as upstream reference Bicep. This is the most important honesty point for reviewers.
22. Flag (do not delete) orphaned infra modules; consider `ingressExternal: false` for the renderer when it is added to the profile.
23. Remove unused config keys (`EventQueueName`, `AzureSearch:AdminKey`) and the unused `JwtBearer` package.
24. Optional (Azure profile growth): add Service Bus + Storage + Container Apps toggles to `azure-profile.bicep` to verify MI/RBAC/KEDA in Azure, which is currently "nothing verified in Azure" for Item 4.

---

## Remediation status (branch item-5)

| Finding | Status | Change |
|---|---|---|
| Flag-off path locally (1.2) | Fixed | `LocalTicketRenderingService` uses `Uri` + credential when set, otherwise the Azurite connection string. |
| Auth bypass guard (1.3 #5) | Fixed | `App:UseLocalEmulators` throws at startup unless `ASPNETCORE_ENVIRONMENT` is `Development` (Api and Web). Verify the local Docker profile sets Development. |
| Blob credential order (D3) | Fixed | API and renderer prefer `Uri` + credential; connection string only when no `Uri`. |
| `IntermittentErrorRequestMiddleware` (1.2) | Fixed | Registered only in Development. |
| Outbox poison row (1.2) | Fixed | Rows with 10 or more attempts are skipped; processed rows older than 7 days are deleted hourly. The relay still stops the batch on the first publish failure. |
| Non-idempotent POST retried (1.3 #3) | Fixed | Retry disabled for unsafe HTTP methods; 60 s total timeout added. Circuit breaker still counts 404. |
| Credential selection (1.3 #6) | Partly fixed | Api and Web `Program.cs` honor `AZURE_CLIENT_ID`. Messaging library and `AzureSearchConcertSearchService` still use bare `DefaultAzureCredential`. |
| Renderer HTTP resilience (1.2) | Fixed | Dead `ConfigureHttpClientDefaults` handler removed. |
| Unused config/packages (1.2) | Fixed | Removed `EventQueueName`, `AdminKey`, and the `JwtBearer` package. |
| Forwarded headers (1.3 #7) | Corrected | `KnownProxies`/`KnownNetworks` are not cleared, so ASP.NET trusts loopback only by default. Spoofing is not the risk; headers may be ignored behind Front Door. Needs a decision on the traffic path. |
| D4 | Doc fix pending | `item4-handoff.md` wording on MessageId idempotency should match the master plan (tolerated, not prevented). |
| D6 | Updated | Item 5 has started on this branch (`loadtest/`, `run-load-test.ps1`). |
| PII, health checks, `IsError`, EF retry note, DLQ alerting | Open | Not changed. |
[AsyncTickets Project Master Plan](../steps/AsyncTickets%20Project%20Master%20Plan.md)
