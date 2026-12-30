@discriminator('kind')
type profile = {
  kind: 'billing'
} | {
  kind: 'benchmark'
  @minValue(1)
  budgetUsd: int
  @minValue(1)
  @maxValue(24)
  hours: int
}

param workload profile
param adminGroup string
param adminId string
param location string = resourceGroup().location
param startedUtc string

var limitsConfig = union({ hours: 0, budgetUsd: 0 }, workload)
var benchmark = workload.kind == 'benchmark'
var prefix = 'mb${uniqueString(resourceGroup().id, workload.kind)}'
var roles = benchmark ? ['receiver'] : ['worker', 'dispatcher']

resource network 'Microsoft.Network/virtualNetworks@2024-05-01' = {
  name: prefix
  location: location
  properties: {
    addressSpace: { addressPrefixes: ['10.35.0.0/16'] }
    subnets: [
      {
        name: 'functions'
        properties: {
          addressPrefix: '10.35.0.0/24'
          delegations: [
            { name: 'flex', properties: { serviceName: 'Microsoft.App/environments' } }
          ]
          serviceEndpoints: [{ service: 'Microsoft.Sql' }]
        }
      }
    ]
  }
}
var subnet = network.properties.subnets[0].id!

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: prefix
  location: location
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 30
  }
}
resource monitor 'Microsoft.Insights/components@2020-02-02' = {
  name: prefix
  location: location
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: logs.id
  }
}

module broker 'modules/broker.bicep' = {
  name: 'broker'
  params: { name: prefix, location: location, benchmark: benchmark }
}
module sql 'modules/sql.bicep' = {
  name: 'sql'
  params: {
    name: prefix
    location: location
    adminGroup: adminGroup
    adminId: adminId
    database: benchmark ? 'MiniBusBenchmark' : 'MiniBus'
    subnet: subnet
  }
}
module payloads 'modules/storage.bicep' = if (!benchmark) {
  name: 'payloads'
  params: { name: '${prefix}payloads', location: location, container: 'minibus-payloads' }
}
module storage 'modules/storage.bicep' = [for (role, i) in roles: {
  name: 'storage-${role}'
  params: { name: '${prefix}host${i}', location: location, container: 'packages', allowKeys: benchmark }
}]
module hosts 'modules/host.bicep' = [for (role, i) in roles: {
  name: role
  params: {
    name: '${prefix}-${role}'
    location: location
    storage: storage[i].outputs.account
    insights: monitor.properties.ConnectionString
    sql: sql.outputs.connection
    bus: broker.outputs.namespaceName
    subnet: subnet
    benchmark: benchmark
    dispatcher: role == 'dispatcher'
  }
}]
module permissions 'modules/access.bicep' = if (!benchmark) {
  name: 'billing-access'
  params: {
    bus: broker.outputs.namespaceName
    triggerQueues: broker.outputs.triggerQueues
    queues: broker.outputs.queueNames
    payloadAccount: benchmark ? '' : payloads!.outputs.account
    worker: hosts[0].outputs.principal
    dispatcher: benchmark ? '' : hosts[1].outputs.principal
  }
}

output resourcePrefix string = prefix
output identities array = [for (role, i) in roles: {
  app: '${prefix}-${role}'
  principal: hosts[i].outputs.principal
}]
output limits object = workload.kind == 'benchmark' ? {
  budgetUsd: limitsConfig.budgetUsd
  stopUtc: dateTimeAdd(startedUtc, 'PT${limitsConfig.hours}H')
} : {}
