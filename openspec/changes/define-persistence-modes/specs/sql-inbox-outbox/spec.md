## ADDED Requirements

### Requirement: SQL writes follow the processor persistence mode
The processor SHALL apply the same inbox reservation and outbox capture rules for MiniBus-owned sessions and sessions created over an application transaction.

#### Scenario: Both enabled by default
- **WHEN** a delivery produces outgoing operations and its transaction commits
- **THEN** one inbox row and one set of outbox rows persist across redelivery, with no direct sends

#### Scenario: Inbox only
- **WHEN** the outbox is disabled and the inbox is enabled
- **THEN** a committed delivery leaves one inbox row and no outbox rows, and its duplicate produces no additional direct sends

#### Scenario: No processing session
- **WHEN** both switches are disabled or outbox-only configuration is rejected
- **THEN** even a registered SQL session factory receives no request and neither table changes

#### Scenario: Caller rollback allows redelivery
- **WHEN** the caller rolls back after processing in either inbox mode
- **THEN** neither table retains the attempt, redelivery can run again and any direct dispatch remains visible
- **AND** the caller retains ownership of its transaction on success and duplicate detection
