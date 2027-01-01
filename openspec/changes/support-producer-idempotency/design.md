# Design

## Context

The writer owns neither commit nor rollback. Dispatch cleanup and claim-check uploads have independent lifetimes.

## Goals / Non-Goals

Deduplicate outgoing work. Applications still own business uniqueness and receiver safety.

## Decisions

Resolve the quoted schema and table spelling through SQL catalog metadata on each keyed call. This preserves existing canonical keys and respects case-sensitive catalogs. Reject handler snapshots at both producer entry points so frozen headers cannot override the generated ID. Use a separate primary key over a digest of the exact scope. Lock the key or gap with UPDLOCK and HOLDLOCK through transaction completion. Use INSERT OUTPUT INTO so the outbox and key are written by one statement. Replace expired keys using SQL UTC time. Compare a digest of frozen inline bytes and ordered effective headers excluding generated ID before uploading payloads. Keep unkeyed calls independent of migration 007.

## Risks / Trade-offs

Catalog resolution adds one round trip. Renaming a table or schema changes its scope. Before upgrading a trial deployment that used noncanonical spelling, reconcile outstanding requests and wait for their retry windows to close. Long transactions can block other keys. Retry deadlocks at transaction scope. Serializer changes may conflict. Operators prune expired rows independently. External uploads can survive rollback.
