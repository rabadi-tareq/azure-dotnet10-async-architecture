# Running AsyncTickets on Azure (Dev Profile)

Deploys the Azure services that the current roadmap item needs, using the cheapest SKUs. It starts with Azure Managed Redis and grows as more services are added to `infra/azure-profile.bicep`. Nothing outside the profile is deployed.

> Azure resources cost money while they exist. Read "Cost" and "Remove everything" before you deploy.

## Prerequisites
- An Azure subscription you can use for testing (only test resources should live in it).
- A service principal (Microsoft Entra app registration) with the **Contributor** role on that subscription.
- A GitHub repo secret named `AZURE_CREDENTIALS` containing:

```json
{
  "clientId": "<application (client) ID>",
  "clientSecret": "<client secret value>",
  "tenantId": "<directory (tenant) ID>",
  "subscriptionId": "<subscription ID>"
}
```

Never commit these values. They live only in GitHub secrets.

## What gets created
| Resource | Notes |
|---|---|
| Resource group `rg-asynctickets-azure-<region>` | Holds everything below. |
| Azure Managed Redis cluster (`Balanced_B0`, high availability off) | Access keys are disabled. Only Microsoft Entra ID can sign in. |

Each service is switched on by a parameter in `infra/azure-profile.bicep` (for example `deployRedis`). Later roadmap items add their own services and parameters.

## Deploy
1. Open the repo on GitHub, then **Actions**, then **Azure Deploy**.
2. Choose **Run workflow**. The region defaults to `eastus`.
3. The workflow:
   1. Logs in with `AZURE_CREDENTIALS`.
   2. Deploys `infra/azure-profile.bicep` at subscription scope.
   3. Grants the service principal data access to Redis.
   4. Connects to Redis with a Microsoft Entra token (no key) and does a set/get.
4. The last step prints `PASS: keyless Entra access to Managed Redis works.` when it succeeds.

The workflow runs only when you start it. Nothing deploys on push or on a schedule.

## Cost
| Resource | Price (East US, pay-as-you-go) |
|---|---|
| Managed Redis `Balanced_B0` | about $0.016 per hour (about $0.38 per day, about $11.70 per month) |

A short test session costs a few cents. It keeps billing for as long as the resources exist, so remove them afterward.

## Remove everything
Delete the resource group `rg-asynctickets-azure-<region>` in the Azure portal, or run a cleanup workflow that deletes the test resource groups of the subscription. Some services keep their names reserved after deletion (soft-delete); Redis does not.

## Troubleshooting
- **Workflow not listed in Actions:** a manual workflow appears only after its file is on the default branch.
- **Login fails:** check that `AZURE_CREDENTIALS` is valid JSON and the client secret has not expired.
- **Deployment is denied:** the service principal needs Contributor on the subscription.
- **Keyless test fails with a permission error:** the Redis access policy can take a minute to apply. The step retries for about two minutes. If it still fails, read the step output.
- **Region not available:** run the workflow again with another region.

## Notes
- The scripts and Bicep files are the source of truth for how everything is deployed. Read them for details.
- The local profile (`local/instructions.md`) is unaffected and still costs nothing.
