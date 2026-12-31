## Context

Direct sends and SQL capture already use MiniBusClaimCheckMessageTransformer. Only SQL defers offload until persistence. Received correlation falls back to the original ID, but the standalone scheduler copies blank headers.

## Goals / Non-Goals

Keep one policy for correlation, child propagation and replay. Preserve pipeline ordering, missing-ID handling, deterministic IDs, sessions, routing and settlement. No new store or schema.

## Decisions

Use transport-independent Core helpers with string inputs. Keep the cached child template and per-operation copies. Copy headers with the authoritative message ID for SQL producers, retries and replay before passing stored bodies to the transformer. SQL producers reject recovery and claim-check headers using the same classification as child filtering. Keep retry hashing, session validation and broker mapping in the adapter. Reuse prepared bytes to avoid writing a second blob.

## Risks / Trade-offs

Standalone retries can now carry a fallback correlation. Test distinct sources and blanks. An old outbox row can contain a historical identity, so fill absent metadata only and preserve its wire type.
