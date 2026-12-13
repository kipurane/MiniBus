## Context

Aspire selects Dashboard packages using the build host RID. npm reports affected installation paths and advisory chains separately from resolved versions.

## Goals / Non-Goals

Cover the solution and locked client including transitive dependencies. Keep publishing and automated upgrade bots out of scope.

## Decisions

Use native Linux and Apple Silicon restores with NuGet audit enabled at all levels. Promote severe and feed warnings to errors and require the expected Dashboard in restored assets. Use npm audit JSON and lockfile paths for version reporting, following indirect advisory references. Run independent jobs so one failure cannot hide the other ecosystem.

## Risks / Trade-offs

Native runners cost more than Linux alone but exercise SDK package selection. Registry outages can block a check and require a rerun.
