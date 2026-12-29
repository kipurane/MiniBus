param bus string
param queues array
param retryQueue string
param worker string
param dispatcher string

var send = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '69a216fc-b8fb-44d8-bc22-1f3c2cd27a39')
var receive = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '4f6d3b9b-027b-4f4c-9142-0e5a2a2247e0')
resource input 'Microsoft.ServiceBus/namespaces/queues@2024-01-01' existing = {
  name: '${bus}/${retryQueue}'
}
resource queue 'Microsoft.ServiceBus/namespaces/queues@2024-01-01' existing = [for name in queues: {
  name: '${bus}/${name}'
}]
resource topic 'Microsoft.ServiceBus/namespaces/topics@2024-01-01' existing = {
  name: '${bus}/domain-events'
}
resource events 'Microsoft.ServiceBus/namespaces/topics/subscriptions@2024-01-01' existing = {
  parent: topic
  name: 'billing'
}
resource listen 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: input
  name: guid(input.id, worker, receive)
  properties: {
    principalType: 'ServicePrincipal'
    principalId: worker
    roleDefinitionId: receive
  }
}
resource retry 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: input
  name: guid(input.id, worker, send)
  properties: {
    principalType: 'ServicePrincipal'
    principalId: worker
    roleDefinitionId: send
  }
}
resource subscribe 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: events
  name: guid(events.id, worker, receive)
  properties: {
    principalType: 'ServicePrincipal'
    principalId: worker
    roleDefinitionId: receive
  }
}
resource publish 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: topic
  name: guid(topic.id, dispatcher, send)
  properties: {
    principalType: 'ServicePrincipal'
    principalId: dispatcher
    roleDefinitionId: send
  }
}
resource deliver 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for (_, i) in queues: {
  scope: queue[i]
  name: guid(queue[i].id, dispatcher, send)
  properties: {
    principalType: 'ServicePrincipal'
    principalId: dispatcher
    roleDefinitionId: send
  }
}]

param payloadAccount string
resource payloads 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' existing = {
  name: '${payloadAccount}/default/minibus-payloads'
}
resource payloadAccess 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: payloads
  name: guid(payloads.id, worker, 'payloads')
  properties: {
    principalType: 'ServicePrincipal'
    principalId: worker
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', 'ba92f5b4-2d11-453d-a403-e96b0029c9fe')
  }
}
