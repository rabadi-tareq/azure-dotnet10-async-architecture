# Item 3 Review Notes: Security & IAM Boundary Hardening

## Changes made
- `infra/modules/application-post-config.bicep`: removed the Service Bus `listKeys` Key Vault secrets (primary and secondary), the Service Bus lookups that only fed them, and the four parameters that became unused. Compiles with exit code 0 and no warnings.
- `infra/modules/application-resources.bicep`: removed the unused `manage-render-queue-policy` SAS rule from the `ticket-render-requests` queue. Service Bus has `disableLocalAuth: true`, so SAS keys could not be used anyway. Compiles with exit code 0.
- Nothing here is reachable from `infra/azure-profile.bicep` yet (it only deploys Redis), so no change affects the current Azure deployment.

## Keyless settings reviewed
| Resource | Setting | Why it matters |
| :--- | :--- | :--- |
| Service Bus | `disableLocalAuth: true`, no SAS rules | Only Entra tokens are accepted. |
| App Configuration | `disableLocalAuth: true` | Access keys in connection strings are off. |
| Key Vault | `enableRbacAuthorization: true` | Permissions via Azure RBAC, auditable per identity. |
| SQL | `azureADOnlyAuthentication: true` | No SQL logins or passwords. |
| ACR | `acrAdminUserEnabled: false` | No shared admin credential; pulls use AcrPull. |
| Redis | `accessKeysAuthentication: 'Disabled'` | Done in Item 2. |
| Storage (app account) | `allowSharedKeyAccess: false` | Account keys grant full control; this forces Entra and RBAC. |

Open flag (not changed): `infra/core/storage/storage-account.bicep` defaults to `allowSharedKeyAccess = true` and `allowBlobPublicAccess = true`. Only the app's storage account overrides the first one.

## Role assignments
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

## Least-privilege findings (not changed)
1. SQL: the app identity gets no SQL role anywhere in the repo. Find out how the apps connect before SQL joins the Azure profile. The app identity should get `db_datareader` and `db_datawriter`, not `db_owner`.
2. Service Bus: the app identity has Sender and Receiver at namespace level. Acceptable; per-queue scoping is probably not worth it.
3. Blob: the app identity has Contributor. Reader for the API and Contributor for the renderer would be tighter, depending on how identities are assigned in Container Apps.
4. The owner identity has Contributor on the resource group and owner-level data roles. This is acceptable for a deployment-time identity as long as it is never attached to runtime apps (to be confirmed).

## Scope extension (approved)
- `infra/core/storage/storage-account.bicep`: `allowBlobPublicAccess` and `allowSharedKeyAccess` now default to `false`. The only caller (`application-resources.bicep`) already set shared key off; public blob access was the real exposure. Module and caller compile with exit 0.
- Owner identity check: it is used only for SQL and deployment scripts; App Service and Container Apps use the app identity only. No change needed.

## Deferred (triggers)
- SQL app-identity role: when SQL is added to `azure-profile.bicep`.
- Blob Reader/Contributor split: when the renderer is deployed to Container Apps with its own identity.
- Service Bus per-queue scoping: optional, low value.
