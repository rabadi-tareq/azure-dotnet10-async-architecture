# Item 3 Hand-off: Security & IAM Boundary Hardening

## Start here
Read `steps/AsyncTickets Project Master Plan.md` (Item 3 section) first. Then wait for the user's instruction.

## Goal
Understand the Azure security and identity concepts involved. Do not build a full security program.

**Done when:** the keyless settings are reviewed and understood, the Service Bus `listKeys` secrets are removed, and the managed identity role assignments are reviewed.

**Azure session:** not needed. Review plus one Bicep fix.

## Scope
- Review which `infra/` resources enforce keyless access (ACR admin user, App Configuration, Key Vault RBAC, SQL Entra-only, Service Bus, Storage shared keys) and why each setting matters.
- Fix the contradiction in `infra/modules/application-post-config.bicep`: it reads Service Bus keys with `listKeys` and stores them in Key Vault while Service Bus has `disableLocalAuth: true`.
- Review managed identity role assignments: which identity has which data-plane role, and is each least privilege.
- Do not change application code. Keep the local Docker profile working.

## Current state (after Item 2)
- Item 1 (local Docker profile) and Item 2 (Azure Managed Redis, keyless Entra, verified in Azure) are COMPLETE.
- `infra/azure-profile.bicep` is a small subscription-scope reusable profile with service toggles (currently only `deployRedis`). Item 3 changes to other modules may not be deployable through it yet; compile-check with `az bicep build`.
- Manual workflow `.github/workflows/azure-deploy.yml` (secret `AZURE_CREDENTIALS`) deploys and runs a keyless Redis test. The owner runs the cleanup workflow afterward.
- Upstream `infra/main.bicep`, `azure.yaml` and inherited workflows were deleted on purpose to prevent expensive accidental deployments.

## Working rules
- One issue at a time, minimal communication, make small decisions autonomously.
- Do not deploy to Azure from the assistant. Do not run or poll long-running local scripts; ask the user.
- Non-Markdown edits (.bicep, .json, .yml) sometimes do not persist. Verify size or a key line on disk; if missing, write via terminal (temp .txt, splice, delete).
- Terminal output requests to the user: one command at a time, append `2>&1 | clip`.
- Update this item's status in the master plan when done; save notes in `steps/`.
