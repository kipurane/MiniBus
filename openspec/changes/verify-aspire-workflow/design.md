# Design

## Context

The existing runner already allocates loopback ports and verifies container mappings and emulator topology. Manual Aspire uses persistent names. The seed command reads ServiceBus from its environment. Inventory keeps reservations in memory and logs them.

## Goals / Non-Goals

Exercise the real sample without new Azure dependencies, production endpoints or persistent changes to developer settings. Machine-readable reporting remains separate work.

## Decisions

Use a Python driver and the same isolated connection settings for the AppHost and seed. Use session containers, explicit ports and a fresh project name. Follow the schema completion gate through the three SQL tooling queries. Observe Inventory through Aspire resource logs. Allow only known progress markers and check names in diagnostics.

## Risks / Trade-offs

The Inventory marker depends on sample logging. A missing marker fails verification. Graceful shutdown lets Aspire release its network. Verify cleanup independently. Serialize builds sharing output directories.
