param name string
param location string
param storage string
param insights string
param sql string
param bus string
param subnet string
param benchmark bool
param dispatcher bool = false

resource store 'Microsoft.Storage/storageAccounts@2023-05-01' existing = {
  name: storage
}
resource listen 'Microsoft.ServiceBus/namespaces/queues/authorizationRules@2024-01-01' existing = {
  name: '${bus}/minibus-benchmark/Listen'
}

resource plan 'Microsoft.Web/serverfarms@2024-04-01' = {
  name: name
  location: location
  kind: 'functionapp'
  sku: { name: 'FC1', tier: 'FlexConsumption' }
  properties: { reserved: true }
}

var settings = benchmark ? [
  { name: 'BenchmarkConsent', value: 'isolated' }
  { name: 'BenchmarkQueue', value: 'minibus-benchmark' }
  { name: 'BenchmarkSql', value: sql }
  { name: 'BenchmarkBus', value: listen.listKeys().primaryConnectionString }
  { name: 'AzureWebJobsStorage', value: 'DefaultEndpointsProtocol=https;AccountName=${storage};AccountKey=${store.listKeys().keys[0].value};EndpointSuffix=${environment().suffixes.storage}' }
] : [
  { name: 'AzureWebJobsStorage__accountName', value: storage }
  { name: 'ServiceBus__fullyQualifiedNamespace', value: '${bus}.servicebus.windows.net' }
  { name: 'BillingSqlEnabled', value: 'true' }
  { name: 'BillingSql', value: sql }
]

resource site 'Microsoft.Web/sites@2024-04-01' = {
  name: name
  location: location
  kind: 'functionapp,linux'
  identity: { type: 'SystemAssigned' }
  properties: {
    serverFarmId: plan.id
    virtualNetworkSubnetId: subnet
    httpsOnly: true
    functionAppConfig: {
      deployment: {
        storage: {
          type: 'blobContainer'
          value: '${store.properties.primaryEndpoints.blob}packages'
          authentication: { type: 'SystemAssignedIdentity' }
        }
      }
      runtime: { name: 'dotnet-isolated', version: '10.0' }
      scaleAndConcurrency: { maximumInstanceCount: 40, instanceMemoryMB: 2048 }
    }
    siteConfig: {
      minTlsVersion: '1.2'
      ftpsState: 'Disabled'
      appSettings: concat(settings, [
        { name: 'APPLICATIONINSIGHTS_CONNECTION_STRING', value: insights }
      ], dispatcher ? [
        { name: 'BillingOutboxDispatchSchedule', value: '*/10 * * * * *' }
      ] : [])
    }
  }
}

resource blobAccess 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: store
  name: guid(store.id, site.id, 'host')
  properties: {
    principalType: 'ServicePrincipal'
    principalId: site.identity.principalId
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', 'b7e6dc6d-f1e8-4753-8033-0f276bb0955b')
  }
}
output principal string = site.identity.principalId
