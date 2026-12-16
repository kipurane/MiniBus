## 1. Review workflow

- [x] 1.1 Write a checklist for task evidence and human archive review. Walk through a partially covered task and a verified artifact.
- [x] 1.2 Link the checklist from contributor guidance and surface it in both OpenSpec operations. Verify links, CLI instructions and task counts.

## Verification

- **1.1** — Walked through task 2.1 of `add-service-bus-inspection` using `openspec/review-checklist.md`. At `43f45d6`, the settings tests used the internal broker runner. The public invalid-limit test could not establish settings coverage. The checklist leaves that task open. At `767fea5`, the missing-setting test calls the public program. The example records that outcome separately from successful configuration. For a verified artifact, the archive instruction output below establishes that reviewers receive the checklist path.
- **1.2** — Checked the links from `README.md`, `AGENTS.md` and `openspec/backlog.md` against their target files. Ran `openspec instructions apply` and `openspec instructions archive` with `--change add-review-checklist --json`. Both returned the corresponding guidance from `openspec/config.yaml`. The apply result counted only the two planned tasks.

## Archive review

Pending human assessment on the final revision. Record the decision in the PR before archiving.
