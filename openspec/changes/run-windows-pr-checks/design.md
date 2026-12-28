# Design

## Context

The Python runner tests exercise Unix process groups. The offline filter returns before any service probes or process management.

## Goals / Non-Goals

Exercise the solution on Windows. Porting the full runner and running containers are separate backlog items.

## Decisions

Add a portable `quick dotnet` selection that shares restore, build, filter validation, serial testing and failure propagation with `quick solution`. Passing arguments through Python keeps PowerShell from interpreting filter operators. Keep runner and emulator skip checks on Ubuntu. Neither the client nor service cleanup is needed.

## Risks / Trade-offs

A separate hosted job costs runner minutes. A hosted run verifies Windows paths and SDK behavior that local tests cannot cover.
