## Context

OpenSpec tracks checkbox progress. A checked task can still lack evidence for part of its scope.

## Goals / Non-Goals

Make evidence easy to inspect at task completion and again before archive. Avoid automated approval or a second set of tracked tasks.

## Decisions

Keep one checklist under openspec/ and point readers to it from the repository and OpenSpec workflow. Record task IDs and evidence in the existing tasks file or link to a review record. Keep the final human assessment separate from implementation progress.

## Risks / Trade-offs

References can go stale. Reviewers should recheck the final revision and reopen unsupported tasks. Plain text evidence avoids inflating OpenSpec task counts.
