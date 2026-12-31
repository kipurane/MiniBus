## ADDED Requirements

### Requirement: Shared preparation across delivery paths
Functions and Service Bus SHALL use the first nonblank correlation header, broker correlation, original ID, message ID header or broker ID. New handler operations SHALL propagate safe application headers, correlation and current delivery causation with independent identities and payloads.

#### Scenario: Schedule another attempt
- **WHEN** a delayed retry is scheduled with blank or missing correlation
- **THEN** the retry uses the shared fallback before replacing the delivery ID and retains original identity, recovery metadata and body

#### Scenario: Snapshot mutable operations
- **WHEN** a handler sends, publishes and schedules mutable data from a retried parent without correlation
- **THEN** both direct and SQL delivery reflect each call's values and due time, without inheriting parent delivery or claim-check metadata

#### Scenario: Replay a stored operation twice
- **WHEN** dispatch repeats after uncertain acknowledgement
- **THEN** each attempt uses the stored outgoing ID, body, reference and correlation without reserializing or uploading again
