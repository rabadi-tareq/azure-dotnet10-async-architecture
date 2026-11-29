targetScope = 'subscription'

/*
** AsyncTickets Azure execution profile
**
** Deploys only the services switched on below, using the cheapest dev SKUs.
** Each roadmap item that needs Azure adds its module and toggle here.
** Deploy with: az deployment sub create (see azure/instructions.md).
*/

// ========================================================================
// PARAMETERS
// ========================================================================

@description('A short name for the environment. Used in resource group and resource names.')
@minLength(2)
@maxLength(12)
param environmentName string = 'asynctickets'

@description('The Azure region for all resources.')
param location string = 'eastus'

@description('The object ID of the identity that is granted Redis data access (the identity running the keyless test).')
param principalId string

@description('Deploy Azure Managed Redis (Item 2).')
param deployRedis bool = true

@description('The tags to associate with all resources.')
param tags object = {
  workload: 'asynctickets'
  profile: 'azure-dev'
}

// ========================================================================
// VARIABLES
// ========================================================================

var resourceToken = toLower(uniqueString(subscription().id, environmentName, location))

// ========================================================================
// AZURE RESOURCES
// ========================================================================

resource resourceGroup 'Microsoft.Resources/resourceGroups@2024-03-01' = {
  name: 'rg-${environmentName}-azure-${location}'
  location: location
  tags: tags
}

/*
** Azure Managed Redis
*/

module redis './core/database/azure-managed-redis.bicep' = if (deployRedis) {
  name: 'redis-${resourceToken}'
  scope: resourceGroup
  params: {
    name: 'redis-${resourceToken}'
    location: location
    tags: tags
    sku: 'Balanced_B0'
    // Diagnostics are off: no Log Analytics workspace is deployed, to avoid extra cost.
    diagnosticSettings: {
      logRetentionInDays: 0
      metricRetentionInDays: 0
      enableLogs: false
      enableMetrics: false
    }
    users: [
      {
        alias: 'deployment-principal'
        objectId: principalId
      }
    ]
  }
}

// ========================================================================
// OUTPUTS
// ========================================================================

output AZURE_RESOURCE_GROUP string = resourceGroup.name
output REDIS_HOST_NAME string = deployRedis ? redis!.outputs.hostName : ''
output REDIS_PORT int = deployRedis ? redis!.outputs.port : 0
