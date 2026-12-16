## ADDED Requirements

### Requirement: Accurate broker diagnostics
The public CLI SHALL use the supplied settings resolver for broker operations and write sanitized metadata and diagnostics asynchronously.

#### Scenario: Settings are isolated
- **WHEN** a caller supplies only the required setting or omits it
- **THEN** each valid broker command uses only that setting or reports its name before contacting Service Bus

#### Scenario: A successful inventory response omits counts
- **WHEN** a queue or subscription omits either runtime count
- **THEN** only missing counts appear unavailable and reported zero remains zero in tables and JSON

#### Scenario: Service failures
- **WHEN** the SDK reports a busy service or wraps an HTTP failure
- **THEN** the CLI reports the applicable failure without exception details and exits unsuccessfully

#### Scenario: Metadata fallbacks
- **WHEN** a bounded peek lacks broker correlation or primary type metadata
- **THEN** the result uses MiniBus correlation and resolves type from subject then the first nonempty enclosed identity where available
- **AND** output retains the existing five fields and respects the requested limit
