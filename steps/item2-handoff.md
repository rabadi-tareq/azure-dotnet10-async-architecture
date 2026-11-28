# Item 2 Hand-off: Azure Cache for Redis to Azure Managed Redis

Read `steps/AsyncTickets Project Master Plan.md` first. It defines the objective, working rules, cost rules, and the scope and done-when line for Item 2. This note adds only what the plan does not contain.

## Current state in the repo

* `infra/core/database/azure-cache-for-redis.bicep` provisions `Microsoft.Cache/redis@2023-08-01`.
* It assigns Entra access policies, but does not disable access keys.

## Managed Redis facts (from Microsoft docs)

* Cluster resource: `Microsoft.Cache/redisEnterprise` (API `2025-04-01`), SKU `Balanced_B0`, `highAvailability` can be `'Disabled'`.
* Settings live on the child `databases` resource. Disable keys with `accessKeysAuthentication: 'Disabled'`.
* Entra auth works over TLS only. Entra groups are not supported; assign the specific identity.
* Client: token scope `https://redis.azure.com/.default`; Redis user is the identity's object ID; the token must be refreshed before expiry. `Microsoft.Azure.StackExchangeRedis` handles this.
* The `Balanced_B0` price was not confirmed. Look it up and report it before any deployment.

## Open design question

How should `AsyncTickets.Web.CallCenter.Api` choose between the local Redis container (no TLS, no Entra) and Managed Redis (TLS plus Entra)? Suggested: a configuration setting, with plain connection settings locally and Entra auth in Azure. Decide this before coding.

## Working style

* Discuss scope first and work one item at a time. Check the repo before changing anything.
* Keep scope minimal; ask before adding anything beyond the item.
* The local profile must keep working.
* Report the estimated cost before any Azure deployment, deploy gradually, and run `azd down` afterward.

## Housekeeping

* The plan file was renamed from `AsyncTickets Project Master Plan & Status.md` to `AsyncTickets Project Master Plan.md`. The rename and the plan edits are uncommitted.
