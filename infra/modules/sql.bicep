param name string
param location string
param adminGroup string
param adminId string
param database string

resource server 'Microsoft.Sql/servers@2023-08-01' = {
  name: name
  location: location
  properties: {
    minimalTlsVersion: '1.2'
    administrators: {
      administratorType: 'ActiveDirectory'
      principalType: 'Group'
      tenantId: tenant().tenantId
      login: adminGroup
      sid: adminId
      azureADOnlyAuthentication: true
    }
  }
}
resource db 'Microsoft.Sql/servers/databases@2023-08-01' = {
  parent: server
  name: database
  location: location
  sku: { name: 'S0' }
}
output connection string = 'Server=tcp:${server.properties.fullyQualifiedDomainName},1433;Database=${db.name};Encrypt=True;Authentication=Active Directory Managed Identity'

param subnet string
resource networkRule 'Microsoft.Sql/servers/virtualNetworkRules@2023-08-01' = {
  parent: server
  name: 'functions'
  properties: { virtualNetworkSubnetId: subnet }
}
