# Item 3 Detailed Summary: Security & IAM Boundary Hardening

This document explains what was reviewed and changed in Item 3, and why. It is a learning reference. See also `docs/keyless-authentication.md` for how the token flow works.

## 1. Background concepts

### Two ways to access an Azure service
1. **With a secret** (a key, connection string or password). Whoever holds it can use the service. Secrets can leak, get copied into config files, and are rarely rotated.
2. **With an identity** (Microsoft Entra ID). The caller gets a short-lived token and the service checks whether that identity has permission. There is no long-lived secret to leak.

"Keyless" means using only the second way.

### Authentication vs authorization
- **Authentication:** who is calling? (a managed identity, a user, a service principal)
- **Authorization:** what may they do? (Azure RBAC roles such as Blob Data Reader)

Hardening here means two things:
1. **Turn the secret path off completely**, so a leaked key is useless because the service refuses it.
2. **Give each identity only the roles it needs** (least privilege).

### The identities in this project
- **Owner identity** (`id-owner-...`): used at deployment time for deployment scripts, SQL setup and seeding. It has broad rights.
- **App identity** (`id-app-...`): attached to the runtime apps (App Service, Container Apps). It should have narrow, data-level rights only.
- **Deployer:** the person or CI service principal running the deployment.

## 2. What was changed

### Change 1: removed the Service Bus `listKeys` secrets
**File:** `infra/modules/application-post-config.bicep`

**Before:** it called `listKeys(...)` on a Service Bus queue authorization rule to read a connection string and stored it as a Key Vault secret (primary, and secondary for multi-region).

**Why that was a contradiction:** the Service Bus namespace is deployed with `disableLocalAuth: true`, which switches key-based (SAS) authentication off. The stored connection strings could never be used, so the secrets only added risk: long-lived credentials sitting in Key Vault. No application code read them either.

**Removed:** the two Key Vault secret writes; the `existing` Service Bus namespace and queue references that only fed `listKeys`; the related variables; and four parameters that became unused.

**Kept:** the Entra app-registration placeholder secrets and the Key Vault grant loop, which now iterates over `listOfAppConfigSecrets` only.

### Change 2: removed the unused SAS rule on the render queue
**File:** `infra/modules/application-resources.bicep`

The `ticket-render-requests` queue had an authorization rule `manage-render-queue-policy` (Listen, Manage, Send). That is a key-based credential, and a Manage-level key is the most powerful kind. With `disableLocalAuth: true` it could not be used, so it was removed. Both queues now pass an empty `authorizationRules` list, which the upstream Service Bus module requires even when using RBAC (a known bug in that module). Access is by RBAC roles instead (see section 4).

### Change 3: secure defaults for the storage account module
**File:** `infra/core/storage/storage-account.bicep`

| Setting | Before | After | Meaning |
| :--- | :--- | :--- | :--- |
| `allowSharedKeyAccess` | `true` | `false` | Storage rejects requests signed with account keys (and SAS tokens derived from them). Only Entra identities work. |
| `allowBlobPublicAccess` | `true` | `false` | No container can be made public (anonymous read by URL). |

The only caller, `application-resources.bicep`, already set shared key access to `false`, but relied on the default for public blob access, so that was a real exposure. The app reads blobs with `DefaultAzureCredential`, so it never needs public access.

### How the changes were checked
- The standalone Bicep CLI (`bicep build <file>`) compiled each changed file: exit code 0 and no warnings.
- This only checks syntax, types and references. It does not prove a deployment would succeed in Azure.
- None of these modules is part of `infra/azure-profile.bicep` yet (it only deploys Redis), so nothing here has been deployed.

## 3. Keyless settings reviewed (no change needed)

| Resource | Setting | Why it matters |
| :--- | :--- | :--- |
| Service Bus | `disableLocalAuth: true` | Only Entra tokens accepted; SAS keys refused. |
| App Configuration | `disableLocalAuth: true` | Access keys in connection strings are off. |
| Key Vault | `enableRbacAuthorization: true` | Permissions managed with Azure RBAC per identity, auditable in one place, instead of per-vault access policies. |
| SQL Server | `azureADOnlyAuthentication: true` | No SQL logins or passwords. |
| Container Registry | `acrAdminUserEnabled: false` | No shared admin username/password; pulls use the AcrPull role. |
| Redis | `accessKeysAuthentication: 'Disabled'` | Done in Item 2. |
| Storage (app account) | `allowSharedKeyAccess: false` | Account keys give full control; this forces Entra and RBAC. |

## 4. Role assignments reviewed

| Resource | Owner identity | App identity | Deployer |
| :--- | :--- | :--- | :--- |
| Resource group | Contributor (deployment scripts) | none | none |
| Service Bus | Data Owner | Data Sender + Data Receiver | Data Owner |
| Blob Storage | Blob Data Owner | Blob Data Contributor | none |
| Key Vault | Administrator | Secrets User | none |
| App Configuration | owner role | Data Reader | owner role |
| ACR | AcrPush | AcrPull | AcrPush |
| Redis | access policy | access policy | access policy |
| SQL | none in Bicep | none in Bicep | `db_owner` (non-production only) |

Check performed: the App Service and Container Apps modules use only the app identity. The owner identity is used only for SQL and deployment scripts, so its broad rights are not exposed to runtime apps.

## 5. Findings not changed (deferred)

| Finding | Why deferred | Trigger |
| :--- | :--- | :--- |
| The app identity has no SQL role anywhere in the repo, and how the apps connect to SQL is not defined in this Bicep. | Needs investigation first. When fixed, the app should get `db_datareader` and `db_datawriter`, not `db_owner`. | When SQL is added to `azure-profile.bicep`. |
| The app identity has Blob Data Contributor (read, write, delete). Tighter: API gets Reader, renderer gets Contributor. | The renderer's Container Apps identity is not defined in this Bicep yet. | When the renderer is deployed to Container Apps with its own identity. |
| Service Bus Sender/Receiver is granted at namespace level, not per queue. | Low value for this project. | Optional. |

## 6. Things worth remembering
- A setting like `disableLocalAuth: true` makes leftover key-based code or secrets dead weight. Finding and removing those is part of hardening.
- Secure defaults in shared modules protect future resources, not just today's.
- Reviewing is not hardening by itself. Only the three changes above altered what would be deployed.
- Edits made through the editor tooling sometimes did not reach disk during this item. Always verify on disk.
