# Master Architecture & Senior Hardening Plan: `azure-dotnet10-async-architecture`

* **Upstream Baseline:** `Azure/modern-web-app-pattern-dotnet` (AsyncTickets concert ticketing app)
* **Baseline Tag:** `v0-baseline`

---

## 1. Core Objective & Working Model

* **Primary Objective:** Build hands-on understanding of Azure service-to-service interactions, IAM/security boundaries, runtime failure modes, and Bicep IaC. Updating the repository is the tangible output of that learning process.
* **Portfolio Purpose:** Signal interest in and basic working knowledge of Azure and distributed architecture by hardening the happy-path Microsoft sample through a bounded **5-item roadmap**. The aim is not to impress or to build production-grade depth.

### Working Rules

* **Understand before changing:** Before editing code or Bicep, analyze the Azure service interactions involved: control vs. data plane, sync vs. async flows, auth boundaries, and production failure modes.
* **Review every diff:** Check Bicep and C# changes for Azure-specific gotchas, security gaps, and unexpected cost before accepting them.
* **Never break the local profile:** The solution must keep running end-to-end locally with the Docker Compose emulators (Item 1). Every change must work in both the local and Azure profiles; Azure-specific behavior must be configuration-driven, not a replacement of the local path.
* **Keep scope minimal:** Do only what each item requires. Avoid rabbit holes, extra features, and speculative improvements. If something seems worth adding beyond the item's scope, ask first.

---

## 2. Execution Profiles & Cost Guardrails

**Hard constraint: keep Azure costs minimal and never surprise the owner.** The upstream sample provisions enterprise resources that cost thousands of dollars per month (DDoS Protection, Azure Firewall, Azure Bastion, and others). Before any Azure deployment, choose the cheapest viable SKUs and tell the owner the estimated cost. A few dollars per session is acceptable; anything beyond that needs explicit approval.

1. **Local Profile (`$0`):** Runs everything offline via Docker Compose with emulators (Azurite, Service Bus Emulator, SQL Server Linux, Redis, Aspire Dashboard). No Azure resources are used.
2. **Azure Dev Profile (cheapest SKUs, a few dollars at most per session):** Used only to verify what emulators cannot (Managed Identities, RBAC, `disableLocalAuth`, Bicep deployment).
   * The Azure profile is a reusable, growing artifact: `infra/azure-profile.bicep` (subscription scope, one toggle per service, cheapest SKUs) deployed by the manual-dispatch workflow `.github/workflows/azure-deploy.yml` (login with the `AZURE_CREDENTIALS` secret). Each roadmap item that needs Azure adds its services to it. The upstream all-in-one `main.bicep`, `azure.yaml` and inherited workflows were removed so nothing can deploy the enterprise architecture by accident. See `azure/instructions.md` and `steps/item2-azure-profile-plan.md`.
   * Use the cheapest SKUs that still satisfy the feature being verified, and report the estimated cost before deploying.
   * Deploy gradually: only when a change needs cloud testing, and only the resources that change requires. Never run a full-solution deployment without explicit approval.
   * Remove the resources after every cloud session by running the cleanup workflow (it deletes the resource groups of the test subscription, nightly and on demand). Never leave resources running.

---

## 3. Architecture Overview

| Azure Service | Role in the Architecture |
| :--- | :--- |
| **Azure App Service** | Hosts `AsyncTickets.Web.CallCenter` (UI) and `AsyncTickets.Web.CallCenter.Api` (backend API). |
| **Azure Container Apps** | Hosts the extracted `AsyncTickets.TicketRenderer` Linux worker, scaled by KEDA based on Service Bus queue depth. |
| **Azure Container Registry** | Stores the `AsyncTickets.TicketRenderer` Docker image pulled by Container Apps. |
| **Azure Service Bus** | Decouples the API from `TicketRenderer` using a request queue and a response queue. |
| **Azure Blob Storage** | Stores generated ticket images written by `TicketRenderer` and read by the API. |
| **Azure SQL Database** | Primary relational store for concerts, orders, and ticket metadata. |
| **Azure Managed Redis** | Read-through distributed cache for concert listings to reduce SQL load. |
| **Azure App Configuration** | Centralizes non-secret settings and feature flags (`Microsoft.FeatureManagement`). |
| **Azure Key Vault** | Stores residual application secrets and certificates. |
| **Application Insights** | Collects logs, metrics, and distributed traces across HTTP and Service Bus. |
| **Azure Front Door** | Global reverse proxy, TLS termination, and WAF in front of the web app. |

---

## 4. End-to-End Business Workflow (Ticket Image Rendering)

**Target state, not current state:** this describes the intended end result of the roadmap. Components such as the `DistributedTicketRendering` flag, the Service Bus queues, and KEDA scaling may not exist yet; check the repository before assuming they do.

**Use Case:** *A customer or agent requests a concert ticket image for an upcoming AsyncTickets concert.*

1. **Synchronous Ingress (`App Service Web` → `App Service API`):** The web frontend sends an HTTP request to `AsyncTickets.Web.CallCenter.Api` for concert/ticket data.
2. **Read-Through Caching (`API` → `Redis` → `Azure SQL`):** For concert metadata, the API checks **Redis** first. On a cache miss, it queries **Azure SQL Database**, populates Redis, and returns the data.
3. **Runtime Strangler-Fig Toggle (`API` → `App Configuration`):** When a ticket image is requested, the API checks a feature flag (`Microsoft.FeatureManagement` / `DistributedTicketRendering`) loaded from **Azure App Configuration**:
   * **Flag Off (legacy path):** Renders the ticket image synchronously in-process inside the API.
   * **Flag On (modernized path):** Returns placeholder data immediately to the UI and offloads rendering asynchronously.
4. **Async Decoupling (`API` → `Service Bus Request Queue`):** The API saves the ticket and a transactional outbox row in one database transaction; a background relay then publishes the render-request message (carrying the `traceparent` header for distributed tracing, and a stable `MessageId`) to the **Azure Service Bus** request queue. This closes the database-write plus queue-publish dual-write gap (Item 4).
5. **Event-Driven Scaling & Execution (`Service Bus` → `Container Apps` → `Blob Storage`):** **Azure Container Apps** monitors the request queue depth via KEDA (not 1-to-1 per message; a single replica pulls continuously and KEDA scales out when queue depth exceeds the configured `messageCount` threshold up to `maxReplicas`), pulls the image from **ACR**, renders the ticket image with `SkiaSharp`, and uploads the binary to **Azure Blob Storage**.
6. **Async Completion (`Container Apps` → `Service Bus Response Queue` → `API`):** The worker sends a completion message to the **Service Bus** response queue so the API/database reflects that the rendered ticket image is ready in Blob Storage. The completion is published only after the blob upload finishes, reuses the request MessageId, and consumers are idempotent (at-least-once delivery, Item 4). The completion is published only after the blob upload finishes, reuses the request's `MessageId`, and consumers are idempotent (at-least-once delivery, Item 4).
7. **Observability & Secrets (`Application Insights` + `Key Vault`):** Every hop emits correlated telemetry to **Application Insights** (or the local Aspire Dashboard) so HTTP request, queue wait time, and Container App render appear as a single distributed trace. Residual secrets are pulled from **Key Vault** via Managed Identity.

---

## 5. Senior Hardening Roadmap

### Item 1: 100% Local Docker Compose + Emulator Profile

**Status: COMPLETE** (see `steps/item1-step7-summary.md`)

* Build a Docker Compose profile wiring Azurite, Azure Service Bus Emulator, SQL Server Linux, Redis, and the local .NET Aspire Dashboard.
* Verify `AsyncTickets.Web.CallCenter`, `AsyncTickets.Web.CallCenter.Api`, and `AsyncTickets.TicketRenderer` run end-to-end locally with correlated distributed traces at \$0 cost.

### Item 2: Migrate Azure Cache for Redis → Azure Managed Redis (Keyless)

**Status: COMPLETE (Azure keyless PASS confirmed).** Code, Bicep (`infra/core/database/azure-managed-redis.bicep`), the Azure profile, the deploy workflow with a built-in keyless test, and docs are done. The local profile was verified. Cost estimate: `Balanced_B0` is $0.016 per hour in East US (a short session is a few cents). Details: `steps/item2-azure-profile-plan.md`.

**Azure session:** Needed, but only to verify keyless Entra access to Managed Redis. Deploy only what this item changes, and report the estimated cost first.

**Done when:** the Bicep builds with the Managed Redis module and no remaining reference to `Microsoft.Cache/redis`; the API authenticates to Managed Redis with Entra ID; the local profile still runs; and keyless access has been verified in one short Azure session.

* Replace `infra/core/database/azure-cache-for-redis.bicep` (`Microsoft.Cache/redis`) with an **Azure Managed Redis** cluster (`Microsoft.Cache/redisEnterprise`, SKU `Balanced_B0`, `highAvailability: 'Disabled'` for `dev`) plus a child `databases` resource.
* Set `accessKeysAuthentication: 'Disabled'` on the database and grant the API's User-Assigned Managed Identity data access via an Entra access policy (groups are not supported; assign the specific identity).
* Update `AsyncTickets.Web.CallCenter.Api` to authenticate with Entra ID using `Microsoft.Azure.StackExchangeRedis` (token scope `https://redis.azure.com/.default`; Redis user is the identity's object ID; tokens are refreshed automatically).
* Update endpoint and port configuration for Managed Redis (TLS-only; Entra auth requires TLS).
* Keep the local profile working: the local Redis container must continue to work without Entra ID or TLS requirements, selected by configuration.
* Report the estimated Azure cost of `Balanced_B0` before any deployment.

### Item 3: Security & IAM Boundary Hardening

**Status: COMPLETE** (see `steps/item3-review-notes.md`). Done: Service Bus `listKeys` secrets and the unused SAS rule removed; storage module defaults changed to no shared key and no public blob access; keyless settings and role assignments reviewed.

**Deferred (not scheduled; address when the trigger happens):**
* SQL: the app identity gets no SQL role in the Bicep. When SQL is added to `azure-profile.bicep`, find out how the apps connect and grant `db_datareader` and `db_datawriter` (not `db_owner`).
* Blob: the app identity has Blob Data Contributor. When the renderer is deployed to Container Apps with its own identity, split into Reader (API) and Contributor (renderer).
* Service Bus per-queue role scoping: optional, low value.

**Azure session:** Not needed. Review plus one Bicep fix.

**Done when:** the keyless settings are reviewed and understood, the Service Bus `listKeys` secrets are removed, and the managed identity role assignments are reviewed.

Scope is intentionally minimal: the goal is to understand the Azure security and identity concepts involved, not to build a full security program.

* Review which `infra/` resources already enforce keyless access (ACR admin user, App Configuration, Key Vault RBAC, SQL Entra-only, Service Bus, Storage shared keys) and understand why each setting matters.
* Fix the contradiction where `infra/modules/application-post-config.bicep` reads Service Bus keys with `listKeys` and stores them in Key Vault while Service Bus has `disableLocalAuth: true`.
* Review the managed identity role assignments to understand which identity has which data-plane role and whether each is least privilege.
* Do not change application code, and keep the local profile working.

### Item 4: Service Bus & Runtime Reliability Hardening

**Status: COMPLETE** (all four emulator tests pass against the local Service Bus emulator; unit and integration tests pass; see `steps/item4-handoff.md` and `steps/item4-review-notes.md`)

**Azure session:** Not needed. Local emulator tests only.

**Done when:** each of the six failure modes has the code gap fixed and a passing local test (in-memory for logic, Service Bus emulator for broker behavior), plus the three additions below are done.

**Added scope (decided):** (a) transactional outbox for the API dual write (database write plus queue publish); (b) minimal dead-letter reader and resubmit path; (c) verify `traceparent` propagation across API, queue and renderer, and fix if broken. Explicit message settlement (complete, abandon, dead-letter with reason) replaces implicit auto-complete.

Infrastructure-level concerns (platform retries, alerting, Azure-side queue configuration) are out of scope; the only operational tooling added is the minimal dead-letter reader and resubmit.

Failure modes to cover (each with a local test or repeatable local procedure):

* **Poison message (undeserializable body):** already dead-lettered; keep the existing test passing.
* **Render throws on a valid message:** message is retried and dead-lettered after `MaxDeliveryCount`; the failure is logged with the `MessageId`.
* **Lock expires mid-render:** the handler tolerates redelivery of a message that is still being processed.
* **Duplicate delivery:** duplicates are tolerated, not prevented. The completion message reuses the request `MessageId`, rendering overwrites the same blob, and the API sets the same image name, so a redelivery has the same end result (at-least-once plus idempotent consumers; no dedupe store).
* **Partial blob upload:** the blob is fully written before the message is completed, so no corrupt or partial image is ever visible to the API.
* **Completion message fails to send after a successful render:** retried safely without re-rendering incorrectly.

Keep the local profile working.

**Outcome:** all six failure modes are fixed and tested; the outbox, relay, dead-letter reader and trace check are done. Explanations: `steps/item4-conceptual-summary.md`.

**Open gaps (accepted, not scheduled):** no outbox cleanup of processed rows; no max-attempts rule for a permanently failing outbox row (it blocks the relay batch); no alerting on dead-letter depth; resubmit is not exposed through API or UI; the API completion handler has no error callback; the outbox table is created by raw SQL because the EF migrations are stale; nothing was verified in Azure.

### Item 5

**Status: NOT STARTED**

**Azure session:** Not needed. Local only.

**Done when:** flag-off and flag-on load test results are compared, and one end-to-end trace is confirmed in the Aspire Dashboard.

Scope is local only: no Azure deployment, no cost. KEDA scale-out is understood conceptually (see Section 3) and is not verified in Azure.

* **Load Testing (~400–500 Concurrent Requests):** Test the built-in bulk ticket purchase scenario locally with `DistributedTicketRendering` off (synchronous bottleneck) vs. on (async Service Bus path), using a lightweight CLI load runner (k6, PowerShell, or a small .NET console script), and compare the results.
* **Observability:** Verify in the .NET Aspire Dashboard that a request appears as a single end-to-end distributed trace across HTTP, the queue, and the worker.

Keep the local profile working.

---

## 6. Explicit Out of Scope & Guardrails

* **No Custom Load/Monitoring UI:** Do not add load-test triggers or progress dashboards into the production web app UI; keep load generation in CLI scripts and monitoring in the Aspire Dashboard.
* **No Premature Front Door Refactoring:** Keep `Azure Front Door` as-is in `dev` Bicep (`Standard` tier) and rely on `azd down` teardown.
* **No Production Hub Networking in Dev:** Keep DDoS Protection, Azure Firewall, and Bastion disabled in `dev`.
* **Strict Scope Cap:** Keep work bounded to the 5 hardening items above to avoid scope creep.
