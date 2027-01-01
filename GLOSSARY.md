# MiniBus

MiniBus coordinates reliable message processing and outgoing message dispatch.

## Message terminology

### Who handles a message?

- **Producer** — Code that creates a message. For example, a checkout API sends a command to submit an order.
- **Contract** — The message type and fields the sender and receiver agree on, such as a SubmitOrder command with an OrderId and a Total.
- **Endpoint** — A named participant such as Billing. Several workers can share that name and the same SQL inbox.
- **Worker** — A running instance of the application that processes incoming messages or sends pending outbox messages.
- **Handler** — The code that runs for a message, such as the method that creates an invoice when an order arrives.
- **Saga** — A workflow that remembers progress across messages. An invoice saga might wait for payment or a timeout.

### Which ID should I use?

- **Business ID (main ID)** — Identifies the business record. Use order-781 to find the order across checkout, billing and later refunds. Your application chooses this key.
- **Correlation ID** — Groups messages from one conversation. Search the timeline for checkout-42 to follow the order submission and the resulting invoice. A later refund can have a different correlation ID.
- **Message ID** — Identifies one logical message. Look up submit-781 in Billing’s inbox to check the order submission. The resulting invoice message has its own ID, invoice-001.
- **Saga correlation ID** — The key a saga uses to find its saved state. It can be order-781 even when the message correlation ID is checkout-42.

### How messages move and survive restarts

- **Broker** — The service that holds and delivers messages. Here, Azure Service Bus keeps messages available while a receiver is offline.
- **Transport layer** — The MiniBus code that talks to the broker. It maps headers, sends messages and schedules delivery.
- **Persistence layer** — The code that saves and loads durable state, such as inbox records, outgoing messages and saga progress in SQL.
- **Claim-check** — A reference to a payload stored separately, for example in Blob Storage. The receiver needs access to the blob to read the message body.
- **Settlement** — The receiver tells the broker what to do with a delivery. Completing removes it, abandoning allows redelivery and dead-lettering sets it aside.
- **At-least-once delivery** — The same message can arrive more than once, for example if a worker saves an invoice but crashes before completing the delivery.
- **Idempotency** — Repeating an operation has the same business effect as doing it once. For example, a payment provider can use a stable payment key to prevent a second charge.

### Processing and dispatch status

- **SQL inbox** — Records which incoming messages an endpoint has processed. While the record remains, MiniBus skips the handler if the same message ID arrives again.
- **SQL outbox** — Stores outgoing messages so a background worker (the dispatcher) can send them even if the application restarts.
- **Active backlog** — Counts outbox operations still waiting for dispatch or in progress. A falling count can mean successful sends or new quarantines.
- **Claim age** — Time since a dispatcher reserved an outbox row for sending. A day-old message can have a claim age of only seconds.
- **Expired claim** — The reservation has timed out. Another dispatcher can try the send even if the first one reached the broker. If this happens often, check worker health and send times.
- **Retry scheduled** — A send failed. The dispatcher can try again automatically at or after the listed time.
- **Quarantined** — A send failed at or beyond the attempt limit (10 by default). The row stays in SQL and automatic retries stop. Fix the cause and check whether an earlier send took effect before [requeueing the operation](docs/recover-outbox.md).
- **Dispatched** — The dispatcher recorded a successful send. Check the receiving endpoint’s inbox to see whether it processed the message.
- **Dead-lettered** — Azure Service Bus moved the message to a dead-letter queue (DLQ). Normal delivery stops. Check the reason and fix the cause before resubmitting.

## Language

**Outgoing operation**
A request to send, publish, or schedule a message as a consequence of message processing.

**Outbox batch**
A group of persisted outgoing operations claimed together for a dispatch attempt. Its outcome accounts for both successfully dispatched operations and failed operations, including those whose message identity cannot be resolved.

**Processing attempt**
One execution of processing for a received message. An immediate retry begins another attempt for the same received message.

**Prepared outgoing message**
An outgoing message whose identity and payload representation have been selected for delivery. Its payload is carried inline or through a claim-check reference.
