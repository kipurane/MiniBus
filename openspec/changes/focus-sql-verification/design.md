# Design

## Context

Three fixtures accept the SQL test connection. SQL acceptance replaces the Service Bus sender with a recording sender.

## Goals / Non-Goals

Run those fixtures serially against one disposable database server. Keep the existing integration gate and full run unchanged.

## Decisions

Select the mssql service in the existing isolated Compose project. Reuse runtime discovery, readiness, scoped credentials, process ownership, TRX validation and teardown. Match a literal substring against discovered fully qualified SQL facts before startup. Build VSTest filters from the matched names.

## Risks / Trade-offs

The selection depends on the existing infrastructure fact naming convention. Require nonempty results and every selected case. Keep filter text and credentials out of JSON reports.
