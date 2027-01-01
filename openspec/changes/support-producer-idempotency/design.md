# Design

## Context

The writer owns neither commit nor rollback. Dispatch cleanup and claim-check uploads have independent lifetimes.

## Goals / Non-Goals

Deduplicate outgoing work. Applications still own business uniqueness and receiver safety.

## Decisions

Use a separate primary key over a digest of the exact scope. Lock the key or gap with UPDLOCK and HOLDLOCK through transaction completion. Use INSERT OUTPUT INTO so the outbox and key are written by one statement. Replace expired keys using SQL UTC time. Compare a digest of frozen inline bytes and ordered effective headers excluding generated ID before uploading payloads. Keep unkeyed calls independent of migration 007.

## Risks / Trade-offs

Long transactions can block other keys. Retry deadlocks at transaction scope. Serializer changes may conflict. Operators prune expired rows independently. External uploads can survive rollback.
