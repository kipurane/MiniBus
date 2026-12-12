# Design

## Context

The directory-only package path yielded a doubled separator. NuGet normalized the restored path, so the manifest rule missed the script. See the [reproduction](../../../docs/architecture-review.md#release-blocker).

## Goals / Non-Goals

Preserve the application deployment path and test the installed artifact. Leave schema contents, versioning and migration ownership unchanged.

## Decisions

- Specify each full path with MSBuild filename and extension metadata. Removing content would break access to the scripts.
- Pack Core and SQL into an isolated feed. Pin a temporary consumer to each SDK major and use a separate empty package cache for each restore. Compare the archive with the source files and inspect restored assets before building. Checking only the manifest would miss path normalization.
- Run the same check in a dedicated CI job without Azure credentials.

## Risks / Trade-offs

- Cached preview packages can mask changes. Use a fresh feed and package cache per run.
- A clean restore needs third-party dependencies. Allow NuGet or a local dependency source while resolving MiniBus from the new packages.
