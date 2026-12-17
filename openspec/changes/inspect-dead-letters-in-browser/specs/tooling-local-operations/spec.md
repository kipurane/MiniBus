# Spec Delta

## ADDED Requirements

### Requirement: Read-only web dead-letter inspection
The local tooling API and UI SHALL support an explicitly requested, bounded peek at one Service Bus DLQ using server-side configuration independent of SQL.

#### Scenario: Inspect one queue or subscription
- **WHEN** a user selects a queue or a topic and subscription with broker settings configured
- **THEN** the API peeks only at that DLQ, returning at most the requested limit, defaulting to 20
- **AND** repeated peeks leave messages unlocked and unsettled by the tooling

#### Scenario: Reject invalid targets or limits
- **WHEN** the request specifies incomplete or conflicting targets or a limit outside 1 through 100
- **THEN** the API rejects it before contacting Service Bus

#### Scenario: Limit visible data
- **WHEN** a peek succeeds
- **THEN** the API and UI expose only message ID, optional correlation ID, enqueue time, sequence number and optional message identity per message
- **AND** neither surface offers retry, resubmission, replay or settlement

#### Scenario: Broker unavailable
- **WHEN** settings are missing, access is denied, the destination is missing or the service is unreachable
- **THEN** the UI distinguishes the failure from an empty DLQ without exposing secrets or raw exceptions
- **AND** configured SQL views remain usable

### Requirement: Compare a DLQ sample with the current timeline
The web UI SHALL distinguish exact correlation matches in the current sample from historical SQL timeline entries.

#### Scenario: Compare a bounded sample
- **WHEN** a user inspects a DLQ alongside a correlation timeline
- **THEN** only records with the same nonempty correlation ID are highlighted
- **AND** the UI labels the sample size and scope so a missing match makes no claim about delivery

#### Scenario: Change selection during a peek
- **WHEN** the user changes destination or correlation before a peek finishes
- **THEN** an older response or error cannot overwrite the current selection or show stale matches

#### Scenario: Cancel obsolete requests
- **WHEN** a peek is superseded, its target or limit changes, the submitted correlation changes, or the view unmounts
- **THEN** the browser aborts the obsolete request and ignores late results and errors
- **AND** list navigation and replacement timeline searches cancel only their own obsolete reads

### Requirement: Packaged browser verification
The repository SHALL provide a repeatable browser check of the packaged Web app against a local Service Bus emulator on pull requests.

#### Scenario: Verify a populated sample
- **WHEN** the check runs against a disposable queue with two dead letters
- **THEN** repeated peeks show the same bounded metadata and highlight only the matching correlation
- **AND** an independent receiver can still receive both messages immediately

#### Scenario: Verify isolation and failure
- **WHEN** no broker setting is supplied to the app
- **THEN** a peek reports unavailability
- **AND** the check fails on missing prerequisites and releases owned resources after success or failure
