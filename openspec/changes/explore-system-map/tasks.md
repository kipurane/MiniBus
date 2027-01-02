## 1. Local system map

- [x] 1.1 Resolve and test exact queue and subscription routes, fan-out, self, conflicts and missing consumers.
- [x] 1.2 Implement and test context expansion, endpoint navigation, isolated endpoints and keyboard route list parity.
- [x] 1.3 Document local use, capture a browser example and verify client and package.

## Verification

- 1.1 — `npm test` passed 29 tests with zero failures or skips. In App.test.tsx, “traces exact catalog paths” checks variant union, deduplication, case-sensitive environment, identity and destination, send, schedule, unresolved destination, self and multiple subscriptions. “shows standalone scheduled paths” covers missing entity kind and retry queues. “keeps a scheduled publication” checks same-address queue exclusion and competing consumers. The first run exposed a schedule matching an unrelated subscription. SystemMap.paths now consults the variant's send and publish mappings.
- 1.2 — “traces exact catalog paths” verifies directory filter isolation, selection, ungrouped and isolated endpoints, branch counts, focus, reset and restoration. Chrome with synthetic local API responses and built assets expanded Sales with Enter. Tab and Enter selected Billing then followed Checkout in Route list. System map retained Checkout and Tab and Enter followed Billing. Focus landed on the corresponding heading at each selection. Both layouts fit 375px. Browser closed.
- 1.3 — `npm run build` passed. [Browser example](../../../docs/images/tooling-system-map.png) appears in docs/index.html. Tooling Web README covers navigation, source and limitations.
- 1.1–1.3 — Standards and specification reviewers rechecked the grouping helper, added tests and keyboard evidence. No outstanding findings. Human coverage assessment pending.
- 1.3 — `python3 eng/verify.py quick` passed 882 offline .NET, 96 Python and 29 client tests and the build, zero failures or skips. SQL Server, Azurite, emulator and live Azure cases were filtered out. No integration run for this browser-only feature. Initial release copy omitted unstaged modules (two checks passed, clean failed, incremental and publish blocked, cleanup passed). After staging, `python3 eng/verify.py release` passed all five checks including clean, incremental and publish in 48 seconds with zero failures or skips and successful cleanup. PR CI includes quick and release. Hosted results pending.
