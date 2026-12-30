param name string
param location string
param benchmark bool

resource bus 'Microsoft.ServiceBus/namespaces@2024-01-01' = {
  name: name
  location: location
  sku: { name: 'Standard' }
  properties: { minimumTlsVersion: '1.2' }
}

var inputQueue = 'billing-queue'
var timeoutQueue = 'billing-timeouts'
var names = benchmark ? ['minibus-benchmark'] : [
  inputQueue
  timeoutQueue
  'billing-receipts'
  'inventory-queue'
]
resource queues 'Microsoft.ServiceBus/namespaces/queues@2024-01-01' = [for queue in names: {
  parent: bus
  name: queue
  properties: {
    requiresSession: false
    requiresDuplicateDetection: false
  }
}]
resource receiver 'Microsoft.ServiceBus/namespaces/authorizationRules@2024-01-01' = if (benchmark) {
  parent: bus
  name: 'Receiver'
  properties: { rights: ['Manage', 'Listen', 'Send'] }
}
resource driver 'Microsoft.ServiceBus/namespaces/queues/authorizationRules@2024-01-01' = if (benchmark) {
  name: '${name}/minibus-benchmark/Send'
  properties: { rights: ['Send'] }
  dependsOn: [queues]
}

resource topic 'Microsoft.ServiceBus/namespaces/topics@2024-01-01' = if (!benchmark) {
  parent: bus
  name: 'domain-events'
}
resource billing 'Microsoft.ServiceBus/namespaces/topics/subscriptions@2024-01-01' = if (!benchmark) {
  parent: topic
  name: 'billing'
}
// Replace the implicit match-all rule.
resource rule 'Microsoft.ServiceBus/namespaces/topics/subscriptions/rules@2024-01-01' = if (!benchmark) {
  parent: billing
  name: '$Default'
  properties: {
    filterType: 'SqlFilter'
    sqlFilter: { sqlExpression: 'sys.Label = \'billing.invoice-created\'' }
  }
}

output namespaceName string = bus.name
output triggerQueues array = [inputQueue, timeoutQueue]
output queueNames array = names
