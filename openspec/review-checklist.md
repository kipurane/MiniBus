# OpenSpec review checklist

Use this checklist before checking off a task and again before archiving the change. Keep evidence under **Verification** in the change’s `tasks.md` or link to a review record from there. Use plain text or a table so OpenSpec counts only implementation tasks.

## Before marking a task complete

- [ ] Read the whole task against the proposal and applicable spec scenarios. Identify each promised outcome, including failure cases and the entry point being tested.
- [ ] For multi-step behavior, assert the observable result after each significant transition, before taking the next action. For example, verify that replay publishes once before redelivering the original, then verify that the publish count stays unchanged.
- [ ] Exercise public entry points with independently constructed inputs. Where a helper supplies metadata, also test missing metadata and verify the documented fallback or rejection. For example, deliver the same ID-less envelope twice, then deliver a separate envelope with the same body.
- [ ] For identity lookups, use distinct endpoint, message, outgoing and correlation IDs so a lookup on the wrong field fails. Vary one field at a time and assert near matches are excluded. For paged filters, check every page and the final cursor. For inferred relationships, verify the related record selected through the public entry point.
- [ ] For ordered fallbacks, supply distinct valid values together and assert which wins. Repeat with the preferred value missing, blank and malformed while a valid alternative remains. Verify the documented fallback or rejection in each case, including when no source is valid.
- [ ] For counts split into mutually exclusive buckets, test complete, mixed, all-unknown and empty inputs. In each output format, verify that bucket counts plus explicitly reported unknowns equal the independently counted records in scope. For a bounded sample, reconcile against the sample size and keep an unavailable population total distinct from zero.
- [ ] Map the task ID to specific evidence. Cite the implementation path and symbol, named test, or verified artifact and location. Explain what each reference proves.
- [ ] Check the result. Record the command and outcome or the manual steps and observation. For required hosted checks, include the run URL and revision. Identify skipped, filtered, blocked or unverified cases.
- [ ] Check off the task only when the evidence covers every promised outcome. Otherwise leave it open or reopen it and record what remains.

For example, a test that calls an internal broker runner can verify formatting. A task that also promises public CLI settings resolution stays open until a check exercises the public entry point with the relevant settings.

Use one row per task, adding rows when outcomes need separate evidence.

| Task ID | Outcome | Implementation, test or artifact | Check and observed result | Remaining gaps |
| --- | --- | --- | --- | --- |
| 2.1 | Missing broker settings reach the public CLI | `MiniBusBrokerCliTests.Run_MissingSettingReportsItsName` at `767fea5` | Inspected the test. It calls `MiniBusToolingCliProgram.RunAsync` and checks the named setting and failure exit code. | Also verify successful broker-only and SQL-only configuration before closing 2.1. |

## Before archiving

- [ ] Compare every checked task with its evidence on the final revision. Follow the references and rerun affected checks if the work changed.
- [ ] Read the proposal and applicable scenarios again. Look for requirements missing from the task list, partial coverage and unresolved failures. Record gaps and add or reopen tasks before proceeding.
- [ ] Have a human reviewer record the final assessment in the PR or review record. Include the reviewer, revision, decision (ready or needs work) and any remaining concerns. Leave archival pending until the reviewer confirms coverage.

OpenSpec validation checks structure. Task totals, green CI and an agent’s summary can help a reviewer find evidence. None supplies human approval.
