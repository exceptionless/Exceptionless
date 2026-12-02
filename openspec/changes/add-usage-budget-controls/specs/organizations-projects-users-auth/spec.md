# Spec: Organizations, Projects, Users & Auth

## ADDED Requirements

### Requirement: Budget alert settings belong to an organization

Budget alert settings belong to an organization. The API MUST allow changes only by users authorized to update that organization.

#### Scenario: Authorized organization user updates budget alerts

- **GIVEN** a user is authorized to update an organization
- **WHEN** the user updates budget alert settings
- **THEN** the update must be allowed if the payload is valid.

#### Scenario: Unauthorized user cannot update budget alerts

- **GIVEN** a user is not authorized to update an organization
- **WHEN** the user attempts to update budget alert settings
- **THEN** the API must reject the operation according to existing organization authorization behavior.

### Requirement: Budget alert email recipients respect user preferences

Budget alert email recipients MUST respect existing user email verification and email notification preferences.

#### Scenario: User email notifications disabled

- **GIVEN** a user belongs to an organization and has email notifications disabled
- **WHEN** a budget alert is sent
- **THEN** the user must not receive the budget alert email.

#### Scenario: User email unverified

- **GIVEN** a user belongs to an organization and the user's email address is not verified
- **WHEN** a budget alert is sent
- **THEN** the user must not receive the budget alert email.

#### Scenario: Verified user with email notifications enabled

- **GIVEN** a user belongs to an organization with a verified email and notifications enabled
- **WHEN** a budget alert is sent
- **THEN** the user may receive the budget alert email.

### Requirement: Project event budget authorization follows project authorization

A project event budget belongs to a project and is scoped by the project's owning organization. The API MUST allow event budget configuration only by users authorized to update the project.

#### Scenario: Authorized project user updates project event budget

- **GIVEN** a user is authorized to update a project
- **WHEN** the user updates the project's event budget
- **THEN** the update must be allowed if the payload is valid.

#### Scenario: Unauthorized user cannot update project event budget

- **GIVEN** a user is not authorized to update a project
- **WHEN** the user attempts to update the project's event budget
- **THEN** the API must reject the operation according to existing project authorization behavior.

#### Scenario: Project event budget cannot grant organization capacity

- **GIVEN** a user configures a project event budget
- **WHEN** events are submitted for the project
- **THEN** the project event budget must not allow accepted event usage beyond the organization's effective allowance.

### Requirement: Budget controls preserve existing token and auth behavior

Budget alert settings, smart project throttling, and project event budget configuration MUST not change API key authentication, token scopes, or user authorization roles.

#### Scenario: Existing project token behavior is preserved

- **GIVEN** an existing project API key has client scope and the project has no configured event budget
- **WHEN** the key is used for event submission
- **THEN** token authentication and scope behavior must match existing behavior.

#### Scenario: Project smart throttling does not disable API key

- **GIVEN** a project is under smart throttling
- **WHEN** a project API key is used for a non-ingest API route it is authorized to access
- **THEN** the API key must not be considered disabled solely because the project is smart-throttled.

#### Scenario: Project budget does not disable API key

- **GIVEN** a project reaches its project event budget
- **WHEN** a project API key is used for a non-ingest API route it is authorized to access
- **THEN** the API key must not be considered disabled solely because the project reached its event budget.

#### Scenario: Disabled or suspended token remains rejected

- **GIVEN** a project has remaining project event budget and the API key is disabled or suspended
- **WHEN** an event is submitted with that API key
- **THEN** the event must still be rejected due to token authentication state.

### Requirement: Project event budget MUST NOT preclude future token-level caps

Project event budget and smart throttling behavior MUST NOT preclude future API-key/token-level ingest caps.

#### Scenario: Future token cap is absent

- **GIVEN** token-level ingest caps are not implemented
- **WHEN** a project event budget or smart throttling is evaluated
- **THEN** enforcement must consider organization and project scopes only.

#### Scenario: Project budget remains independent of token count

- **GIVEN** a project has multiple API keys and a configured project event budget
- **WHEN** events are submitted using different API keys for that project
- **THEN** all accepted events for the project must count against the same project event budget.
