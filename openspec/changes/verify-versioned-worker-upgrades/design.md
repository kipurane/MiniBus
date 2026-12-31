## Context

SQL uses the full assembly-qualified data name alongside correlation. Message aliases cover only wire contracts.

## Goals / Non-Goals

Exercise application assembly changes with the existing isolated SQL and emulator workflow. No framework upgrade or automatic database migration.

## Decisions

Compile each revision's contract and handler in a dedicated project. Share a pinned state assembly. Compare the registered data keys ordinally with an independent release baseline so a simultaneous change in both builds also fails. Retain the single process for deterministic interleaving and existing cleanup ownership.

## Risks / Trade-offs

Distinct worker assembly names permit side-by-side loading. The offline negative check isolates version drift. A stable key still requires compatible JSON and schema. Operators must migrate incompatible keys during a coordinated pause.
