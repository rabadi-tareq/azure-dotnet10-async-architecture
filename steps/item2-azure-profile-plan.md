# Item 2: Azure Profile Deployment Plan (Managed Redis first)

Read `steps/AsyncTickets Project Master Plan.md` and `steps/item2-handoff.md` first. This note records the decisions made after the handoff and the implementation plan for the Azure execution profile.

## Why this plan exists

The Azure profile is a main artifact of this repo. Others will read it to understand how to run the solution on Azure. It must therefore be built to grow: it starts with Redis (Item 2) and each later item adds its services. Short-lived throwaway scripts are not acceptable. This is a deliberate scope change to the master plan, approved by the owner. The master plan must be updated to record it.

## Current state (verified in the repo)

* The Managed Redis Bicep module exists: `infra/core/database/azure-managed-redis.bicep` (`Microsoft.Cache/redisEnterprise@2025-04-01`, `Balanced_B0`, HA disabled, access keys disabled, Entra access policy assignments, private endpoint, diagnostics).
* `infra/modules/application-resources.bicep` already calls it. `RedisUser.bicep` no longer has `accessPolicy`. The private DNS zone is `privatelink.redis.azure.net`.
* API and Web read `App:RedisCache:UseEntraAuth` (default true; false in `appsettings.Development.json`). Entra auth uses `Microsoft.Azure.StackExchangeRedis`.
* `infra/scripts/predeploy/set-app-configuration.ps1` was repaired. The Redis name `redis-<token>` matches `infra/modules/naming.bicep`.
* `infra/main.bicep` built with no errors before it was deleted (see Implementation steps, step 6). `infra/azure-profile.bicep` now builds with no errors (`bicep build --outfile`, errors only; produces a 21 KB ARM template, not printed).
* README Redis mentions were updated. `assets/slo-calculation.md` still says "Azure Cache for Redis" (left as is; SLA figure unverified for Managed Redis).
* Local profile verified by the owner: `.\local\start-local.ps1` runs successfully with the Redis changes.
* Cost: `Balanced_B0` pay-as-you-go is $0.016/hour in East US (about $0.38/day, about $11.70/month). The $91 and $189 rows from the pricing API are reservations and do not apply. A Redis-only session is expected to cost well under $1.

## Findings that drive the design

* `infra/main.bicep` is the upstream all-in-one reference template (hub/spoke networking, firewall, Bastion, Front Door, multi-region, monitoring, application). It is not what this project needs and would be expensive if run by accident.
* Redis sits inside the monolithic `application-resources.bicep` (about 750 lines, almost every service). There is no switch to deploy only Redis.
* `azure.yaml` uses interactive `azd` hooks (app registration creation, config scripts) that do not suit unattended workflow runs.
* `.github/workflows/` holds four files inherited from the upstream sample, none written by the owner: `azure-dev.yml` (client secret login), `scheduled-azure-dev.yml`, `scheduled-azure-teardown.yml` (OIDC, `azd down`, cron), and `README.md`. The scheduled ones could cause surprise deployments.
* The owner already has a service principal. Their separate cleanup workflow (in another GitHub repo, not in this one) logs in with a JSON secret `AZURE_CREDENTIALS` (`clientId`, `clientSecret`, `tenantId`, `subscriptionId`). No OIDC federated credential exists. The owner's region is East US (Michigan, Eastern time).
* The owner's cleanup workflow (daily 23:59 UTC and manual) deletes every resource group in the subscription except `NetworkWatcherRG`, `infrastructure-rg`, `DefaultResourceGroup-DEU`. None of those three exist in the subscription. The owner plans to remove the protected list so all groups are deleted. That edit must be made in the other repo.
* Key Vault and App Configuration use soft-delete: deleting their resource group does not free their names. A purge step is needed when a later item deploys them. Redis is not affected.
* On the developer machine, `az`, `azd` and `bicep` are not on the PATH of the assistant's shell. `bicep.exe` is at `C:\Users\Tareq\AppData\Local\Programs\Bicep CLI\bicep.exe`. `az` and `azd` were not found in standard locations.

## Decisions

1. Build a new, small Azure profile entry point. Leave the monolithic modules alone until a later item needs them split.
2. Delete the entry points that could deploy unintended resources (see step 6). Keep the reusable service modules for later items.
3. Deploy with the Azure CLI (`az deployment sub create`) from a GitHub workflow. No `azd` hooks.
4. Authenticate with the existing `AZURE_CREDENTIALS` secret (client secret) via `azure/login@v2`. OIDC federated credentials are a possible later upgrade (no stored password, short-lived tokens, trust limited to repo/branch), not needed now. Trigger by manual dispatch only.
5. Teardown is out of scope. The owner runs their own cleanup workflow, which deletes the resource groups of the subscription (nightly and on demand).
   * Region: `eastus`.
6. The assistant does not deploy. The assistant prepares files; the owner runs the workflow and any Azure commands, one at a time, with output trimmed (`2>&1 | clip`).

## Implementation steps

Status: COMPLETE. Steps 1 to 10 are DONE. The Azure session passed: keyless Entra SET/GET against Azure Managed Redis (Balanced_B0, eastus) returned PASS. Lessons: verify non-Markdown edits on disk; print underlying CLI errors in tests; validate ARM output extraction (the first run used a wrong query and got null host/port). Owner runs the cleanup workflow after each session.

1. **DONE. Create `infra/azure-profile.bicep`** (subscription scope).
   * Creates one resource group for the profile (`rg-<environmentName>-azure-<location>`).
   * Reuses only `azure-managed-redis.bicep` (and its private-endpoint and type dependencies). It does not use the naming module (it needs the full `DeploymentSettings` object) or a managed identity. Diagnostics are off and no Log Analytics workspace is deployed, to avoid cost.
   * One boolean toggle per service. Only `deployRedis` is on now; later items add toggles.
   * Takes the deploying principal's object ID so it is granted Redis data access.
   * Outputs the Redis host name and port.
2. **DONE. Create its parameter file** (`infra/azure-profile.parameters.json`) pinning
3. **DONE. Validate** with `bicep build`
4. **DONE. Create `.github/workflows/azure-deploy.yml`.**
   * `workflow_dispatch` only, with a `location` input (default `eastus`). Login with `azure/login@v2` and the existing `AZURE_CREDENTIALS` secret.
   * Reads the service principal's object ID from the `oid` claim of its access token (works without Entra directory read permission) and passes it to the deployment.
   * Runs `az deployment sub create` and prints only the Redis endpoint.
   * Not yet run. A manual-dispatch workflow only appears in the Actions tab once the file is on the default branch (or a temporary trigger is added).
5. **DONE (built into the workflow, not yet run). Create the keyless access test**
6. **DONE. Remove unsafe or obsolete files** (owner approved):
   * Deleted: `infra/main.bicep`, `infra/main.parameters.json`, `azure.yaml`; the four inherited workflows (`azure-dev.yml`, `scheduled-azure-dev.yml`, `scheduled-azure-teardown.yml`, workflows `README.md`); the `azd` hook scripts (`preprovision`, `postdeploy`, `predown`, and the `call-*` wrappers).
   * Revised scope: the other Bicep modules were NOT deleted. Many are reusable service modules (SQL, Key Vault, Container Apps, ACR, App Configuration, Application Insights) that later items need. Without an entry point nothing deploys them. Prune unused ones (hub/spoke networks, peering, firewall, Bastion, DDoS, jumpbox, monolithic `application-resources.bicep`) later, once confirmed unneeded.
   * Kept as references for later items: `infra/scripts/predeploy/set-app-configuration.ps1`, `infra/scripts/postprovision/create-app-registrations.ps1`.
   * Recovery is possible through the `v0-baseline` tag and git history.
   * Leftover references to fix in docs (step 7): `prod-deployment.md` and `troubleshooting.md` still mention `azure.yaml` and the deleted scripts.
7. **Write `azure/instructions.md`** (same style as `local/instructions.md`): prerequisites, what gets created, cost, how to run the workflow, how to tear down (the owner's workflow).
8. **Update the master plan**: record the scope change (reusable Azure profile and workflow, removal of the upstream all-in-one template), and mark Item 2 progress.
9. **Setup before the first run (mostly done already).** The workflow reuses the owner's existing `AZURE_CREDENTIALS` secret, so no new app registration is needed. Add that secret to THIS repo if it is only set in the cleanup repo. Confirm the service principal has Contributor on the subscription (Redis access policy assignments are ARM resources, not RBAC role assignments, so Contributor should suffice). The owner should also apply the cleanup-workflow edit in the other repo if they still want the protected list removed.
10. **Azure session**: the owner runs the deploy workflow, then the keyless test, then their own teardown workflow. The assistant reports the estimated cost before the run.
11. **Housekeeping**: commit the work. Confirm the deletion of `steps/item1-*.md` in the working tree was intentional.

## Tooling notes

* The file-creation tool silently wrote empty files for `infra/azure-profile.bicep` and `.parameters.json` and later failed on `.bicep` and `.json` paths. Workaround: create as `.txt`, then rename in the terminal. Always check the size of created files. An earlier "build passed" result had been run against an empty file and was meaningless.
* The assistant's Azure access (Resource Graph tool) is not authorized for the owner's tenant, so it cannot read the subscription. Anything that needs Azure account data goes through the owner.

## Risks and notes

* The workflow identity needs rights to create resources, and role assignments if used. This cannot be confirmed from the repo.
* Entra access to Managed Redis requires the exact identity (groups are not supported) and TLS-only connections.
* The owner's cleanup workflow was reviewed: it deletes every group except three protected names that do not exist in the subscription, so the subscription must hold only test resources. Anything deployed is also wiped nightly at 23:59 UTC, even if the owner forgets.
* Keep scope minimal: only Redis is deployed now. Ask before adding other services.

## Working style reminders

* Ask one thing at a time. Keep output short; never print a full compiled ARM template.
* Do not run long-running scripts or poll their output; ask the owner to run them and report problems.
* Make small design decisions autonomously; ask only if a choice breaks a hard rule (local profile, Azure cost).
