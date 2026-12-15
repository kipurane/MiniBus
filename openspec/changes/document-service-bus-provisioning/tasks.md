# Tasks

## 1. Generated checklist

- [ ] 1.1 Add the deployment checklist to the starter README. Compare queue, topic, connection setting, access and subscription ownership with a freshly generated project.
- [ ] 1.2 Extend template verification to catch route drift. Test a mismatched destination and an unchanged offline starter with `./eng/verify-templates.sh`.

## 2. Deployment walkthrough

- [ ] 2.1 Link the Billing and Inventory example from the checklist. Compare routes, triggers, subscription rules, timeouts and retry ownership against the sample configuration. Show how to catch a missing or shared retry destination even when local validation passes.
- [ ] 2.2 Verify the packaged starter with `python3 eng/verify.py release` and confirm its checklist and links survive generation.
