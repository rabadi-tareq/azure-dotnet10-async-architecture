# How keyless authentication works in this solution

"Keyless" means no connection string, key or password is stored anywhere. The app proves who it is with an Entra ID token, and each Azure service checks that identity against its own permissions.

## The three parts

1. **Identity.** In Azure, each app (API, Web, TicketRenderer) runs with a managed identity, which is a service principal Azure creates and manages. There is no secret to leak or rotate.
   - A user-assigned identity is created once, attached to the app, and has a client ID. The code reads it from `AZURE_CLIENT_ID`.
   - A system-assigned identity is tied to the app's lifecycle.
2. **Token acquisition.** The code builds a credential object, for example `ManagedIdentityCredential` or `DefaultAzureCredential`. You can see this in `src/AsyncTickets.TicketRenderer/Program.cs` and `ServiceCollectionExtensions.cs`. The flow is:
   - The SDK calls the platform's local identity endpoint (IMDS on a VM, or an env-var-based endpoint on App Service and Container Apps).
   - Entra ID issues a short-lived JWT for a specific audience (scope). Examples are `https://storage.azure.com/.default`, `https://servicebus.azure.net/.default` and `https://redis.azure.com/.default`.
   - The SDK caches the token and refreshes it before it expires. This is why Redis tokens "refresh automatically".
3. **Authorization at the target.** The SDK sends the token as a bearer token. The service validates it and checks whether that identity has permission:
   - Blob Storage, Service Bus, Key Vault and App Configuration use Azure RBAC, with roles such as Storage Blob Data Contributor, Azure Service Bus Data Sender/Receiver, Key Vault Secrets User and App Configuration Data Reader.
   - Redis uses a Redis-specific Entra access policy, where the Redis user is the identity's object ID.
   - SQL uses an Entra user or contained database user created for the identity.

## Why `DefaultAzureCredential` works locally too

It tries several credential sources in order: environment variables, managed identity, then Visual Studio, Azure CLI and so on. The same code therefore uses your own login on your machine and the managed identity in Azure, with no code change. The `"AzureCLI"` and `"ManagedIdentity"` switch in `Program.cs` lets you pin a specific type.

## Where "keyless" is enforced

Switches like `disableLocalAuth: true` (Service Bus, App Configuration), `accessKeysAuthentication: Disabled` (Redis), shared-key access off (Storage), SQL Entra-only and the ACR admin user off turn off the key and password path entirely. Even if someone had a key, the service would refuse it. This is why the leftover `listKeys` call in Item 3 contradicts the design.

## Applied to the ticket flow

- API to Redis: token for the redis scope, checked against the Redis access policy for the API identity.
- API to Service Bus (send), TicketRenderer to Service Bus (receive, then send the completion message): token for the Service Bus scope, checked against the Data Sender/Receiver roles.
- TicketRenderer to Blob (write), API to Blob (read): token for the storage scope, checked against the Blob Data Contributor/Reader roles.
- API to App Configuration and Key Vault: the same pattern with the Data Reader and Secrets User roles.
- Container Apps to ACR (image pull): the identity needs the AcrPull role.

## Local profile

The Docker emulators (Azurite, the Service Bus emulator, Redis) use connection strings or no TLS and no Entra, selected by configuration. Keyless is an Azure-profile behavior, and that is why Azure sessions are needed to verify it.

## What Item 3 reviews

Item 3 is about the authorization side: which identity has which role, and whether each role is the least privilege it needs.
