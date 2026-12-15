# Spec Delta

## ADDED Requirements

### Requirement: Generated Service Bus deployment checklist
The Functions starter SHALL include a deployment checklist that maps its actual routes to application-managed resources and describes how to verify them before deployment.

#### Scenario: Prepare the starter for deployment
- **WHEN** a team generates the default project
- **THEN** the checklist names the input queue, published topic and connection setting and identifies the required listen and send access
- **AND** it distinguishes downstream subscription and filter choices from resources consumed by the starter

#### Scenario: Extend the starter to consume events
- **WHEN** a team follows the checklist for a subscriber with delayed retries
- **THEN** it can check the deployed topic, subscription, matching rules, endpoint-owned retry queue and queue trigger before enabling retries
- **AND** the checklist explains that successful startup validation does not establish deployed broker state

#### Scenario: A route and the checklist disagree
- **WHEN** template verification encounters a generated destination that disagrees with the checklist
- **THEN** it reports the mismatch without requiring Azure access
