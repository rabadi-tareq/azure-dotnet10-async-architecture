# Item 2 Session Milestones

1. **Redis migration:** Azure Cache for Redis was replaced with Azure Managed Redis (Balanced_B0). Access keys are disabled and the app uses keyless Entra auth. The local Docker profile still works.
2. **Reusable Azure profile:** `infra/azure-profile.bicep` is a small subscription-scope entry point with per-service toggles, starting with Redis. It replaces the upstream all-in-one template.
3. **Safety cleanup:** The upstream `main.bicep`, `azure.yaml` and inherited workflows were deleted, so nothing expensive can deploy by accident.
4. **Automated deployment:** A manual GitHub workflow (`azure-deploy.yml`) authenticates with a service principal, deploys the profile and runs a keyless Redis test. Cleanup stays in the owner's separate workflow.
5. **Verified in Azure:** The keyless Entra SET/GET returned PASS against the deployed cluster, for a few cents of cost.
6. **Docs and roadmap:** `azure/instructions.md` was written, the master plan and Item 2 plan were updated, and `steps/item3-handoff.md` was created for the next session.
