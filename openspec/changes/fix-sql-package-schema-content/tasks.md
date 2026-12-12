# Tasks

## 1. SQL package consumption

- [x] 1.1 Add a clean consumer check and CI workflow. Confirm the check detects the current schema packaging error.
- [x] 1.2 Pack scripts with explicit paths and run the check on SDKs 10 and 11. Verify archive contents, restored build actions and successful Release builds.
- [x] 1.3 Document the check and remove the preview workaround. Verify links and update the backlog.

## 2. Distribution

- [x] 2.1 Pack the Release solution and confirm the SQL package contains the expected scripts.

## Verification

`python3 eng/verify-sql-package.py` detected doubled separators in all four paths before the fix. Afterward the archived scripts matched the source, both fresh restores reported `None` for every script and both Release consumer builds passed on SDKs 10.0.405 and 11.0.101. The Release solution pack produced 14 packages including the corrected SQL package.
