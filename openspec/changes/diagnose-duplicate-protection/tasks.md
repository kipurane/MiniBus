## 1. Diagnose protection

- [x] 1.1 Test and report mixed inbox declarations and sufficient, short and missing recovery evidence through doctor.
- [x] 1.2 Test queue and topic detection with enabled, disabled and inaccessible metadata while preserving independent checks.
- [x] 1.3 Document layer limits and report semantics, review and verify the CLI.

## Verification

Focused verification ran `dotnet test tests/MiniBus.Tooling.Cli.Tests --filter FullyQualifiedName~DoctorTests --no-restore` after review changes. All 19 passed with zero failures or skips in 1 second.

| Task | Evidence and result |
| --- | --- |
| 1.1 | `Doctor_SeparatesInboxUseFromRetention` runs the public CLI with case-distinct endpoints, mixed declarations and both formats. Equal and longer retention pass, short fails with exit 1, missing values are unavailable. `Doctor_ReportsIndependentChecksAndSanitizesInvalidInputs` covers an older manifest, invalid durations and omitted replay with claim-check at 50 and 51 seconds. The former cannot cover any positive replay interval and the latter is unknown. |
| 1.2 | The same public CLI test checks missing and malformed management settings and sanitized output. `Doctor_ReportsQueueAndTopicDetectionIndependently` tests opposite detection states, history windows and session mismatch. `Doctor_DistinguishesDeniedMissingAndUnexpectedRules` preserves denied and missing resource results while detection is unavailable. `Doctor_BrokerWarningAloneReturnsTwo` exercises both report formats and warning-only exit 2. These three tests use simulated SDK metadata through MiniBusDoctor, without live Azure. |
| 1.3 | CLI README Deployment doctor and Pages payment example explain limits. Standards and spec reviewers rechecked the missing replay boundary, explicit broker options, warning-only reports and exit precedence. Both cleared their findings. Human coverage assessment remains pending. |

For 1.3, the built CLI loaded the README example with external settings unset. Billing passed with inbox enabled and warned with it disabled. Both broker rows stayed unavailable and both runs returned 2.

`python3 eng/verify.py quick` passed 875 .NET tests including 107 CLI tests, 96 Python checks and 20 client tests, with zero failures or skips. The client build passed. The offline filter excluded live Azure Service Bus, emulator Billing, SQL acceptance, SQL persistence and reader integration, and Azure Storage integration. No delivery or persistence changes were made. The PR solution job in `.github/workflows/verify.yml` runs quick solution with emulator skip checks. Hosted CI was not verified.

`python3 eng/verify.py release` passed all five checks in 127 seconds with zero failures or skips, including local CLI installation, consumer checks, incremental packaging and publish. The temporary release workspace was removed.
